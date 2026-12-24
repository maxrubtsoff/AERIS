using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed record AgentToolDef(string Name, string Description, JsonElement Parameters);

public sealed record AgentToolCall(string CallId, string Name, string Arguments);

public enum AgentRole { User, Assistant, ToolResult }

public sealed record AgentMessage(AgentRole Role, string Text = "", byte[]? Image = null,
    AgentToolCall[]? ToolCalls = null, string? CallId = null)
{
    public static AgentMessage User(string text, byte[]? image = null) =>
        new(AgentRole.User, text, image);

    public static AgentMessage Assistant(string? text, AgentToolCall[]? toolCalls = null) =>
        new(AgentRole.Assistant, text ?? "", ToolCalls: toolCalls);

    public static AgentMessage Tool(string callId, string output, byte[]? image = null) =>
        new(AgentRole.ToolResult, output, image, CallId: callId);
}

public sealed record AgentTurn(IReadOnlyList<AgentMessage> Messages, IReadOnlyList<AgentToolDef> Tools,
    bool WebSearch = false, string ReasoningEffort = "low", bool Stateful = false, string? PreviousResponseId = null)
{
    internal int TotalTextBytes
    {
        get
        {
            int bytes = 0;
            foreach (var msg in Messages)
            {
                if (msg.Text.Length > 0) bytes += Encoding.UTF8.GetByteCount(msg.Text);
                if (msg.ToolCalls != null)
                    foreach (var call in msg.ToolCalls)
                        bytes += Encoding.UTF8.GetByteCount(call.Name) + Encoding.UTF8.GetByteCount(call.Arguments) + 32;
            }
            foreach (var tool in Tools)
                bytes += Encoding.UTF8.GetByteCount(tool.Name) + Encoding.UTF8.GetByteCount(tool.Description) +
                    Encoding.UTF8.GetByteCount(tool.Parameters.GetRawText());
            return bytes;
        }
    }

    internal int ImageCount => Messages.Count(m => m.Image != null);
}
