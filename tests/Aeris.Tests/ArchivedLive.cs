using System.Net.WebSockets;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

// Historical protocol fixture. The test owns both ends of a local pipe.
// No endpoint, credentials, executable adapter or connector in this fixture.
internal static class ArchivedLive
{
    internal static byte[] Setup(Query query)
    {
        var setup = new Dictionary<string, object>
        {
            ["model"] = "models/" + query.ModelId,
            ["generationConfig"] = new { responseModalities = new[] { "AUDIO" }, maxOutputTokens = query.MaxOutput }
        };
        if (query.Video != null) setup["outputAudioTranscription"] = new { };
        if (query.Instructions is { } instructions)
            setup["systemInstruction"] = new { parts = new[] { new { text = instructions + LivePlan } } };
        if (query.Structured)
        {
            var declaration = new
            {
                name = "plan", description = "Return the only proposed JSON plan. Never execute it.",
                parameters = new { type = "OBJECT", properties = new { json = new { type = "STRING" } },
                                   required = new[] { "json" } }
            };
            setup["tools"] = new[] { new { functionDeclarations = new[] { declaration } } };
        }
        return JsonSerializer.SerializeToUtf8Bytes(new { setup });
    }

    const string LivePlan = "\nReturn JSON by calling plan once.";

    internal static byte[] Turn(Query query)
    {
        var parts = new List<object>();
        if (query.Image != null)
            parts.Add(new { inlineData = new { mimeType = "image/png", data = Convert.ToBase64String(query.Image) } });
        parts.Add(new { text = query.Text + (query.Structured && query.Instructions == null ? LivePlan : "") });
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            clientContent = new { turns = new[] { new { role = "user", parts } }, turnComplete = true }
        });
    }

    internal static async Task<Reply> Exchange(WebSocket socket, Query query, CancellationToken token)
    {
        byte[] buffer = new byte[16384];
        async Task<JsonDocument> Receive()
        {
            using var bytes = new MemoryStream();
            while (true)
            {
                var chunk = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                if (chunk.MessageType == WebSocketMessageType.Close || chunk.Count + bytes.Length > 2_097_152)
                    throw new InvalidDataException("Сеанс Live прерван.");
                bytes.Write(buffer.AsSpan(0, chunk.Count));
                if (chunk.EndOfMessage) return JsonDocument.Parse(bytes.ToArray());
            }
        }

        await socket.SendAsync(Setup(query).AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        using (var setup = await Receive().ConfigureAwait(false))
            if (!setup.RootElement.TryGetProperty("setupComplete", out _)) throw new InvalidDataException();
        if (query.Video != null)
            await query.Video.Stream((data, cancel) =>
                socket.SendAsync(data.AsMemory(), WebSocketMessageType.Text, true, cancel).AsTask(), token).ConfigureAwait(false);
        await socket.SendAsync(Turn(query).AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        var turn = new LiveTurn(query.Structured, query.Video != null);
        while (true)
        {
            using var doc = await Receive().ConfigureAwait(false);
            if (turn.Read(doc.RootElement) is { } reply) return reply;
        }
    }

    internal static Usage? LiveUsage(JsonElement u)
    {
        if (u.Number("promptTokenCount") is not int input || u.Number("responseTokenCount") is not int response ||
            u.Number("totalTokenCount") is not int total) return null;
        int thoughts = u.Number("thoughtsTokenCount") ?? 0;
        if (total != input + response + thoughts || thoughts < 0 || u.Number("toolUsePromptTokenCount") > 0) return null;
        int Count(string details, string kind) => u.Child(details).ArrayOf()
            .Where(item => item.Field("modality") == kind).Sum(item => item.Number("tokenCount") ?? 0);
        return new Usage(input, response + thoughts, u.Number("cachedContentTokenCount") ?? 0,
            AudioInput: Count("promptTokensDetails", "AUDIO"),
            ImageInput: Count("promptTokensDetails", "IMAGE") + Count("promptTokensDetails", "VIDEO"),
            AudioOutput: u.Child("responseTokensDetails").ValueKind == JsonValueKind.Array ?
                Count("responseTokensDetails", "AUDIO") : response);
    }
}

internal sealed class LiveTurn(bool structured, bool video = false)
{
    private bool audio;
    private Usage? usage;
    readonly System.Text.StringBuilder transcript = new();

    internal Reply? Read(JsonElement root)
    {
        if (root.Child("error").ValueKind != JsonValueKind.Undefined) throw new InvalidDataException();
        if (root.Child("usageMetadata") is { ValueKind: JsonValueKind.Object } meta) usage = ArchivedLive.LiveUsage(meta);
        if (root.Child("toolCall").Child("functionCalls") is { ValueKind: JsonValueKind.Array } calls)
        {
            if (!structured || calls.GetArrayLength() != 1 || calls[0].Field("name") != "plan")
                throw new InvalidDataException();
            // The server can still be generating. Its usage is provisional.
            return new Reply(calls[0].Child("args").Field("json") ?? "", null);
        }
        var content = root.Child("serverContent");
        if (video && content.Child("outputTranscription").Field("text") is { } piece)
        {
            if (piece.Length + transcript.Length > 8000) throw new InvalidDataException();
            transcript.Append(piece);
        }
        if (content.Child("modelTurn").Child("parts") is { ValueKind: JsonValueKind.Array } parts)
            foreach (var part in parts.EnumerateArray())
                if (part.Child("inlineData").Field("data") is { Length: > 0 }) audio = true;
        if (content.Child("turnComplete").ValueKind != JsonValueKind.True || content.Field("interactionStatus") == "IN_PROGRESS") return null;
        if (video) return new Reply(transcript.ToString().Trim(), usage);
        return new Reply(!structured && audio ? "[audio]" : "", usage);
    }
}
