using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum TextPart { Document, Line, Word, Quote, Selection }
public enum TextPosition { Select, Start, End }

// Positions are resolved from a local snapshot. Model responses may identify
// a unit or quote, never send a raw offset or a keyboard shortcut.
public sealed record TextMove(TextPart Part, TextPosition Position, int? Number = null, string? Quote = null)
{
    static readonly Regex words = new(@"[\p{L}\p{Nd}][\p{L}\p{M}\p{Nd}]*(?:[-'’][\p{L}\p{Nd}][\p{L}\p{M}\p{Nd}]*)*",
        RegexOptions.NonBacktracking);

    public bool Valid => Enum.IsDefined(Part) && Enum.IsDefined(Position) &&
        Number is not (<= 0 or > TextFragment.MaxDocument) &&
        (Part is TextPart.Line or TextPart.Word or TextPart.Quote || Number == null) &&
        (Part != TextPart.Selection || Position != TextPosition.Select) &&
        (Part == TextPart.Quote
            ? Quote is { Length: > 0 and <= 240 } && Quote.Trim() == Quote && !Quote.Any(char.IsControl) &&
                !Quote.Contains(Privacy.Hidden) && Privacy.Clean(Quote) == Quote
            : Quote == null);

    public TextFragment? Resolve(TextFragment current)
    {
        if (!Valid) return null;
        var source = current.Document;
        (int Start, int End)? bounds = Part switch
        {
            TextPart.Document => (0, source.Length),
            TextPart.Selection when current.Selected.Length != 0 => (current.Start, current.End),
            TextPart.Line => Unit(current, Lines(source)),
            TextPart.Word => Unit(current, Words(source)),
            TextPart.Quote => Find(source),
            _ => null
        };
        if (bounds is not { } target) return null;
        if (Part == TextPart.Quote && TextFragment.Capture(source, target.Start, target.End) == null) return null;
        return TextFragment.Capture(source, Position == TextPosition.End ? target.End : target.Start,
            Position == TextPosition.Start ? target.Start : target.End, allowCaret: Position != TextPosition.Select);
    }

    (int, int)? Unit(TextFragment current, IEnumerable<(int Start, int End)> ranges)
    {
        int position = 0;
        foreach (var range in ranges)
        {
            position++;
            if (Number is { } n ? n == position : range.Start <= current.Start && current.End <= range.End) return range;
        }
        return null;
    }

    static IEnumerable<(int, int)> Lines(string source)
    {
        int start = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i] != '\n') continue;
            yield return (start, i);
            start = i + 1;
        }
        yield return (start, source.Length);
    }

    static IEnumerable<(int, int)> Words(string source)
    {
        foreach (Match match in words.Matches(source))
            yield return (match.Index, match.Index + match.Length);
    }

    (int, int)? Find(string source)
    {
        int seen = 0;
        (int, int)? only = null;
        var quote = Quote!;
        for (int i = 0; i < source.Length;)
        {
            int at = source.IndexOf(quote, i, StringComparison.OrdinalIgnoreCase);
            if (at < 0) break;
            if (Number == null && only != null) return null;
            int end = at + quote.Length;
            if (++seen == Number) return (at, end);
            only = (at, end);
            i = Number == null ? at + 1 : end;
        }
        return Number == null ? only : null;
    }
}
