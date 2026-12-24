namespace Aeris.Core;

// Match a complete visible status or a field followed by a value. A stale label,
// conflicting matches or private text cannot establish the result.
public static class StatusEvidence
{
    static IEnumerable<string> Visible(IEnumerable<string> lines) =>
        lines.Select(Privacy.Clean).Where(s => s.Length > 0 && !s.Contains(Privacy.Hidden));

    static IEnumerable<string> NewLines(IEnumerable<string> before, IEnumerable<string> after)
    {
        var old = before.Select(Commands.Normalize).ToHashSet();
        // Providers can repeat the same text on separate nodes. This is a
        // check of the displayed message only, never a choice of input target.
        return Visible(after).Where(line => !old.Contains(Commands.Normalize(line))).Distinct(StringComparer.Ordinal);
    }

    public static string[] Changes(IEnumerable<string> before, IEnumerable<string> after) =>
        NewLines(before, after).DistinctBy(Commands.Normalize).ToArray();

    // Only emphasize text already present in the shareable observation.
    // Omit an oversized set as a whole so it cannot suggest a partial result.
    public static string[] ForPrompt(IReadOnlyList<string>? changes, string screen)
    {
        if (changes is not { Count: > 0 } || screen.Length == 0) return [];
        int size = 0;
        List<string> visible = [];
        foreach (var line in changes)
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length > 300 || line.Any(char.IsControl) ||
                line.Contains(Privacy.Hidden) || !screen.Contains(line, StringComparison.Ordinal) ||
                Privacy.Clean(line) != line || Privacy.SensitiveField(line)) continue;
            size += line.Length;
            if (size > 1000) return [];
            visible.Add(line);
        }
        return [.. visible];
    }

    // Changes are visible to the model. Offer a specific completion check only
    // for a message that the user actually named, not each progress update.
    public static IEnumerable<string> Candidates(string request, IEnumerable<string> before, IEnumerable<string> after)
    {
        string goal = Value(request);
        return NewLines(before, after).GroupBy(Commands.Normalize)
            .Where(group => group.Key.Length >= 3 && group.Count() == 1).Select(group => group.First())
            .Where(line => goal.Contains(Value(line), StringComparison.Ordinal) && ScreenQuote.Contains(request, line));
    }

    static string Value(string s) => s.Trim().ToLowerInvariant().Replace('ё', 'е');

    public static bool DifferentReading(string observed, string expected)
    {
        static bool Number(string value, out decimal number) => decimal.TryParse(
            value.TrimEnd('%').Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowLeadingSign |
            System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out number);
        var previous = observed[(observed.LastIndexOf(' ') + 1)..];
        if (previous.EndsWith('%') != expected.EndsWith('%') || previous.EndsWith("%%") || expected.EndsWith("%%"))
            return false;
        return Number(previous, out var before) && Number(expected, out var after) && before != after;
    }

    public static string? Confirm(string expected, IEnumerable<string> before, IEnumerable<string> after)
    {
        // Normalizing a command erases signs and punctuation in numbers.
        // Preserve them when comparing the actual content of a result.
        if (Commands.Normalize(expected).Length < 3 || expected.Contains(Privacy.Hidden)) return null;
        string prefix = Value(expected);
        var matching = NewLines(before, after).Where(line =>
        {
            if (Value(line) == prefix) return true;
            int separator = line.IndexOfAny(['·', '—', ':', '|']);
            return separator > 0 && Value(line[..separator]) == prefix;
        }).Take(2).ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }
}
