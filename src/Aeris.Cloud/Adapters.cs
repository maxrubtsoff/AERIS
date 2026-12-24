using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace Aeris.Cloud;

// Adapters receive an already validated and reserved request. The transport owns
// credentials and replay protection. No adapter has access to the desktop.
internal interface IModelAdapter
{
    Task<Reply> Send(ProviderConnection connection, Query query, CancellationToken token);
}

public static class Adapters
{
    static readonly Dictionary<ModelApi, (string Title, IModelAdapter Adapter)> registry = new()
    {
        [ModelApi.ChatCompletions] = ("Chat Completions", new ChatCompletionsAdapter()),
        [ModelApi.Responses] = ("Responses", new ResponsesAdapter()),
        [ModelApi.Anthropic] = ("Anthropic Messages", new AnthropicAdapter())
    };

    public static IReadOnlyDictionary<ModelApi, string> Planners { get; } = registry
        .Where(entry => entry.Value.Adapter is JsonAdapter)
        .ToDictionary(entry => entry.Key, entry => entry.Value.Title).AsReadOnly();

    internal static IModelAdapter For(Query query)
    {
        if (query.Profile?.IsGeminiLive == true) throw new NotSupportedException();
        var api = query.Profile?.Api ?? query.Model switch
        {
            Model.Luna or Model.LunaFast or Model.Terra => ModelApi.Responses,
            Model.Flash or Model.Nano => ModelApi.ChatCompletions,
            _ => throw new NotSupportedException()
        };
        return registry[api].Adapter;
    }
}

internal abstract class JsonAdapter : IModelAdapter
{
    protected static readonly JsonSerializerOptions wireJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal abstract byte[] Encode(Query query);
    internal abstract Reply Decode(JsonElement root);

    public virtual Task<Reply> Send(ProviderConnection connection, Query query, CancellationToken token) =>
        connection.Post(query, Encode(query), Authorize, this, token);

    internal virtual Task<Reply> StreamReply(Stream source, Query query, CancellationToken token) =>
        throw new NotSupportedException();

    protected virtual void Authorize(HttpRequestMessage request, string key) =>
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);

    protected static string Image(byte[] data) =>
        (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8 ? "data:image/jpeg;base64," : "data:image/png;base64,") +
        Convert.ToBase64String(data);

    protected static Usage? Tokens(JsonElement usage, string inputName, string outputName)
    {
        int? input = usage.Number(inputName), output = usage.Number(outputName);
        var details = usage.Child(inputName + "_details");
        int cached = usage.Number("prompt_cache_hit_tokens") ?? details.Number("cached_tokens") ?? usage.Number("cached_tokens") ?? 0;
        int writes = details.Number("cache_write_tokens") ?? details.Number("cache_creation_tokens") ?? 0;
        return input.HasValue && output.HasValue && input + output == usage.Number("total_tokens")
            ? new Usage(input.Value, output.Value, cached, writes) : null;
    }
}

internal sealed partial class ChatCompletionsAdapter : JsonAdapter
{
    const int MandatoryReasoningHeadroom = 2048;
    static readonly ConcurrentDictionary<string, byte> mandatoryReasoningModels = new(StringComparer.OrdinalIgnoreCase);

    static bool IsOpenRouter(Query query) =>
        query.Profile?.Endpoint.Host.EndsWith("openrouter.ai", StringComparison.OrdinalIgnoreCase) == true;

    static bool IsOllama(Query query) =>
        query.Profile?.Local == true &&
        (query.Profile.Endpoint.Port == 11434 ||
         query.Profile.Endpoint.AbsolutePath.Contains("ollama", StringComparison.OrdinalIgnoreCase));

    static string MandatoryKey(Query query) =>
        $"{query.Profile?.Endpoint.GetLeftPart(UriPartial.Authority)}|{query.ModelId}";

    internal static bool IsReasoningMandatory(Query query) =>
        mandatoryReasoningModels.ContainsKey(MandatoryKey(query));

    internal static void MarkReasoningMandatory(Query query) =>
        mandatoryReasoningModels[MandatoryKey(query)] = 1;

    internal static void ClearMandatoryReasoningCache() => mandatoryReasoningModels.Clear();

    internal static bool IsReasoningMandatoryError(HttpRequestException ex)
    {
        if (ex.StatusCode != HttpStatusCode.BadRequest) return false;
        var text = (ex.Data["detail"] as string) ?? ex.Message ?? "";
        return text.Contains("reasoning is mandatory", StringComparison.OrdinalIgnoreCase)
            || text.Contains("reasoning cannot be disabled", StringComparison.OrdinalIgnoreCase);
    }

    public override async Task<Reply> Send(ProviderConnection connection, Query query, CancellationToken token)
    {
        try
        {
            return await connection.Post(query, Encode(query), Authorize, this, token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (IsOpenRouter(query) && !IsReasoningMandatory(query) && IsReasoningMandatoryError(ex))
        {
            // Model rejected reasoning={enabled:false} with HTTP 400 before billing; remember and retry once with effort="low".
            MarkReasoningMandatory(query);
            return await connection.Post(query, Encode(query), Authorize, this, token).ConfigureAwait(false);
        }
    }
    internal override byte[] Encode(Query query)
    {
        if (query.Agent is { } agent) return EncodeAgent(query, agent);
        var messages = new List<object>();
        if (query.Instructions is { } system) messages.Add(new { role = "system", content = system });
        object content = query.Text;
        if (query.Image != null || query.Profile == null)
        {
            var parts = new List<object> { new { type = "text", text = query.Text } };
            if (query.Image != null)
            {
                string url = Image(query.Image);
                object image = query.Model == Model.Nano ? url : new { url };
                parts.Add(new { type = "image_url", image_url = image });
            }
            content = parts;
        }
        messages.Add(new { role = "user", content });
        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId, ["max_tokens"] = query.MaxOutput, ["messages"] = messages
        };
        if (query.Structured && query.Profile?.JsonMode != false)
            body["response_format"] = query.ResponseSchema is { } schema
                ? new { type = "json_schema", json_schema = new { name = "aeris_plan", strict = true, schema } }
                : new { type = "json_object" };
        if (query.Profile == OpenRouter.Qwen4) OpenRouter.Configure(body);
        if (query.TextDelta != null)
        {
            body["stream"] = true;
            body["stream_options"] = new { include_usage = true };
        }
        if (query.Model == Model.Flash) body["thinking"] = new { type = "disabled" };
        if (query.Model == Model.Nano) body["reasoning_effort"] = "low";
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    static byte[] EncodeAgent(Query query, AgentTurn agent)
    {
        var messages = new List<object>();
        if (query.Instructions is { } system) messages.Add(new { role = "system", content = system });
        var pendingImages = new List<byte[]>();
        void FlushImages()
        {
            if (pendingImages.Count == 0) return;
            var parts = new List<object> { new { type = "text", text = "Свежий снимок после действия." } };
            foreach (var img in pendingImages)
            {
                string url = Image(img);
                object imageObj = query.Model == Model.Nano ? url : new { url };
                parts.Add(new { type = "image_url", image_url = imageObj });
            }
            messages.Add(new { role = "user", content = parts });
            pendingImages.Clear();
        }
        foreach (var msg in agent.Messages)
        {
            if (msg.Role != AgentRole.ToolResult) FlushImages();
            switch (msg.Role)
            {
                case AgentRole.User:
                    if (msg.Image != null)
                    {
                        string url = Image(msg.Image);
                        object imageObj = query.Model == Model.Nano ? url : new { url };
                        messages.Add(new { role = "user", content = new object[] { new { type = "text", text = msg.Text }, new { type = "image_url", image_url = imageObj } } });
                    }
                    else messages.Add(new { role = "user", content = msg.Text });
                    break;
                case AgentRole.Assistant:
                    var entry = new Dictionary<string, object?> { ["role"] = "assistant" };
                    if (msg.Text.Length > 0) entry["content"] = msg.Text;
                    if (msg.ToolCalls is { Length: > 0 } calls)
                    {
                        entry["tool_calls"] = calls.Select(c => new
                        {
                            id = c.CallId,
                            type = "function",
                            function = new { name = c.Name, arguments = c.Arguments }
                        }).ToArray();
                    }
                    messages.Add(entry);
                    break;
                case AgentRole.ToolResult:
                    messages.Add(new { role = "tool", tool_call_id = msg.CallId ?? "", content = msg.Text });
                    if (msg.Image != null) pendingImages.Add(msg.Image);
                    break;
            }
        }
        FlushImages();
        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId, ["max_tokens"] = query.MaxOutput, ["messages"] = messages
        };
        if (agent.Tools.Count > 0)
        {
            body["tools"] = agent.Tools.Select(t => new
            {
                type = "function",
                function = new { name = t.Name, description = t.Description, parameters = t.Parameters }
            }).ToArray();
        }
        if (query.Profile == OpenRouter.Qwen4) OpenRouter.Configure(body);
        var effort = string.IsNullOrWhiteSpace(agent.ReasoningEffort) ? "low" : agent.ReasoningEffort;
        if (IsOpenRouter(query))
        {
            if (effort == "none" && !IsReasoningMandatory(query))
            {
                body["reasoning"] = new { enabled = false };
            }
            else if (effort == "none")
            {
                body["reasoning"] = new { effort = "low", exclude = true };
                body["max_tokens"] = query.MaxOutput + MandatoryReasoningHeadroom;
            }
            else
            {
                body["reasoning"] = new { effort, exclude = true };
            }
        }
        else if (IsOllama(query) && effort == "none")
        {
            body["think"] = false;
        }
        else if (query.Model == Model.Flash && effort == "none")
        {
            body["thinking"] = new { type = "disabled" };
        }
        if (query.Model == Model.Nano) body["reasoning_effort"] = effort;
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    internal override Reply Decode(JsonElement root)
    {
        var usage = Tokens(root.Child("usage"), "prompt_tokens", "completion_tokens");
        var choices = root.Child("choices").ArrayOf().ToArray();
        if (choices.Length != 1) return new Reply("", usage);
        var finish = choices[0].Field("finish_reason");
        if (finish is not ("stop" or "tool_calls")) return new Reply("", usage);
        var msg = choices[0].Child("message");
        string text = msg.Field("content") ?? string.Concat(msg.Child("content").ArrayOf()
            .Where(x => x.Field("type") == "text").Select(x => x.Field("text")));
        var calls = new List<AgentToolCall>();
        foreach (var tc in msg.Child("tool_calls").ArrayOf())
        {
            var id = tc.Field("id") ?? "";
            var fn = tc.Child("function");
            var name = fn.Field("name") ?? "";
            var args = fn.Field("arguments") ?? "{}";
            if (name.Length > 0) calls.Add(new(id, name, args));
        }
        return new(text.Trim(), usage)
        {
            ToolCalls = calls.Count > 0 ? [.. calls] : null,
            ResponseId = root.Field("id")
        };
    }
}

internal sealed partial class ResponsesAdapter : JsonAdapter
{
    static readonly ConcurrentDictionary<string, byte> mandatoryReasoningModels = new(StringComparer.OrdinalIgnoreCase);

    static string MandatoryKey(Query query) =>
        $"{(query.Profile?.Endpoint ?? Wire.Endpoint(query.Model)).GetLeftPart(UriPartial.Authority)}|{query.ModelId}";

    internal static bool IsReasoningMandatory(Query query) =>
        mandatoryReasoningModels.ContainsKey(MandatoryKey(query));

    internal static void MarkReasoningMandatory(Query query) =>
        mandatoryReasoningModels[MandatoryKey(query)] = 1;

    internal static void ClearMandatoryReasoningCache() => mandatoryReasoningModels.Clear();

    internal static bool IsNoneReasoningUnsupportedError(HttpRequestException ex)
    {
        if (ex.StatusCode != HttpStatusCode.BadRequest) return false;
        var text = (ex.Data["detail"] as string) ?? ex.Message ?? "";
        return (text.Contains("reasoning.effort", StringComparison.OrdinalIgnoreCase)
                || text.Contains("reasoning", StringComparison.OrdinalIgnoreCase))
            && (text.Contains("'none' is not supported", StringComparison.OrdinalIgnoreCase)
                || text.Contains("\"none\" is not supported", StringComparison.OrdinalIgnoreCase)
                || text.Contains("unsupported_value", StringComparison.OrdinalIgnoreCase)
                || text.Contains("reasoning is mandatory", StringComparison.OrdinalIgnoreCase));
    }

    public override async Task<Reply> Send(ProviderConnection connection, Query query, CancellationToken token)
    {
        try
        {
            return await connection.Post(query, Encode(query), Authorize, this, token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (!IsReasoningMandatory(query) && IsNoneReasoningUnsupportedError(ex))
        {
            // Model rejected reasoning.effort="none" on request validation (HTTP 400, unbilled); remember and retry once with "low".
            MarkReasoningMandatory(query);
            return await connection.Post(query, Encode(query), Authorize, this, token).ConfigureAwait(false);
        }
    }

    internal override byte[] Encode(Query query)
    {
        if (query.Agent is { } agent) return EncodeAgent(query, agent);
        var parts = new List<object> { new { type = "input_text", text = query.Text } };
        if (query.Image != null) parts.Add(new { type = "input_image", image_url = Image(query.Image) });
        bool oauthPlan = query.Profile?.UseChatGptOAuth == true;
        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId,
            ["input"] = new[] { new { role = "user", content = parts } }, ["store"] = false
        };
        if (!oauthPlan) body["max_output_tokens"] = query.MaxOutput;
        if (query.TextDelta != null || oauthPlan) body["stream"] = true;
        if (query.Instructions is { Length: > 0 } instructions) body["instructions"] = instructions;
        else if (oauthPlan) body["instructions"] = "You are a helpful assistant.";
        if (query.Model is Model.Luna or Model.LunaFast or Model.Terra)
        {
            body["reasoning"] = new { effort = IsReasoningMandatory(query) ? "low" : "none" };
            body["service_tier"] = query.Model == Model.LunaFast ? "fast" : "default";
        }
        else if (oauthPlan && IsReasoningMandatory(query))
        {
            body["reasoning"] = new { effort = "low" };
        }
        else if (!string.IsNullOrWhiteSpace(query.Profile?.ServiceTier))
        {
            body["service_tier"] = query.Profile.ServiceTier;
        }
        if (query.Structured && query.Profile?.JsonMode != false)
        {
            object format = query.ResponseSchema is { } schema
                ? new { type = "json_schema", name = "aeris_plan", strict = true, schema }
                : new { type = "json_object" };
            body["text"] = new { format };
        }
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    static byte[] EncodeAgent(Query query, AgentTurn agent)
    {
        var input = new List<object>();
        var pendingImages = new List<byte[]>();
        void FlushImages()
        {
            if (pendingImages.Count == 0) return;
            var parts = new List<object> { new { type = "input_text", text = "Свежий снимок после действия." } };
            foreach (var img in pendingImages)
                parts.Add(new { type = "input_image", image_url = Image(img) });
            input.Add(new { role = "user", content = parts });
            pendingImages.Clear();
        }
        foreach (var msg in agent.Messages)
        {
            if (msg.Role != AgentRole.ToolResult) FlushImages();
            switch (msg.Role)
            {
                case AgentRole.User:
                    var parts = new List<object> { new { type = "input_text", text = msg.Text } };
                    if (msg.Image != null) parts.Add(new { type = "input_image", image_url = Image(msg.Image) });
                    input.Add(new { role = "user", content = parts });
                    break;
                case AgentRole.Assistant:
                    if (msg.Text.Length > 0)
                        input.Add(new { role = "assistant", content = new[] { new { type = "output_text", text = msg.Text } } });
                    if (msg.ToolCalls is { Length: > 0 } calls)
                        foreach (var c in calls)
                            input.Add(new { type = "function_call", call_id = c.CallId, name = c.Name, arguments = c.Arguments });
                    break;
                case AgentRole.ToolResult:
                    input.Add(new { type = "function_call_output", call_id = msg.CallId ?? "", output = msg.Text });
                    if (msg.Image != null) pendingImages.Add(msg.Image);
                    break;
            }
        }
        FlushImages();
        bool oauthPlan = query.Profile?.UseChatGptOAuth == true;
        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId,
            ["input"] = input, ["store"] = !oauthPlan && agent.Stateful
        };
        if (!oauthPlan) body["max_output_tokens"] = query.MaxOutput;
        if (oauthPlan || query.OnToolCall != null) body["stream"] = true;
        if (!oauthPlan && !string.IsNullOrEmpty(agent.PreviousResponseId))
            body["previous_response_id"] = agent.PreviousResponseId;
        if (query.Instructions is { Length: > 0 } instructions) body["instructions"] = instructions;
        else if (oauthPlan) body["instructions"] = "You are a helpful assistant.";
        var tools = new List<object>();
        foreach (var t in agent.Tools)
            tools.Add(new { type = "function", name = t.Name, description = t.Description, parameters = t.Parameters });
        if (agent.WebSearch) tools.Add(new { type = "web_search" });
        if (tools.Count > 0) body["tools"] = tools;
        bool supportsReasoning = query.Model is Model.Luna or Model.LunaFast or Model.Terra
            || oauthPlan
            || (query.Profile?.Api == ModelApi.Responses &&
                query.Profile.Endpoint.Host.EndsWith("openai.com", StringComparison.OrdinalIgnoreCase));
        if (supportsReasoning)
        {
            var eff = string.IsNullOrWhiteSpace(agent.ReasoningEffort) ? "low" : agent.ReasoningEffort;
            if (eff == "none" && IsReasoningMandatory(query)) eff = "low";
            body["reasoning"] = new { effort = eff };
        }
        if (query.Model is Model.Luna or Model.LunaFast or Model.Terra)
        {
            body["service_tier"] = query.Model == Model.LunaFast ? "fast" : "default";
        }
        else if (!oauthPlan && !string.IsNullOrWhiteSpace(query.Profile?.ServiceTier))
        {
            body["service_tier"] = query.Profile.ServiceTier;
        }
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    internal override Reply Decode(JsonElement root)
    {
        var usage = Tokens(root.Child("usage"), "input_tokens", "output_tokens");
        if (root.Field("status") != "completed") return new Reply("", usage);
        var output = root.Child("output").ArrayOf().ToArray();
        string text = string.Concat(output
            .Where(x => x.Field("type") == "message").SelectMany(x => x.Child("content").ArrayOf())
            .Where(x => x.Field("type") == "output_text").Select(x => x.Field("text")));
        var calls = new List<AgentToolCall>();
        foreach (var item in output)
        {
            if (item.Field("type") != "function_call") continue;
            var callId = item.Field("call_id") ?? item.Field("id") ?? "";
            var name = item.Field("name") ?? "";
            var args = item.Field("arguments") ?? "{}";
            if (name.Length > 0) calls.Add(new(callId, name, args));
        }
        return new(text.Trim(), usage)
        {
            ToolCalls = calls.Count > 0 ? [.. calls] : null,
            ResponseId = root.Field("id")
        };
    }
}
