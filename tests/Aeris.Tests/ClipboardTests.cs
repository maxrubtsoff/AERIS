namespace Aeris.Tests;

public class ClipboardTests
{
    const string Row = """
        {"action":"clipboard","risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Текст"}
        """;

    static string With(string value) => Row.Insert(1, "\"value\":\"" + value + "\",");
    static Plan? Parse(string row) => Plan.Parse("{\"steps\":[" + row + "]}");

    [Theory]
    [InlineData("copy", ClipboardOperation.Copy)]
    [InlineData("PaSte", ClipboardOperation.Paste)]
    [InlineData("read", ClipboardOperation.Read)]
    public void OneOperationWithoutData(string value, ClipboardOperation operation)
    {
        var step = Assert.Single(Parse(With(value))!.Steps);
        Assert.Equal(operation, step.Clipboard);
        Assert.Equal(operation == ClipboardOperation.Read, step.Passive);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("clipboard"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        foreach (var extra in new[] { "\"target\":\"editor\"", "\"expect\":\"готово\"", "\"data\":\"text\"",
            "\"pixels\":12", "\"amount\":1", "\"fileName\":\"new.txt\"", "\"reference\":\"w1\"" })
            Assert.Null(Parse(With(value).Insert(1, extra + ",")));
        Assert.Null(Parse(With(value) + "," + With("read")));
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(step, "screen"));
        Assert.False(progress.TryStart(step with { Value = value.ToUpperInvariant() }, "screen"));
    }

    [Fact]
    public void NoArbitraryDataOrCommands()
    {
        Assert.Null(Parse(Row));
        foreach (var value in new[] { "", "0", "read, paste", "type", "cut", "text", "Ctrl+V", "clear", "paste file" })
            Assert.Null(Parse(With(value)));
        Assert.DoesNotContain(AccessPlan.InitialTools(false), tool => tool.Action == ActionKind.Clipboard);
        Assert.Contains("clipboard", AgentPlan.Prompt("", "", "", "", [ActionKind.Clipboard]));
    }

    [Theory]
    [InlineData("", 0, "да\n")]
    [InlineData("📍\r\nстрока", 4, "📍\nда\nстрока")]
    [InlineData("abc", 1, "aда\nbc")]
    [InlineData("ё", 1, "ёда\n")]
    public void InsertAtAnExplicitCaret(string source, int index, string expected)
    {
        Assert.Null(TextFragment.Capture(source, index, index));
        var range = TextFragment.Capture(source, index, index, allowCaret: true)!;
        Assert.Empty(range.Selected);
        Assert.Equal(expected, range.Replace("да\r\n"));
    }

    [Theory]
    [InlineData("📍", 1)]
    [InlineData("x\r\ny", 2)]
    [InlineData("а\u0301", 1)]
    [InlineData("Пароль: кусок", 0)]
    [InlineData("", 1)]
    [InlineData("🙂", -1)]
    public void NoInsertionInsideRestrictedContentOrTextElements(string value, int index) =>
        Assert.Null(TextFragment.Capture(value, index, index, allowCaret: true));
}
