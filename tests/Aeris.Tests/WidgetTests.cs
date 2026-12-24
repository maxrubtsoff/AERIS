namespace Aeris.Tests;

public class WidgetTests
{
    static readonly Slider Scale = new(-30, 50, -10, 0.25);

    [Theory]
    [InlineData(WidgetAction.Set, 0d, 0d)]
    [InlineData(WidgetAction.Set, -3.4, -3.4)]
    [InlineData(WidgetAction.Set, 100d, null)]
    [InlineData(WidgetAction.Set, -31d, null)]
    [InlineData(WidgetAction.Percent, 0d, -30d)]
    [InlineData(WidgetAction.Percent, 100d, 50d)]
    [InlineData(WidgetAction.Percent, 75d, 30d)]
    [InlineData(WidgetAction.Increase, 10d, 0d)]
    [InlineData(WidgetAction.Increase, null, -9.75)]
    [InlineData(WidgetAction.Decrease, null, -10.25)]
    [InlineData(WidgetAction.Decrease, 5d, -15d)]
    [InlineData(WidgetAction.Decrease, 21d, null)]
    [InlineData(WidgetAction.Focus, null, null)]
    public void UsesTheActualScale(WidgetAction action, double? amount, double? expected)
    {
        Assert.Equal(expected, new WidgetChange(action, amount).Resolve(Scale));
    }

    [Fact]
    public void NeedsValidBoundsAndIncrement()
    {
        var up = new WidgetChange(WidgetAction.Increase);
        Assert.Null(up.Resolve(Scale with { Maximum = -20 }));
        Assert.Null(up.Resolve(Scale with { Current = double.NaN }));
        Assert.Null(up.Resolve(Scale with { Tick = null }));
        Assert.Null(up.Resolve(Scale with { Tick = double.NaN }));
        Assert.Null(up.Resolve(Scale with { Tick = 0 }));
        Assert.False(new WidgetChange(WidgetAction.Set, double.PositiveInfinity).Valid);
    }

    static string Body(string value, string extra = "") => $$"""
        {"action":"control","target":"Scale C8","value":"{{value}}",
        "confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Обратимо","complete":true{{extra}}}
        """;

    static Plan? Parse(string body) => Plan.Parse("{\"steps\":[" + body + "]}");

    [Theory]
    [InlineData("set", "")]
    [InlineData("set", ",\"amount\":1e9999")]
    [InlineData("set", ",\"amount\":true")]
    [InlineData("percent", ",\"amount\":101")]
    [InlineData("percent", ",\"amount\":-1")]
    [InlineData("increase", ",\"amount\":0")]
    [InlineData("decrease", ",\"amount\":-2")]
    [InlineData("focus", ",\"amount\":1")]
    [InlineData("expand", ",\"url\":\"invalid\"")]
    [InlineData("collapse", ",\"expect\":\"done\"")]
    [InlineData("click", "")]
    [InlineData("0", "")]
    public void RejectsMixedArguments(string action, string extra)
    {
        Assert.Null(Parse(Body(action, extra)));
    }

    [Fact]
    public void EvaluationCannotAuthorizeInput()
    {
        var exact = Body("set", ",\"amount\":-2.5");
        Assert.Null(Parse(exact + "," + Body("expand")));
        foreach (var request in new[] { Body("focus"), Body("expand"), Body("collapse"), exact })
        {
            var step = Assert.Single(Parse(request)!.Steps);
            Assert.NotNull(step.Widget);
            Assert.False(step.Passive);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        }
    }

    [Fact]
    public void InstructionsFollowAvailableTools()
    {
        string Instructions(params PlanTool[] tools) => AgentPlan.Prompt("цель", "", "", "", tools);
        Assert.DoesNotContain("expand/collapse", Instructions(ActionKind.Answer, ActionKind.Select));
        Assert.Contains("expand/collapse", Instructions(ActionKind.Control));
    }
}
