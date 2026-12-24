namespace Aeris.Cloud;

public readonly record struct StreamDelta(string Text, int Offset, int Attempt = 0);

// Reassembles streamed text deltas strictly in order and at most once.
// Protects streaming step execution from duplicate chunks, reordered chunks,
// and retried attempts that diverge from already-emitted text.
public sealed class StreamGuard
{
    public const int MaxPending = 256;

    string got = "";
    readonly Dictionary<int, string> pending = [];

    public string Text { get; private set; } = "";
    public int Attempt { get; private set; }
    public int Repeats { get; private set; }
    public int Reordered { get; private set; }
    public int Restarts { get; private set; }
    public int Missing => pending.Count;
    public string? Diverged { get; private set; }

    public string Feed(string chunk)
    {
        if (Diverged != null || string.IsNullOrEmpty(chunk)) return "";
        got += chunk;
        return Emit();
    }

    public string Feed(StreamDelta delta)
    {
        if (Diverged != null) return "";
        if (delta.Attempt < Attempt)
        {
            Repeats++;
            return "";
        }
        if (delta.Attempt > Attempt)
        {
            Attempt = delta.Attempt;
            Restarts++;
            got = "";
            pending.Clear();
        }
        int o = delta.Offset;
        string s = delta.Text ?? "";
        if (o < 0) return Stop("Отрицательное смещение фрагмента потока.");
        if (s.Length == 0) return "";
        int end = o + s.Length;
        int have = got.Length;
        if (end <= have)
        {
            if (!got.AsSpan(o, s.Length).SequenceEqual(s))
                return Stop("Повторённый фрагмент потока отличается от уже полученного текста.");
            Repeats++;
            return "";
        }
        if (o > have)
        {
            if (pending.TryGetValue(o, out var existing))
            {
                if (existing != s) return Stop("Конфликт фрагментов потока на одном смещении.");
                Repeats++;
                return "";
            }
            if (pending.Count >= MaxPending)
                return Stop("Слишком много фрагментов потока вне порядка.");
            pending[o] = s;
            Reordered++;
            return "";
        }
        int overlap = have - o;
        if (!got.AsSpan(o, overlap).SequenceEqual(s.AsSpan(0, overlap)))
            return Stop("Перекрытие фрагмента потока не совпадает с полученным текстом.");
        got += s[overlap..];
        Drain();
        return Emit();
    }

    void Drain()
    {
        while (pending.Count > 0)
        {
            int have = got.Length;
            var ready = pending.Keys.Where(o => o <= have).OrderBy(o => o).ToArray();
            if (ready.Length == 0) return;
            foreach (int o in ready)
            {
                string s = pending[o];
                pending.Remove(o);
                if (o + s.Length <= got.Length)
                {
                    if (!got.AsSpan(o, s.Length).SequenceEqual(s))
                    {
                        Stop("Повторённый отложенный фрагмент отличается от полученного текста.");
                        return;
                    }
                    continue;
                }
                int overlap = got.Length - o;
                if (!got.AsSpan(o, overlap).SequenceEqual(s.AsSpan(0, overlap)))
                {
                    Stop("Перекрытие отложенного фрагмента не совпадает с полученным текстом.");
                    return;
                }
                got += s[overlap..];
            }
        }
    }

    string Emit()
    {
        if (Diverged != null) return "";
        int n = Text.Length;
        if (got.Length <= n)
        {
            if (!Text.AsSpan(0, got.Length).SequenceEqual(got))
                return Stop("Повторная попытка модели разошлась с уже выполненным началом ответа.");
            return "";
        }
        if (!got.AsSpan(0, n).SequenceEqual(Text))
            return Stop("Повторная попытка модели разошлась с уже выполненным началом ответа.");
        string fresh = got[n..];
        Text = got;
        return fresh;
    }

    string Stop(string reason)
    {
        Diverged = reason;
        pending.Clear();
        return "";
    }
}
