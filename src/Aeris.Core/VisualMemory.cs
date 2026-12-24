namespace Aeris.Core;

public enum ObservationMode { Economy, Balanced, Maximum, Manual }
public enum Detail { Adaptive, Overview, CloseUp }
public sealed record VisionSettings(ObservationMode Mode = ObservationMode.Balanced, int MaxFps = 12,
    Detail Quality = Detail.Adaptive, int MaxPixels = 1280, int DurationSeconds = 30, int MemoryMiB = 64)
{
    public int Fps(bool active) => Mode switch
    {
        ObservationMode.Economy => active ? 5 : 1,
        ObservationMode.Maximum => active ? 30 : 5,
        ObservationMode.Manual => Math.Clamp(MaxFps, 1, 30),
        _ => active ? 12 : 2
    };
}

public readonly record struct Pointer(long Time, int X, int Y, long Display, Surface? Source = null, int Left = 0, int Top = 0)
{
    public long Size => 96 + 2L * ((Source?.App.Length ?? 0) + (Source?.Window.Length ?? 0) +
        (Source?.Site?.Length ?? 0) + (Source?.Tab?.Length ?? 0));
}
public sealed record ScreenLine(string Text, int Left, int Top, int Right, int Bottom)
{
    public bool Contains(Pointer p) => p.X >= Left && p.Y >= Top && p.X < Right && p.Y < Bottom;
    internal long Size => 72 + 2L * Text.Length;
}

public sealed record Moment(long Time, Pointer? Pointer, long Display, byte[] Frame, string Summary, bool Key,
    Surface? Source = null, ScreenLine[]? Lines = null)
{
    public long Size => Frame.LongLength + Summary.Length * 2L + 160 + (Pointer?.Size ?? 0) +
        (Lines?.Sum(line => line.Size) ?? 0) + 2L * ((Source?.App.Length ?? 0) + (Source?.Window.Length ?? 0) +
            (Source?.Site?.Length ?? 0) + (Source?.Tab?.Length ?? 0));
}

public sealed class VisualMemory
{
    readonly Lock sync = new();
    readonly LinkedList<Pointer> pointers = new();
    readonly LinkedList<Moment> recent = new(), keys = new(), notes = new();
    long recentSize, keySize, noteSize, lastPointer, pointerSize;
    public long Bytes { get { lock (sync) return recentSize + keySize + noteSize + pointerSize; } }
    public int Count { get { lock (sync) return recent.Count; } }
    public long? OldestRecent { get { lock (sync) return recent.First?.Value.Time; } }
    public int KeyCount { get { lock (sync) return keys.Count; } }

    public void Point(Pointer p, VisionSettings settings)
    {
        lock (sync)
        {
            if (pointers.Count == 0 || p.Time >= lastPointer) { pointers.AddLast(p); lastPointer = p.Time; pointerSize += p.Size; }
            Trim(p.Time, settings);
        }
    }

    public Pointer? At(long time, long? display = null)
    {
        lock (sync)
        {
            for (var n = pointers.Last; n != null; n = n.Previous)
                if (n.Value.Time <= time && (display == null || n.Value.Display == display)) return n.Value;
            return null;
        }
    }

    public void Push(Moment item, VisionSettings settings)
    {
        lock (sync)
        {
            recent.AddLast(item);
            recentSize += item.Size;
            Trim(item.Time, settings);
        }
    }

    // Use acquisition timestamps, never the arrival time of an ASR callback.
    // Count only frames still present in the bounded local buffer.
    public int SamplesBetween(long start, long end, long display)
    {
        lock (sync)
        {
            int count = 0;
            for (var n = recent.Last; n != null && n.Value.Time >= start; n = n.Previous)
                if (n.Value.Time <= end && n.Value.Display == display) count++;
            return count;
        }
    }

    public void Expire(long now, VisionSettings settings)
    {
        lock (sync) Trim(now, settings);
    }

    void Trim(long now, VisionSettings settings)
    {
        long limit = Math.Max(1L, settings.MemoryMiB) * 1024 * 1024;
        long before = now - settings.DurationSeconds * 1000L;
        while (pointers.First is { Value: var first } && (first.Time < before || pointerSize > limit / 16))
        {
            pointerSize -= first.Size;
            pointers.RemoveFirst();
        }
        while (recent.First is { Value: var old } && (old.Time < before || recentSize > limit * 3 / 4))
        {
            recent.RemoveFirst();
            recentSize -= old.Size;
            if (old.Key) { keys.AddLast(old); keySize += old.Size; }
            else Array.Clear(old.Frame);
        }
        while (keySize > limit / 8)
        {
            var old = keys.First!.Value;
            keys.RemoveFirst();
            keySize -= old.Size;
            Array.Clear(old.Frame);
            if (string.IsNullOrWhiteSpace(old.Summary)) continue;
            var note = old with { Frame = [], Pointer = null, Lines = null };
            notes.AddLast(note);
            noteSize += note.Size;
        }
        while (noteSize > limit / 16)
        {
            noteSize -= notes.First!.Value.Size;
            notes.RemoveFirst();
        }
    }

    public ScreenLine? ObjectAt(Pointer point, long when)
    {
        if (point.Source == null || when < point.Time || when - point.Time > 250) return null;
        lock (sync)
        {
            // Only the most recent changed frame at or before the spoken word can identify the object.
            var frame = recent.Last;
            while (frame != null && (frame.Value.Display != point.Display || frame.Value.Time > when || frame.Value.Frame.Length == 0))
                frame = frame.Previous;
            var scene = frame?.Value;
            if (scene == null || scene.Source != point.Source || scene.Lines == null) return null;
            var hits = scene.Lines.Where(l => l.Contains(point) && !l.Text.Contains(Privacy.Hidden)).Take(2).ToArray();
            return hits.Length == 1 ? hits[0] : null;
        }
    }

    // Compare the first and last OCR observations taken during speech. Never
    // attribute a foreground switch, an empty OCR result, or ASR latency to
    // changes inside a document. Only the current view can disclose a label.
    public string[] Appeared(long from, long through, long display, Surface source)
    {
        ScreenLine[]? first = null, last = null;
        lock (sync)
        {
            for (var n = recent.Last; n != null && n.Value.Time >= from; n = n.Previous)
            {
                var item = n.Value;
                if (item.Time > through) continue;
                if (item.Display != display || item.Source != source) return [];
                if (item.Lines is not { Length: > 0 } lines) continue;
                last ??= lines;
                first = lines;
            }
        }
        if (first == null || last == null || first == last) return [];
        return StatusEvidence.Changes(first.Select(l => l.Text), last.Select(l => l.Text));
    }

    static int Score(HashSet<string> wanted, string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return -1;
        if (wanted.Count == 0) return 1;
        var terms = Conversation.Terms(candidate);
        if (wanted.Any(w => w.All(char.IsDigit) && !terms.Contains(w))) return -1;
        if (wanted.Any(w => !w.All(char.IsDigit)) && !wanted.Any(w => !w.All(char.IsDigit) && terms.Contains(w))) return -1;
        return terms.Count(wanted.Contains);
    }

    public static bool ContainsTopic(string query, string text) =>
        Conversation.Terms(query) is { Count: > 0 } terms && terms.IsSubsetOf(Conversation.Terms(text));

    // Keep approximate recall for conversation. A foreground switch needs every
    // requested term on one screen and must distinguish two different sources.
    public Surface[] MatchingWindows(string topic, long display)
    {
        var terms = Conversation.Terms(topic);
        if (terms.Count == 0) return [];
        return Snapshot(display).Where(m => m.Source.HasValue && terms.IsSubsetOf(Conversation.Terms(m.Summary)))
            .Select(m => m.Source!.Value).Distinct().Take(2).ToArray();
    }

    Moment[] Snapshot(long display)
    {
        lock (sync) return notes.Concat(keys).Concat(recent).Where(x => x.Display == display && x.Summary.Length > 0).ToArray();
    }

    public Moment? Recall(string query, long display)
    {
        var words = Conversation.Terms(query);
        return Snapshot(display).Select(m => (m, score: Score(words, m.Summary))).Where(x => x.score > 0)
            .OrderByDescending(x => x.score).ThenByDescending(x => x.m.Time).Select(x => x.m).FirstOrDefault();
    }

    public string[] RecentEvents(long display, Boundaries boundaries, int max = 5)
    {
        if (max <= 0) return [];
        var list = new List<string>();
        string? previous = null;
        lock (sync)
        {
            foreach (var item in recent)
            {
                if (item.Display != display || item.Source is not { } source || !boundaries.Allows(source)) continue;
                if (string.IsNullOrWhiteSpace(item.Summary)) continue;
                var firstLine = item.Summary.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
                var clean = Privacy.Clean(firstLine);
                if (clean.Length == 0 || clean.Contains(Privacy.Hidden)) continue;
                var label = $"{source.App}: {(clean.Length <= 120 ? clean : clean[..120] + "…")}";
                if (label == previous) continue;
                previous = label;
                list.Add(label);
            }
        }
        return list.Count <= max ? [.. list] : [.. list.TakeLast(max)];
    }

    public void Describe(long time, long display, string text, VisionSettings settings, ScreenLine[]? lines = null)
    {
        lock (sync)
        {
            long Update(LinkedList<Moment> queue)
            {
                for (var node = queue.Last; node != null && node.Value.Time >= time; node = node.Previous)
                {
                    var item = node.Value;
                    if (item.Time != time || item.Display != display) continue;
                    node.Value = item with { Summary = item.Summary + "\n" + text[..Math.Min(text.Length, 2000)],
                        Lines = lines, Key = item.Key || text.Length > 0 };
                    return node.Value.Size - item.Size;
                }
                return 0;
            }
            recentSize += Update(recent);
            keySize += Update(keys);
            Trim(Math.Max(lastPointer, time), settings);
        }
    }

    public void Clear()
    {
        lock (sync)
        {
            foreach (var moment in recent.Concat(keys)) Array.Clear(moment.Frame);
            recent.Clear();
            pointers.Clear();
            keys.Clear();
            notes.Clear();
            recentSize = keySize = noteSize = pointerSize = lastPointer = 0;
        }
    }
}
