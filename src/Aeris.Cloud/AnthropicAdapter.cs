using System.Text.Json;

namespace Aeris.Cloud;

// Native Anthropic Messages API adapter (Claude): supports single-turn vision/text
// and full multi-turn tool calling with base64 images and prompt caching usage stats.
internal sealed class AnthropicAdapter : JsonAdapter
{
    internal const string ApiVersion = "2023-06-01";

    protected override void Authorize(HttpRequestMessage request, string key)
    {
        request.Headers.TryAddWithoutValidation("x-api-key", key);
        request.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
    }

    static string MediaType(byte[] data) =>
        data.Length >= 2 && data[0] == 0xFF && data[1] == 0xD8 ? "image/jpeg" : "image/png";

    static object ImageBlock(byte[] data) => new
    {
        type = "image",
        source = new { type = "base64", media_type = MediaType(data), data = Convert.ToBase64String(data) }
    };

    internal override byte[] Encode(Query query)
    {
        if (query.Agent is { } agent) return EncodeAgent(query, agent);

        var content = new List<object>();
        if (query.Image != null) content.Add(ImageBlock(query.Image));
        content.Add(new { type = "text", text = query.Text });

        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId,
            ["max_tokens"] = Math.Max(256, query.MaxOutput),
            ["messages"] = new[] { new { role = "user", content } }
        };
        if (!string.IsNullOrWhiteSpace(query.Instructions))
            body["system"] = query.Instructions;
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    static byte[] EncodeAgent(Query query, AgentTurn agent)
    {
        var messages = new List<object>();
        var pendingToolResults = new List<object>();

        void FlushToolResults()
        {
            if (pendingToolResults.Count == 0) return;
            messages.Add(new { role = "user", content = pendingToolResults.ToArray() });
            pendingToolResults.Clear();
        }

        foreach (var msg in agent.Messages)
        {
            if (msg.Role != AgentRole.ToolResult) FlushToolResults();
            switch (msg.Role)
            {
                case AgentRole.User:
                    var userParts = new List<object>();
                    if (msg.Image != null) userParts.Add(ImageBlock(msg.Image));
                    if (msg.Text.Length > 0 || userParts.Count == 0)
                        userParts.Add(new { type = "text", text = msg.Text });
                    messages.Add(new { role = "user", content = userParts });
                    break;

                case AgentRole.Assistant:
                    var asstParts = new List<object>();
                    if (msg.Text.Length > 0)
                        asstParts.Add(new { type = "text", text = msg.Text });
                    if (msg.ToolCalls is { Length: > 0 } calls)
                    {
                        foreach (var c in calls)
                        {
                            object inputObj;
                            try
                            {
                                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(c.Arguments) ? "{}" : c.Arguments);
                                inputObj = doc.RootElement.Clone();
                            }
                            catch { inputObj = new { }; }
                            asstParts.Add(new { type = "tool_use", id = c.CallId, name = c.Name, input = inputObj });
                        }
                    }
                    if (asstParts.Count > 0)
                        messages.Add(new { role = "assistant", content = asstParts });
                    break;

                case AgentRole.ToolResult:
                    object toolContent;
                    if (msg.Image != null)
                    {
                        toolContent = new object[]
                        {
                            new { type = "text", text = msg.Text },
                            ImageBlock(msg.Image)
                        };
                    }
                    else toolContent = msg.Text;
                    pendingToolResults.Add(new
                    {
                        type = "tool_result",
                        tool_use_id = msg.CallId ?? "",
                        content = toolContent
                    });
                    break;
            }
        }
        FlushToolResults();

        var body = new Dictionary<string, object>
        {
            ["model"] = query.ModelId,
            ["max_tokens"] = Math.Max(256, query.MaxOutput),
            ["messages"] = messages
        };
        if (!string.IsNullOrWhiteSpace(query.Instructions))
            body["system"] = query.Instructions;
        if (agent.Tools.Count > 0)
        {
            var tools = new List<object>(agent.Tools.Count);
            foreach (var t in agent.Tools)
                tools.Add(new { name = t.Name, description = t.Description, input_schema = t.Parameters });
            body["tools"] = tools;
        }
        return JsonSerializer.SerializeToUtf8Bytes(body, wireJson);
    }

    internal override Reply Decode(JsonElement root)
    {
        var text = "";
        var calls = new List<AgentToolCall>();
        foreach (var block in root.Child("content").ArrayOf())
        {
            var type = block.Field("type");
            if (type == "text")
                text += block.Field("text");
            else if (type == "tool_use")
            {
                var id = block.Field("id") ?? "";
                var name = block.Field("name") ?? "";
                var inputEl = block.Child("input");
                var args = inputEl.ValueKind is JsonValueKind.Object ? inputEl.GetRawText() : "{}";
                if (name.Length > 0) calls.Add(new(id, name, args));
            }
        }

        Usage? usage = null;
        var u = root.Child("usage");
        if (u.ValueKind == JsonValueKind.Object)
        {
            int? input = u.Number("input_tokens");
            int? output = u.Number("output_tokens");
            int cached = u.Number("cache_read_input_tokens") ?? 0;
            int written = u.Number("cache_creation_input_tokens") ?? 0;
            if (input.HasValue && output.HasValue)
                usage = new Usage(input.Value + cached + written, output.Value, cached, written);
        }

        return new(text.Trim(), usage)
        {
            ToolCalls = calls.Count > 0 ? [.. calls] : null,
            ResponseId = root.Field("id")
        };
    }
}
