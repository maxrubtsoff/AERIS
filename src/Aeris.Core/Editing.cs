using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum EditKind { Read, Write, Paragraph, Restore, Create, Append }
public sealed record EditRequest(EditKind Kind, string Label, string Value, string? App = null, int Index = 0)
{
    static readonly Regex nonEmptyLine = new(@"[^\r\n]+", RegexOptions.NonBacktracking);

    public string? Apply(string text)
    {
        if (Kind == EditKind.Write || Kind == EditKind.Create) return Value;
        if (Kind == EditKind.Append) return text.Length == 0 ? Value : text.TrimEnd('\r', '\n') +
            (text.Contains("\r\n") ? "\r\n" : "\n") + Value;
        if (Kind != EditKind.Paragraph || Index <= 0 || Value.IndexOfAny(['\r', '\n']) >= 0) return null;
        var lines = nonEmptyLine.Matches(text)
            .Where(m => !string.IsNullOrWhiteSpace(m.Value));
        var range = lines.ElementAtOrDefault(Index - 1);
        return range == null ? null : text[..range.Index] + Value + text[(range.Index + range.Length)..];
    }
}

public sealed record TextRevision(Surface Source, string Field, string Before, string After);

// Only current-session edits. Never overwrite manual input when undoing an older change.
public sealed class Edits
{
    readonly Dictionary<(Surface, string), Stack<TextRevision>> byField = [];
    public void Remember(TextRevision edit)
    {
        var key = (edit.Source, edit.Field);
        if (!byField.TryGetValue(key, out var changes)) byField[key] = changes = new();
        if (changes.TryPeek(out var old) && old.After != edit.Before) changes.Clear();
        if (edit.After != edit.Before) changes.Push(edit);
    }

    public string? Restore(Surface source, string key, string current) =>
        byField.TryGetValue((source, key), out var changes) && changes.TryPeek(out var edit) && edit.After == current
        ? edit.Before : null;

    public void Reverted(Surface source, string key) => byField[(source, key)].Pop();
    public void Clear() => byField.Clear();
}
