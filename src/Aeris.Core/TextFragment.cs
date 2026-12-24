using System.Globalization;

namespace Aeris.Core;

// Windows indexes UTF-16 code units. Accept one continuous selection or insertion point
// on text element boundaries. Never locate it by searching for the selected words.
public sealed class TextFragment
{
    public const int MaxDocument = 24_000;
    public const int MaxContent = 6_000;
    public string Document { get; }
    public int Start { get; }
    public string Selected { get; }
    public int End => Start + Selected.Length;

    TextFragment(string document, int start, int end)
    {
        Document = document;
        Start = start;
        Selected = document[start..end];
    }

    static bool Boundaries(string text, int start, int end)
    {
        var offsets = StringInfo.ParseCombiningCharacters(text);
        return (start == text.Length || Array.BinarySearch(offsets, start) >= 0) &&
            (end == text.Length || Array.BinarySearch(offsets, end) >= 0);
    }

    static bool Visible(string value) => !value.Contains(Privacy.Hidden) && Privacy.Clean(value) == value &&
        !value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));

    public static TextFragment? Capture(string source, int start, int end, bool allowCaret = false)
    {
        if (source.Length > MaxDocument || start < 0 || end < start || end > source.Length ||
            !Boundaries(source, start, end) || !Visible(source)) return null;
        string selected = source[start..end].ReplaceLineEndings("\n");
        if (selected.Length == 0 && !allowCaret) return null;
        if (selected.Length > 0 && (selected.Length > MaxContent || string.IsNullOrWhiteSpace(selected) ||
            !Visible(selected))) return null;
        int offset = source[..start].ReplaceLineEndings("\n").Length;
        return new(source.ReplaceLineEndings("\n"), offset, offset + selected.Length);
    }

    public bool Same(TextFragment other) =>
        Start == other.Start && Selected == other.Selected && Document == other.Document;

    public string? Replace(string replacement)
    {
        string insert = replacement.ReplaceLineEndings("\n");
        if (string.IsNullOrWhiteSpace(insert) || insert.Length > MaxContent || !Visible(insert)) return null;
        string output = Document[..Start] + insert + Document[End..];
        if (output.Length > MaxDocument || !Boundaries(output, Start, Start + insert.Length) || !Visible(output))
            return null;
        return output;
    }
}
