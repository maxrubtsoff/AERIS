using System.Text.RegularExpressions;

namespace Aeris.Core;

// Keep compound identifiers and decimal parts intact. A number inside another
// identifier is not independent evidence for a reference to a visible row.
public static class ScreenQuote
{
    static readonly Regex words = new(@"[\p{L}\d]+(?:[-‐‑/.,][\p{L}\d]+)*", RegexOptions.NonBacktracking);

    static string[] Tokens(string text) => words.Matches(text.Replace('ё', 'е').Replace('Ё', 'Е').ToUpperInvariant())
        .Select(match => match.Value).ToArray();

    public static bool Contains(string text, string quote) => Match(text, quote, prefix: false);
    public static bool StartsWith(string text, string quote) => Match(text, quote, prefix: true);

    static bool Match(string text, string quote, bool prefix)
    {
        if (string.IsNullOrWhiteSpace(quote) || text.Contains(Privacy.Hidden) || quote.Contains(Privacy.Hidden)) return false;
        var phrase = Tokens(quote);
        if (phrase.Length == 0) return false;
        var index = Tokens(text).AsSpan().IndexOf(phrase);
        return prefix ? index == 0 : index >= 0;
    }
}
