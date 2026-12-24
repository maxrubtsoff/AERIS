namespace Aeris.Tests;

public class TextMoveTests
{
    const string Raw = "День 🏖️\r\nЕлка, е\u0308лка и юго-запад.\r\nДень 🏖️\r\n";
    static readonly TextFragment Cursor = TextFragment.Capture(Raw, 1, 1, true)!;

    [Theory]
    [InlineData(TextPart.Document, null, null, "День 🏖️\nЕлка, е\u0308лка и юго-запад.\nДень 🏖️\n")]
    [InlineData(TextPart.Word, null, null, "День")]
    [InlineData(TextPart.Line, null, null, "День 🏖️")]
    [InlineData(TextPart.Quote, 2, "ДЕНЬ", "День")]
    [InlineData(TextPart.Word, 3, null, "е\u0308лка")]
    [InlineData(TextPart.Word, 5, null, "юго-запад")]
    [InlineData(TextPart.Line, 2, null, "Елка, е\u0308лка и юго-запад.")]
    [InlineData(TextPart.Quote, null, "елКА,", "Елка,")]
    public void LiteralSelection(TextPart part, int? number, string? quote, string expected)
    {
        var request = new TextMove(part, TextPosition.Select, number, quote);
        Assert.True(request.Valid);
        var selected = request.Resolve(Cursor);
        Assert.NotNull(selected);
        Assert.Equal(expected, selected.Selected);
        Assert.Equal(Cursor.Document, selected.Document);
        int start = number == 2 && part == TextPart.Quote ? Cursor.Document.LastIndexOf(expected, StringComparison.Ordinal)
            : Cursor.Document.IndexOf(expected, StringComparison.Ordinal);
        Assert.Equal(start, selected.Start);
        foreach (var value in new[] { request, new TextMove(TextPart.Selection, TextPosition.Start) })
        {
            var left = (value with { Position = TextPosition.Start }).Resolve(selected)!;
            var right = (value with { Position = TextPosition.End }).Resolve(selected)!;
            Assert.Equal((start, ""), (left.Start, left.Selected));
            Assert.Equal((start + expected.Length, ""), (right.Start, right.Selected));
        }
    }

    [Fact]
    public void EmptyLastLineHasACaretButNoSelection()
    {
        var empty = new TextMove(TextPart.Line, TextPosition.Select, 4);
        Assert.Null(empty.Resolve(Cursor));
        var end = (empty with { Position = TextPosition.Start }).Resolve(Cursor)!;
        Assert.Equal(Cursor.Document.Length, end.Start);
        Assert.Empty(end.Selected);
        Assert.Null(new TextMove(TextPart.Selection, TextPosition.End).Resolve(end));
        Assert.Null(new TextMove(TextPart.Word, TextPosition.Select).Resolve(end));
        var several = TextFragment.Capture(Raw, 0, Raw.Length)!;
        Assert.Null(new TextMove(TextPart.Line, TextPosition.End).Resolve(several));
    }

    [Theory]
    [InlineData(null, "День")]
    [InlineData(3, "День")]
    [InlineData(1, "день!")]
    [InlineData(null, "🏖")]
    [InlineData(3, "е")]
    public void MissingAmbiguousOrSplit(int? number, string quote)
    {
        var request = new TextMove(TextPart.Quote, TextPosition.Select, number, quote);
        Assert.Null(request.Resolve(Cursor));
        Assert.Null((request with { Position = TextPosition.End }).Resolve(Cursor));
    }

    const string Row = """
        {"action":"range","target":"quote","value":"select","reference":"Тест","amount":2,
         "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Выделение"}
        """;

    static Plan? Parse(string row) => Plan.Parse("{\"steps\":[" + row + "]}");

    [Fact]
    public void OneToolWithoutKeysOrOffsets()
    {
        var step = Assert.Single(Parse(Row)!.Steps);
        Assert.Equal(new TextMove(TextPart.Quote, TextPosition.Select, 2, "Тест"), step.TextMove);
        Assert.False(step.Passive);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("edit"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("selection"), step));
        Assert.Null(Parse(Row + "," + Row));
        foreach (var extra in new[] { "\"offset\":13", "\"expect\":\"готово\"", "\"pixels\":12",
                     "\"path\":\"home\"", "\"keys\":\"CTRL+A\"" })
            Assert.Null(Parse(Row.Insert(1, extra + ",")));
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(step, "a"));
        Assert.False(progress.TryStart(Assert.Single(Parse(Row.Replace("Тест", "тест").Replace("select", "SELECT"))!.Steps), "a"));
        Assert.True(progress.TryStart(Assert.Single(Parse(Row.Replace(":2", ":1"))!.Steps), "a"));
    }

    [Theory]
    [InlineData("Тест", " Пароль: секрет")]
    [InlineData("Тест", "Секретный ключ: LOCKVALUE")]
    [InlineData("Тест", "")]
    [InlineData("Тест", "слово\\n")]
    [InlineData("select", "left")]
    [InlineData("quote", "word")]
    [InlineData("quote", "document")]
    [InlineData("quote", "selection")]
    [InlineData("quote", "2")]
    [InlineData(":2", ":null")]
    [InlineData(":2", ":0")]
    [InlineData(":2", ":-1")]
    [InlineData(":2", ":1.5")]
    public void InconsistentTool(string original, string invalid) =>
        Assert.Null(Parse(Row.Replace(original, invalid)));
}
