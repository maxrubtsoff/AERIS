using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public class NativeAgentProtocolTests
{
    static AgentToolDef SampleTool()
    {
        using var doc = JsonDocument.Parse("""{"type":"object","properties":{"command":{"type":"string"}},"required":["command"],"additionalProperties":false}""");
        return new("shell", "Run PowerShell", doc.RootElement.Clone());
    }

    [Fact]
    public void ResponsesAdapterEncodesAndDecodesNativeToolTurns()
    {
        var adapter = new ResponsesAdapter();
        var jpg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var turn = new AgentTurn(
        [
            AgentMessage.User("Открой 1С", jpg),
            AgentMessage.Assistant("", [new("call_1", "shell", """{"command":"Get-Process"}""")]),
            AgentMessage.Tool("call_1", "exit=0\n1cv8", jpg)
        ], [SampleTool()], WebSearch: true, ReasoningEffort: "low");
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Terra, "", 4096)
        {
            Instructions = "Ты AERIS",
            Agent = turn
        };
        query.Validate();

        using var encoded = JsonDocument.Parse(adapter.Encode(query));
        var root = encoded.RootElement;
        Assert.Equal("low", root.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal(2, root.GetProperty("tools").GetArrayLength());
        Assert.Equal("function", root.GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.Equal("web_search", root.GetProperty("tools")[1].GetProperty("type").GetString());
        // user + function_call + function_call_output + trailing user image
        Assert.Equal(4, root.GetProperty("input").GetArrayLength());
        Assert.Equal("function_call_output", root.GetProperty("input")[2].GetProperty("type").GetString());
        Assert.Contains("data:image/jpeg;base64,", root.GetProperty("input")[3].GetProperty("content")[1].GetProperty("image_url").GetString());

        using var responseJson = JsonDocument.Parse("""
            {
              "status": "completed",
              "output": [
                { "type": "web_search_call", "id": "ws_1", "status": "completed" },
                { "type": "function_call", "call_id": "call_2", "name": "shell", "arguments": "{\"command\":\"echo ok\"}" },
                { "type": "message", "content": [{ "type": "output_text", "text": "Ищу..." }] }
              ],
              "usage": { "input_tokens": 120, "output_tokens": 30, "total_tokens": 150 }
            }
            """);
        var reply = adapter.Decode(responseJson.RootElement);
        Assert.Equal("Ищу...", reply.Text);
        var call = Assert.Single(reply.ToolCalls!);
        Assert.Equal("call_2", call.CallId);
        Assert.Equal("shell", call.Name);
        Assert.Equal(120, reply.Usage!.Input);
    }

    [Fact]
    public async Task RouteAcceptsToolCallOnlyReplyWithoutText()
    {
        var route = new Route<Model>([Model.Terra]);
        var routed = await route.AskAsync((_, _) => Task.FromResult(
            new Reply("", new Usage(50, 10)) { ToolCalls = [new("c1", "observe", "{}")] }),
            null, CancellationToken.None);
        Assert.Equal(Model.Terra, routed.Model);
        Assert.Single(routed.Reply.ToolCalls!);
    }

    [Fact]
    public void ChatCompletionsAdapterEncodesAndDecodesToolCalls()
    {
        var adapter = new ChatCompletionsAdapter();
        var turn = new AgentTurn(
        [
            AgentMessage.User("Привет"),
            AgentMessage.Assistant("", [new("tc_1", "shell", """{"command":"echo hi"}""")]),
            AgentMessage.Tool("tc_1", "hi")
        ], [SampleTool()], WebSearch: false, ReasoningEffort: "low");
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Flash, "", 2048)
        {
            Instructions = "Ты AERIS",
            Agent = turn
        };
        query.Validate();

        using var encoded = JsonDocument.Parse(adapter.Encode(query));
        Assert.Equal("function", encoded.RootElement.GetProperty("tools")[0].GetProperty("type").GetString());
        Assert.Equal("tool", encoded.RootElement.GetProperty("messages")[3].GetProperty("role").GetString());

        using var responseJson = JsonDocument.Parse("""
            {
              "choices": [{
                "finish_reason": "tool_calls",
                "message": {
                  "content": "",
                  "tool_calls": [{
                    "id": "tc_2",
                    "type": "function",
                    "function": { "name": "shell", "arguments": "{\"command\":\"dir\"}" }
                  }]
                }
              }],
              "usage": { "prompt_tokens": 80, "completion_tokens": 20, "total_tokens": 100 }
            }
            """);
        var reply = adapter.Decode(responseJson.RootElement);
        Assert.Equal("tc_2", Assert.Single(reply.ToolCalls!).CallId);
    }

    [Fact]
    public void OpenRouterAndOllamaEncodeThinkingControlsForEffortNone()
    {
        ChatCompletionsAdapter.ClearMandatoryReasoningCache();
        var adapter = new ChatCompletionsAdapter();
        var turnNone = new AgentTurn([AgentMessage.User("Открой блокнот")], [SampleTool()], ReasoningEffort: "none");
        var turnLow = turnNone with { ReasoningEffort = "low" };

        var orProfile = new ModelProfile(
            "google/gemini-2.5-flash", ModelApi.ChatCompletions,
            "https://openrouter.ai/api/v1/chat/completions", 0.1m, 0.4m, Vision: true);
        var orNoneQuery = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 2048) { Profile = orProfile, Agent = turnNone };
        using (var doc = JsonDocument.Parse(adapter.Encode(orNoneQuery)))
        {
            Assert.False(doc.RootElement.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
        }

        // Once marked as mandatory reasoning, effort="none" falls back to effort="low" with headroom.
        ChatCompletionsAdapter.MarkReasoningMandatory(orNoneQuery);
        using (var doc = JsonDocument.Parse(adapter.Encode(orNoneQuery)))
        {
            Assert.Equal("low", doc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.True(doc.RootElement.GetProperty("reasoning").GetProperty("exclude").GetBoolean());
            Assert.Equal(2048 + 2048, doc.RootElement.GetProperty("max_tokens").GetInt32());
        }
        ChatCompletionsAdapter.ClearMandatoryReasoningCache();

        var orLowQuery = orNoneQuery with { Agent = turnLow };
        using (var doc = JsonDocument.Parse(adapter.Encode(orLowQuery)))
        {
            Assert.Equal("low", doc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
            Assert.True(doc.RootElement.GetProperty("reasoning").GetProperty("exclude").GetBoolean());
        }

        var ollamaProfile = new ModelProfile(
            "qwen3:8b", ModelApi.ChatCompletions,
            "http://127.0.0.1:11434/v1/chat/completions", 0m, 0m, Vision: false);
        var ollamaQuery = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 2048) { Profile = ollamaProfile, Agent = turnNone };
        using (var doc = JsonDocument.Parse(adapter.Encode(ollamaQuery)))
        {
            Assert.False(doc.RootElement.GetProperty("think").GetBoolean());
        }

        var deepSeekQuery = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Flash, "", 2048) { Agent = turnNone };
        using (var doc = JsonDocument.Parse(adapter.Encode(deepSeekQuery)))
        {
            Assert.Equal("disabled", doc.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task ResponsesAdapterStreamsToolCallsMidStreamBeforeCompleted()
    {
        var adapter = new ResponsesAdapter();
        var received = new List<AgentToolCall>();
        var turn = new AgentTurn([AgentMessage.User("Открой URL")], [SampleTool()], ReasoningEffort: "none");
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Luna, "", 2048)
        {
            Agent = turn,
            OnToolCall = call => received.Add(call)
        };

        using (var encoded = JsonDocument.Parse(adapter.Encode(query)))
        {
            Assert.True(encoded.RootElement.GetProperty("stream").GetBoolean());
        }

        var sse = string.Join("\n",
            """data: {"type":"response.created","response":{"id":"resp_stream_1"}}""",
            """data: {"type":"response.output_item.done","item":{"type":"function_call","call_id":"call_a","name":"press_key","arguments":"{\"keys\":\"ctrl+l\"}"}}""",
            """data: {"type":"response.output_item.done","item":{"type":"function_call","call_id":"call_b","name":"type_text","arguments":"{\"text\":\"https://example.com\",\"press_enter\":true}"}}""",
            """data: {"type":"response.completed","response":{"id":"resp_stream_1","status":"completed","output":[{"type":"function_call","call_id":"call_a","name":"press_key","arguments":"{\"keys\":\"ctrl+l\"}"},{"type":"function_call","call_id":"call_b","name":"type_text","arguments":"{\"text\":\"https://example.com\",\"press_enter\":true}"}],"usage":{"input_tokens":100,"output_tokens":20,"total_tokens":120}}}""",
            "");

        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(sse));
        var reply = await adapter.StreamReply(ms, query, CancellationToken.None);

        Assert.Equal(2, received.Count);
        Assert.Equal("call_a", received[0].CallId);
        Assert.Equal("press_key", received[0].Name);
        Assert.Equal("call_b", received[1].CallId);
        Assert.Equal("type_text", received[1].Name);
        Assert.Equal(2, reply.ToolCalls!.Length);
        Assert.Equal("resp_stream_1", reply.ResponseId);
    }

    [Fact]
    public async Task ChatCompletionsAdapterRetriesOnceWhenOpenRouterSaysReasoningIsMandatory()
    {
        ChatCompletionsAdapter.ClearMandatoryReasoningCache();
        var bodies = new List<string>();
        var handler = new FakeHttpHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            bodies.Add(body);
            if (bodies.Count == 1)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"Reasoning is mandatory for this model"}}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"cmpl_1","choices":[{"finish_reason":"stop","message":{"content":"Готово"}}],"usage":{"prompt_tokens":10,"completion_tokens":5,"total_tokens":15}}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
        });

        using var conn = new ProviderConnection(new NoopAccounting(), _ => "sk-test", handler, _ => "sk-or-test");
        var profile = new ModelProfile(
            "google/gemini-mandatory-test", ModelApi.ChatCompletions,
            "https://openrouter.ai/api/v1/chat/completions", 0.1m, 0.4m, Vision: true);
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 2048)
        {
            Profile = profile,
            Agent = new AgentTurn([AgentMessage.User("Тест")], [SampleTool()], ReasoningEffort: "none")
        };

        var reply = await conn.AskAsync(query, CancellationToken.None);
        Assert.Equal("Готово", reply.Text);
        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"enabled\":false", bodies[0]);
        Assert.Contains("\"effort\":\"low\"", bodies[1]);
        Assert.True(ChatCompletionsAdapter.IsReasoningMandatory(query));
        ChatCompletionsAdapter.ClearMandatoryReasoningCache();
    }

    [Fact]
    public async Task ResponsesAdapterRetriesOnceWithLowWhenModelRejectsEffortNone()
    {
        ResponsesAdapter.ClearMandatoryReasoningCache();
        var bodies = new List<string>();
        var handler = new FakeHttpHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            bodies.Add(body);
            if (bodies.Count == 1)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"code":"unsupported_value","param":"reasoning.effort","message":"Unsupported value: 'none' is not supported with the 'gpt-6.2-sol' model. Supported values are: 'low', 'medium', 'high', 'xhigh', and 'max'."}}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            var sse = string.Join("\n",
                """data: {"type":"response.created","response":{"id":"resp_sol_1"}}""",
                """data: {"type":"response.completed","response":{"id":"resp_sol_1","status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"Готово"}]}],"usage":{"input_tokens":50,"output_tokens":10,"total_tokens":60}}}""",
                "");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(sse, System.Text.Encoding.UTF8, "text/event-stream")
            };
        });

        using var conn = new ProviderConnection(new NoopAccounting(), _ => "sk-test", handler, null, _ => Task.FromResult("oauth-tok"));
        var profile = new ModelProfile(
            "gpt-6.2-sol", ModelApi.Responses,
            "https://api.openai.com/v1/responses", 0m, 0m, Vision: true, UseChatGptOAuth: true);
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 2048)
        {
            Profile = profile,
            Agent = new AgentTurn([AgentMessage.User("Тест")], [SampleTool()], ReasoningEffort: "none")
        };

        var reply = await conn.AskAsync(query, CancellationToken.None);
        Assert.Equal("Готово", reply.Text);
        Assert.Equal(2, bodies.Count);
        Assert.Contains("\"effort\":\"none\"", bodies[0]);
        Assert.Contains("\"effort\":\"low\"", bodies[1]);
        Assert.True(ResponsesAdapter.IsReasoningMandatory(query));
        ResponsesAdapter.ClearMandatoryReasoningCache();
    }

    sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    sealed class NoopAccounting : IAccounting
    {
        public Ticket Reserve(Query query) => new(Guid.NewGuid(), query.Model, DateTimeOffset.UtcNow, 0m);
        public void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds) { }
    }
}
