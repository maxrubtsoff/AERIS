namespace Aeris.Tests;

public class WindowToolsTests
{
    const string Body = """
        {"action":"window","target":"w1","value":"down","reference":"w2","pixels":12,
        "confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Обратимо","complete":true}
        """;

    static Plan? Parse(string body) => Plan.Parse("{\"steps\":[" + body + "]}");

    [Theory]
    [InlineData("w1", "active")]
    [InlineData("w1", "w298")]
    public void TypedGeometryDoesNotDependOnRequestVocabulary(string before, string after)
    {
        var step = Assert.Single(Parse(Body.Replace(before, after))!.Steps);
        Assert.Equal(new WindowChange(Placement.Down, 12, "w2"), step.Window);
        Assert.Equal(after, step.Target);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
    }

    [Theory]
    [InlineData("w1", "w01")]
    [InlineData("w1", "w0")]
    [InlineData("w1", "w1.2")]
    [InlineData("w1", "0x9812")]
    [InlineData("w2", "w1")]
    [InlineData("w2", "active")]
    [InlineData("12", "-20")]
    [InlineData("12", "12.5")]
    [InlineData("12", "65536")]
    [InlineData("12", "\"18\"")]
    [InlineData("12", "12,\"raw\":true")]
    [InlineData("12", "12,\"command\":\"anything\"")]
    [InlineData("down", "wider")]
    [InlineData("down", "center")]
    [InlineData("down", "close")]
    [InlineData("down", "3")]
    [InlineData("window\"", "windows\"")]
    public void CannotSupplyNativeHandleOrCommand(string before, string after) =>
        Assert.Null(Parse(Body.Replace(before, after)));

    [Fact]
    public void InventoryIsAnObservationOnly()
    {
        const string request = """
            {"action":"windows","confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Геометрия"}
            """;
        Assert.True(Assert.Single(Parse(request)!.Steps).Passive);
        Assert.Null(Parse(request + "," + Body));
        Assert.Null(Parse(request.Replace("\"confirm\":", "\"target\":\"w1\",\"confirm\":")));
        Assert.Null(Parse(request.Replace("\"confirm\":", "\"pixels\":12,\"confirm\":")));
        Assert.Contains("sideBySide", AgentPlan.Prompt("цель", "", "", "", [ActionKind.Windows, ActionKind.Window]));
        Assert.DoesNotContain("sideBySide", AgentPlan.Prompt("цель", "", "", "", [ActionKind.Ask, ActionKind.Answer]));
    }

    [Theory]
    [InlineData("stacked", 30, Placement.Stacked)]
    [InlineData("sideBySide", 67, Placement.SideBySide)]
    [InlineData("stacked", null, Placement.Stacked)]
    [InlineData("uncover", null, Placement.Uncover)]
    public void PlanSpecifiesTheArrangementNotScreenCoordinates(string value, int? percent, Placement kind)
    {
        string part = percent.HasValue ? $",\"percent\":{percent}" : "";
        var body = Body.Replace("down", value).Replace(",\"pixels\":12", part);
        var step = Assert.Single(Parse(body)!.Steps);
        Assert.Equal(new WindowChange(kind, Reference: "w2", Percent: percent), step.Window);
        Assert.Null(Parse(body.Replace(",\"reference\":\"w2\"", "")));
        Assert.Null(Parse(body.Replace("w2", "w1")));
        Assert.Null(Parse(Body.Replace("down", value)));
        Assert.Null(Parse(body.Replace("\"confirm\":", "\"x\":300,\"confirm\":")));
    }

    [Theory]
    [InlineData("stacked", "0")]
    [InlineData("stacked", "100")]
    [InlineData("stacked", "0.5")]
    [InlineData("sideBySide", "-20")]
    [InlineData("sideBySide", "\"65\"")]
    [InlineData("sideBySide", "null")]
    [InlineData("uncover", "10")]
    [InlineData("down", "25")]
    public void OnlyPairsCanTakeAWholeFraction(string operation, string percent) =>
        Assert.Null(Parse(Body.Replace("down", operation).Replace("\"pixels\":12", "\"percent\":" + percent)));
}
