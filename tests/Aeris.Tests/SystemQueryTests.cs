namespace Aeris.Tests;

public class SystemQueryTests
{
    const string Row = """
        {"action":"status","target":"memory","value":"","risk":"low","confirm":false,
          "reversible":true,"others":false,"reason":"Только чтение"}
        """;
    static Plan? Parse(params string[] rows) => Plan.Parse("{\"steps\":[" + string.Join(",", rows) + "]}");

    [Theory]
    [InlineData("cpu", SystemMetric.Cpu)]
    [InlineData("display", SystemMetric.Display)]
    [InlineData("storage", SystemMetric.Storage)]
    [InlineData("memory", SystemMetric.Memory)]
    [InlineData("battery", SystemMetric.Battery)]
    public void ReadOnlyMetricCanBeOfferedIndependently(string key, SystemMetric kind)
    {
        var step = Assert.Single(Parse(Row.Replace("memory", key))!.Steps);
        Assert.True(step.Passive);
        Assert.Equal(kind, step.Query?.Metric);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("tools"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("history"), step));
        Assert.False(AccessPlan.Permits(TaskAccess.Tools, step with { Impact = step.Impact with { Confirm = true } }));
        Assert.Contains("battery|cpu|memory|storage|display", AgentPlan.Prompt("", "", "", "", [ActionKind.Status]));
        Assert.DoesNotContain("battery|cpu|memory|storage|display", AgentPlan.Prompt("", "", "", "", [ActionKind.Device]));
    }

    [Theory]
    [InlineData("memory", "network")]
    [InlineData("memory", "processes")]
    [InlineData("memory", "Get-Process")]
    [InlineData("memory", "1")]
    [InlineData("memory", "CPU,Memory")]
    [InlineData("\"value\":\"\"", "\"value\":\"x\"")]
    [InlineData("\"value\":\"\"", "\"expect\":\"го\"")]
    [InlineData("\"value\":\"\"", "\"amount\":1")]
    [InlineData("\"value\":\"\"", "\"command\":\"x\"")]
    public void RejectsUnexpectedData(string part, string replacement) =>
        Assert.Null(Parse(Row.Replace(part, replacement)));

    static string Disk(string value) => Row.Replace("memory", "storage").Replace("\"value\":\"\"", $"\"value\":\"{value}\"");

    [Theory]
    [InlineData("D:")]
    [InlineData("c/sub")]
    [InlineData("server")]
    [InlineData("С")] // Cyrillic and visually similar.
    [InlineData("1")]
    [InlineData("..")]
    [InlineData("\\\\\\\\server")]
    public void OnlyOneDriveLetterIsAccepted(string name) => Assert.Null(Parse(Disk(name)));

    [Fact]
    public void ScreenAccessAndOfflineFactsAreSeparate()
    {
        Assert.False(AccessPlan.Parse("tools").HasFlag(TaskAccess.View));
        Assert.False(AccessPlan.Parse("history").HasFlag(TaskAccess.Tools));
    }

    [Fact]
    public void NeverSubstituteDrives()
    {
        const string goal = "Поместится ли ещё видео на D:?";
        var storage = Assert.Single(Parse(Disk("d"))!.Steps);
        Assert.Equal("D", storage.Query!.Drive);
        Assert.True(ScreenQuote.Contains(goal, storage.Query.Drive));
        Assert.False(ScreenQuote.Contains("Исходные данные на Desktop", storage.Query.Drive));
        Assert.NotEqual(storage.Query, Assert.Single(Parse(Disk(""))!.Steps).Query);
    }

    [Fact]
    public void BatchCannotContainChangesOrDuplicateReadings()
    {
        Assert.Equal(3, Parse(Row, Row.Replace("memory", "cpu"), Disk("c"))!.Steps.Count);
        Assert.Null(Parse(Row, Row));
        Assert.Null(Parse(Disk("d"), Disk("D")));
        Assert.Null(Parse(Row, Row.Replace("status", "click")));
        Assert.Null(Parse(Row.Replace("status", "on"), Row));
    }
}
