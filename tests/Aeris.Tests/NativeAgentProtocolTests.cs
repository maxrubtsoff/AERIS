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
}
