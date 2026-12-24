namespace Aeris.Core;

public enum PointerAction { Identify, Press, Drag }

public readonly record struct SpokenPoint(Pointer Position, long Time);
public sealed record PointMatch(SpokenPoint From, SpokenPoint? To);

// A plan can refer to words from the current utterance, never to coordinates.
// Word times and the local pointer trace stay on the computer.
public sealed record Pointing(PointerAction Action, string Source, string? Destination = null)
{
    static bool Word(string text) => text.Length is > 0 and <= 80 && text.All(char.IsLetterOrDigit) && text.Any(char.IsLetter);
    public bool Valid => Enum.IsDefined(Action) && Word(Source) && (Action == PointerAction.Drag
        ? Destination != null && Word(Destination) && Commands.Normalize(Source) != Commands.Normalize(Destination)
        : Destination == null);

    static int UniqueIndex(string[] words, string text)
    {
        var key = Commands.Normalize(text);
        int index = Array.IndexOf(words, key);
        return index >= 0 && Array.LastIndexOf(words, key) == index ? index : -1;
    }

    public bool InRequest(string goal)
    {
        if (!Valid) return false;
        var tokens = Commands.Normalize(goal).Split(' ');
        int start = UniqueIndex(tokens, Source);
        return start >= 0 && (Destination == null || UniqueIndex(tokens, Destination) > start);
    }

    static SpokenPoint? Locate(SpokenWord word, VisualMemory memory, long display)
    {
        if (word.Start < 0 || word.End <= word.Start) return null;
        long time = word.Start + (word.End - word.Start) / 2;
        var point = memory.At(time);
        return point is { Source: not null, Time: >= 0 } p && p.Display == display && time - p.Time <= 250 ? new(p, time) : null;
    }

    public static bool Available(SpokenWord[] words, VisualMemory memory, long display) =>
        Array.Exists(words, word => Locate(word, memory, display) != null);

    public PointMatch? Bind(string goal, SpokenWord[] words, VisualMemory memory, long display)
    {
        if (!InRequest(goal)) return null;
        var tokens = Array.ConvertAll(words, w => Commands.Normalize(w.Text));
        int a = UniqueIndex(tokens, Source);
        if (a < 0 || Locate(words[a], memory, display) is not { } from) return null;
        if (Destination == null) return new(from, null);
        int b = UniqueIndex(tokens, Destination);
        if (b <= a || words[b].Start < words[a].End || Locate(words[b], memory, display) is not { } to ||
            to.Position.Source != from.Position.Source || to.Position.Time <= from.Position.Time) return null;
        return new(from, to);
    }
}
