namespace Aeris.Tests;

public class FragmentTests
{
    [Fact]
    public void KeepTheExactOccurrenceAcrossLineBreaks()
    {
        const string text = "А🪁\r\nСнег\r\nТихо\r\nСнег\r\nТихо\r\nДальше";
        int pos = text.LastIndexOf("Снег", StringComparison.Ordinal);
        var selected = TextFragment.Capture(text, pos, pos + "Снег\r\nТихо".Length)!;
        Assert.Equal("Снег\nТихо", selected.Selected);
        Assert.Equal("А🪁\nСнег\nТихо\nСнег\nТихо\nДальше", selected.Document);
        Assert.Equal("А🪁\nСнег\nТихо\n  Новый\nряд \nДальше", selected.Replace("  Новый\r\nряд "));
        Assert.True(selected.Same(TextFragment.Capture(selected.Document, selected.Start, selected.End)!));
        int first = text.IndexOf("Снег", StringComparison.Ordinal);
        Assert.False(selected.Same(TextFragment.Capture(text, first, first + "Снег\r\nТихо".Length)!));
        Assert.False(selected.Same(TextFragment.Capture(text + "!", pos, pos + "Снег\r\nТихо".Length)!));
    }

    [Theory]
    [InlineData("е\u0308лка", 1, 2)]
    [InlineData("е\u0308лка", 0, 1)]
    [InlineData("aa🪁bc", 1, 3)]
    [InlineData("x🧑‍🍳 1", 1, 3)]
    [InlineData("А\r\nБ", 0, 2)]
    [InlineData("A\r\nB", 2, 4)]
    [InlineData("x", 0, 0)]
    [InlineData("x", -1, 1)]
    [InlineData("x", 1, 4)]
    [InlineData("x", 1, 0)]
    [InlineData("А б", 1, 2)]
    [InlineData("Пароль: участок", 8, 15)]
    [InlineData("A\0B", 0, 1)]
    public void RequireSafeTextAndWholeTextElements(string s, int start, int end) =>
        Assert.Null(TextFragment.Capture(s, start, end));

    [Fact]
    public void ValidateTheFinalDocumentIncludingTheJoins()
    {
        var fragment = TextFragment.Capture("abcd", 1, 3)!;
        Assert.Null(fragment.Replace("\u0308"));
        Assert.Null(fragment.Replace("   "));
        Assert.Null(fragment.Replace("\0"));
        Assert.Null(fragment.Replace("password: anything"));
        Assert.Null(fragment.Replace(Privacy.Hidden));
        Assert.Equal("a🧑‍🍳d", fragment.Replace("🧑‍🍳"));
        Assert.Null(TextFragment.Capture("Пар-: маркер", 3, 4)!.Replace("оль"));
        Assert.Null(TextFragment.Capture(new string('Ж', TextFragment.MaxContent + 1), 0, TextFragment.MaxContent + 1));
        Assert.Null(TextFragment.Capture(new string('Ж', TextFragment.MaxDocument + 1), 0, 2));
        Assert.Null(fragment.Replace(new string('Я', TextFragment.MaxContent + 1)));
    }
}
