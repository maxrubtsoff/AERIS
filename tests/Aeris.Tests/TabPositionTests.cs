namespace Aeris.Tests;

public class TabPositionTests
{
    const string Body = """
        {"action":"tab","target":"next","confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Выбрать вкладку"}
        """;

    static Plan? Parse(string body) => Plan.Parse("{\"steps\":[" + body + "]}");

    [Theory]
    [InlineData("first", 2, 4, 0)]
    [InlineData("last", 0, 4, 3)]
    [InlineData("next", 2, 4, 3)]
    [InlineData("previous", 2, 4, 1)]
    [InlineData("3", 1, 4, 2)]
    [InlineData("1", 0, 1, 0)]
    [InlineData("1", -1, 1, null)]
    [InlineData("last", 0, 0, null)]
    [InlineData("previous", 0, 3, null)]
    [InlineData("next", 2, 3, null)]
    [InlineData("4", 2, 3, null)]
    [InlineData("2147483647", 1, 4, null)]
    public void TabIdsRemainLocal(string target, int active, int count, int? expected)
    {
        var step = Assert.Single(Parse(Body.Replace("next", target))!.Steps);
        Assert.False(step.Passive);
        Assert.Equal(expected, TabPosition.Resolve(step.Target, active, count));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("+2")]
    [InlineData("-1")]
    [InlineData("01")]
    [InlineData("2.0")]
    [InlineData("1e1")]
    [InlineData("٢")]
    [InlineData("2147483648")]
    [InlineData("close")]
    [InlineData("some title")]
    [InlineData("https://example.invalid/")]
    public void NoNamesAddressesOrSideEffects(string target)
    {
        Assert.Null(Parse(Body.Replace("next", target)));
        Assert.Null(TabPosition.Resolve(target, 1, 3));
    }

    [Fact]
    public void OnlyOnePositionalSelectionInAPlan()
    {
        Assert.Null(Parse(Body + "," + Body));
        Assert.Null(Parse(Body.Replace("\"next\"", "2")));
        foreach (var extra in new[] { "\"expect\":\"x\"", "\"value\":\"x\"", "\"reference\":\"w1\"",
            "\"percent\":20", "\"url\":\"file:///x\"", "\"amount\":2" })
            Assert.Null(Parse(Body.Replace("\"confirm\":", extra + ",\"confirm\":")));
        var step = Assert.Single(Parse(Body)!.Steps);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        Assert.Contains("tab —", AgentPlan.Prompt("цель", "", "", "", [ActionKind.Tab]));
        Assert.DoesNotContain("tab —", AgentPlan.Prompt("цель", "", "", "", [ActionKind.Select]));
    }
}
