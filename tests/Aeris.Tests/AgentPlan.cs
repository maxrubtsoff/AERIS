using System.Text.Json;

namespace Aeris.Tests;

internal static class AgentPlan
{
    internal static PlanInput Input(string goal, string history, string screen, string last,
        IReadOnlyList<PlanTool> tools, WorkSummary work = default, string duringSpeech = "") =>
        Plan.Agent(goal, history, screen, last, "", tools, work, 800, 600, null, duringSpeech);

    internal static string Prompt(string goal, string history, string screen, string last,
        IReadOnlyList<PlanTool> tools, PlanTopic topic = PlanTopic.General, bool navigating = false)
    {
        var request = topic == PlanTopic.General && !navigating ? Input(goal, history, screen, last, tools)
            : Plan.ToolResult(goal, tools, topic, screen, last, navigating);
        return request.Instructions + "\n" + request.Data;
    }

    internal static void AssertRequest(string text)
    {
        var speech = SpeechPolicy.Route(text, true, true, true, false, false, "Аэрис", Commands.Defaults());
        Assert.Equal(SpeechIntent.Task, speech.Intent);
        Commands.Addressed("Аэрис", text, out var utterance);
        Assert.Equal(utterance, speech.Body);
        var tools = AccessPlan.InitialTools(false);
        var input = Plan.Agent(speech.Body, "", "", "", "", tools, default, 0, 0, null, "");
        using var data = JsonDocument.Parse(input.Data);
        Assert.Equal(Privacy.Clean(utterance), data.RootElement.GetProperty("request").GetString());
        Assert.Empty(data.RootElement.GetProperty("screen").GetString()!);
        Assert.DoesNotContain(tools, item => item.Action is ActionKind.Click or ActionKind.Open or ActionKind.Write);
    }
}
