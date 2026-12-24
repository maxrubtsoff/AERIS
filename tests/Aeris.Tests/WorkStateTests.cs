namespace Aeris.Tests;

public class WorkStateTests
{
    static readonly Surface window = new("editor", "main");

    [Fact]
    public async Task RevisionRevokesPermitsAndKeepsOnlyFacts()
    {
        var control = new Control();
        var original = control.Begin();
        var permit = await control.WaitAsync(original);
        long first = control.StartAttempt(permit, window, "A")!.Value;
        Assert.True(original.Work.Settle(first, confirmed: true));
        long second = control.StartAttempt(permit, window, "B")!.Value;
        var revision = control.BeginTurn(original.Id);
        Assert.Equal(original.Id, revision.Id);
        Assert.Equal(new WorkSummary(2, 1, 1), revision.Work.Summary);
        Assert.True(original.Cancellation.IsCancellationRequested);
        Assert.Null(control.StartAttempt(permit, window, "C"));
        var fresh = await control.WaitAsync(revision);
        Assert.Null(control.StartAttempt(fresh, window, " b "));
        Assert.True(original.Work.Settle(second, confirmed: false));
        var retry = control.StartAttempt(fresh, window, "B");
        Assert.NotNull(retry);
        Assert.False(original.Work.Settle(second, confirmed: true));
        Assert.Equal(new WorkSummary(2, 1, 1), revision.Work.Summary);
        Assert.NotNull(control.StartAttempt(fresh, window with { Window = "other" }, "B"));
    }

    [Fact]
    public void PauseAndExplicitHandoffSurviveCorrectionButStopEndsTask()
    {
        var control = new Control();
        var first = control.Begin();
        control.KeepControl();
        control.Pause();
        var next = control.BeginTurn(first.Id);
        Assert.True(control.Paused);
        control.Continue();
        Assert.Equal(WaitReason.NeedPermission, control.State().State);
        control.Stop();
        var separate = control.BeginTurn(next.Id);
        Assert.NotEqual(first.Id, separate.Id);
        Assert.Equal(new WorkSummary(1, 0, 0), separate.Work.Summary);
    }

    [Fact]
    public void PromptContainsOnlyProgressCountsForCorrections()
    {
        PlanTool[] tools = [ActionKind.Ask, ActionKind.Answer];
        var summary = new WorkSummary(3, 2, 1);
        var input = AgentPlan.Input("поправка", "", "", "", tools, work: summary);
        Assert.Contains("\"unresolvedInputs\":1", input.Data);
        Assert.Contains("\"verifiedInputs\":2", input.Data);
        Assert.Contains("\"unresolvedInputs\":0", AgentPlan.Input("цель", "", "", "", tools).Data);
        Assert.DoesNotContain("unresolvedInputs", Plan.ToolResult("цель", tools, PlanTopic.Fragment).Data);
    }
}
