using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

// Both supported APIs emit one JSON object per SSE data line. Bound the raw
// response even for a broken endpoint which never terminates its first line.
internal static class Events
{
    internal static async IAsyncEnumerable<string> Read(Stream source,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        using var reader = new StreamReader(source, new UTF8Encoding(false, true), false, 4096, leaveOpen: true);
        var buffer = new char[4096];
        var line = new StringBuilder();
        int remaining = 2_097_152;
        while (true)
        {
            int count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
            {
                if (line.Length > 0)
                {
                    var tail = line.ToString().TrimEnd('\r');
                    line.Clear();
                    if (tail.StartsWith("data:", StringComparison.Ordinal)) yield return tail[5..].Trim();
                }
                break;
            }
            if ((remaining -= count) < 0) throw new InvalidDataException();
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (line.Length >= 524288) throw new InvalidDataException();
                    line.Append(buffer[i]);
                    continue;
                }
                var field = line.ToString().TrimEnd('\r');
                line.Clear();
                if (field.StartsWith("data:", StringComparison.Ordinal)) yield return field[5..].Trim();
            }
        }
        throw new InvalidDataException("Поток оборвался до завершения.");
    }
}

internal sealed partial class ChatCompletionsAdapter
{
    internal override async Task<Reply> StreamReply(Stream source, Query query, CancellationToken token)
    {
        var guard = new StreamGuard();
        string? id = null, finish = null;
        Usage? usage = null;
        await foreach (var data in Events.Read(source, token).ConfigureAwait(false))
        {
            if (data == "[DONE]") break;
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            id ??= root.Field("id");
            if (string.IsNullOrEmpty(id) || id != root.Field("id")) throw new InvalidDataException("chat-id");
            if (root.Child("error").ValueKind == JsonValueKind.Object) throw new InvalidDataException("chat-error");
            if (query.Profile == OpenRouter.Qwen4 && root.Field("model") != query.ModelId) throw new InvalidDataException("chat-model:" + (root.Field("model") ?? "null"));
            if (root.Child("usage").ValueKind == JsonValueKind.Object)
            {
                if (usage != null) throw new InvalidDataException("chat-dup-usage");
                usage = Tokens(root.Child("usage"), "prompt_tokens", "completion_tokens");
            }
            var choices = root.Child("choices");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > 1) throw new InvalidDataException("chat-choices");
            foreach (var choice in choices.EnumerateArray())
            {
                if (choice.Number("index") != 0) throw new InvalidDataException("chat-choice-index");
                var reason = choice.Field("finish_reason");
                if (finish != null)
                {
                    // Some OpenAI-compatible gateways (e.g. OpenRouter) emit an empty choice on the trailing usage chunk after finish_reason="stop".
                    if (string.IsNullOrEmpty(choice.Child("delta").Field("content")) && (string.IsNullOrEmpty(reason) || reason == finish))
                        continue;
                    throw new InvalidDataException("chat-choice-after-finish");
                }
                if (!string.IsNullOrEmpty(reason)) finish = reason;
                if (choice.Child("delta").Field("content") is not { Length: > 0 } chunk) continue;
                var fresh = guard.Feed(chunk);
                if (guard.Diverged != null || guard.Text.Length > 96000) throw new InvalidDataException("chat-guard");
                token.ThrowIfCancellationRequested();
                if (fresh.Length > 0 && finish is null or "stop") query.TextDelta!(fresh);
            }
        }
        return new(finish == "stop" && guard.Diverged == null ? guard.Text.Trim() : "", usage);
    }
}

internal sealed partial class ResponsesAdapter
{
    internal override async Task<Reply> StreamReply(Stream source, Query query, CancellationToken token)
    {
        string? id = null;
        string? lastType = null;
        var guard = new StreamGuard();
        var streamedCalls = new List<AgentToolCall>();
        await foreach (var data in Events.Read(source, token).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(data) || data == "[DONE]") continue;
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            var response = root.Child("response");
            var evType = root.Field("type");
            if (!string.IsNullOrEmpty(evType)) lastType = evType;
            switch (evType)
            {
                case "response.created":
                case "response.in_progress":
                    var createdId = response.Field("id");
                    if (evType == "response.created" && (id != null || string.IsNullOrEmpty(createdId)))
                        throw new InvalidDataException("sse-invalid-created");
                    id ??= createdId;
                    break;
                case "response.output_text.delta":
                    if (root.Field("delta") is not { } chunk)
                        throw new InvalidDataException("sse-missing-delta");
                    if (id == null && query.TextDelta != null)
                        throw new InvalidDataException("sse-delta-before-created");
                    var fresh = guard.Feed(chunk);
                    if (guard.Diverged != null || guard.Text.Length > 96000)
                        throw new InvalidDataException("sse-guard:" + (guard.Diverged ?? "limit"));
                    token.ThrowIfCancellationRequested();
                    if (fresh.Length > 0) query.TextDelta?.Invoke(fresh);
                    break;
                case "response.output_item.done":
                    var item = root.Child("item");
                    if (item.ValueKind == JsonValueKind.Object && item.Field("type") == "function_call")
                    {
                        var callId = item.Field("call_id") ?? item.Field("id") ?? "";
                        var name = item.Field("name") ?? "";
                        var args = item.Field("arguments") ?? "{}";
                        if (name.Length > 0)
                        {
                            var call = new AgentToolCall(callId, name, args);
                            streamedCalls.Add(call);
                            query.OnToolCall?.Invoke(call);
                        }
                    }
                    break;
                case "response.completed":
                case "response.done":
                case "response.incomplete":
                    var doneId = response.Field("id");
                    if (query.TextDelta != null && (id == null || doneId != id || guard.Diverged != null))
                        throw new InvalidDataException($"sse-id-mismatch:{id ?? "null"}!={doneId ?? "null"}");
                    var reply = Decode(response);
                    if (string.IsNullOrEmpty(reply.Text) && guard.Text.Length > 0)
                        reply = reply with { Text = guard.Text.Trim() };
                    else if (query.TextDelta != null && guard.Text.Length > 0 && reply.Text != guard.Text.Trim())
                        reply = reply with { Text = "" };
                    if ((reply.ToolCalls == null || reply.ToolCalls.Length == 0) && streamedCalls.Count > 0)
                        reply = reply with { ToolCalls = [.. streamedCalls] };
                    if (string.IsNullOrEmpty(reply.ResponseId) && !string.IsNullOrEmpty(id))
                        reply = reply with { ResponseId = id };
                    return reply;
                case "error":
                case "response.failed":
                    var errObj = root.Child("error").ValueKind == JsonValueKind.Object
                        ? root.Child("error")
                        : response.Child("error");
                    var errMsg = errObj.ValueKind == JsonValueKind.Object
                        ? $"{errObj.Field("code") ?? errObj.Field("type")}: {errObj.Field("message")}"
                        : root.Field("message") ?? evType;
                    throw new InvalidDataException($"sse-{evType}:{errMsg}");
            }
        }
        throw new InvalidDataException($"sse-eof:last={lastType ?? "none"}");
    }
}
