using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

internal sealed class Observer(Capture source, Func<Display> screen, Func<VisionSettings> configuration, Func<bool> busy,
    Boundaries rules)
{
    internal VisualMemory Memory { get; } = new();
    internal event Action<long, ulong>? Sample;
    internal event Action<string>? Failure;
    readonly Lock sync = new();
    readonly SemaphoreSlim signal = new(0, 1);
    readonly ScreenStability stability = new();
    long significant, speech, boostUntil;
    CancellationTokenSource? active;
    long samples, changes, suppressed, lastSample;
    internal long LastSample => Interlocked.Read(ref lastSample);
    internal long Changes => Interlocked.Read(ref changes);
    internal long Suppressed => Interlocked.Read(ref suppressed);
    internal long Samples => Interlocked.Read(ref samples);
    internal bool Running { get { lock (sync) return active != null; } }
    int reading;

    internal void Boost(long durationMs = 2000)
    {
        long target = Environment.TickCount64 + Math.Max(0, durationMs);
        lock (sync)
        {
            if (active == null) return;
            if (target > Interlocked.Read(ref boostUntil)) Interlocked.Exchange(ref boostUntil, target);
            if (signal.CurrentCount == 0) signal.Release();
        }
    }

    internal void Signal(bool important, long onset = 0)
    {
        lock (sync)
        {
            if (active == null) return;
            if (important) Interlocked.Exchange(ref significant, Environment.TickCount64);
            if (onset > speech) Interlocked.Exchange(ref speech, onset);
            if (signal.CurrentCount == 0) signal.Release();
        }
    }

    internal void Start()
    {
        lock (sync)
        {
            if (active != null) return;
            signal.Wait(0);
            Interlocked.Exchange(ref significant, 0);
            Interlocked.Exchange(ref speech, 0);
            var cts = active = new();
            _ = Task.Run(() => Monitor(cts.Token));
            _ = Task.Run(() => Cursor(cts.Token));
        }
    }

    internal void Stop(bool clear)
    {
        lock (sync)
        {
            active?.Cancel();
            active = null;
            Interlocked.Exchange(ref lastSample, 0);
            Interlocked.Exchange(ref boostUntil, 0);
            stability.Reset();
            if (clear) { Memory.Clear(); source.Forget(); }
        }
    }

    async Task Cursor(CancellationToken ct)
    {
        bool wasAllowed = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var display = screen();
                var p = source.PointerAt(display);
                lock (sync)
                {
                    ct.ThrowIfCancellationRequested();
                    if (display == screen() && (p.Source != null || wasAllowed))
                        Memory.Point(p, configuration());
                    wasAllowed = p.Source != null;
                }
                await Task.Delay(20, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    async Task Monitor(CancellationToken ct)
    {
        long motion = 0, key = long.MinValue / 2;
        long described = -2000;
        long noted = 0, sampledSpeech = 0;
        long changedAt = 0;
        AppWindow? lastWindow = null;
        bool pending = false;
        ulong previous = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long start = Environment.TickCount64;
                var display = screen();
                var settings = configuration();
                var revision = rules.Revision;
                var priority = Interlocked.Read(ref significant);
                var onset = Interlocked.Read(ref speech);
                bool eventDue = priority > noted && start - priority < 430;
                signal.Wait(0);
                using (var frame = source.Take(display, ct))
                {
                    if (frame != null)
                    {
                        var layer = frame.Layers.First(l => l.Source != null);
                        ulong stamp = frame.Stamp(display.Bounds);
                        bool rawDiff = previous != stamp || lastWindow != layer.Source;
                        var gate = rawDiff
                            ? stability.Evaluate(frame.Time, layer.Source!.Surface, frame.TileStamps(display.Bounds))
                            : new FrameGateDecision(false, false, 0, 0);
                        bool newImage = gate.Meaningful || lastWindow != layer.Source;
                        if (rawDiff && !newImage) Interlocked.Increment(ref suppressed);
                        // Give even a still window a baseline inside the utterance.
                        // A request to capture does not count as a visual change.
                        bool changed = newImage || onset > sampledSpeech ||
                            start - key >= Math.Max(1500, settings.DurationSeconds * 500);
                        if (changed) changedAt = frame.Time;
                        lastWindow = layer.Source;
                        pending |= changed;
                        if (newImage) motion = start;
                        previous = stamp;
                        var pointer = Memory.At(frame.Time, display.Handle);
                        bool important = changed && (start - key >= Math.Min(2000, settings.DurationSeconds * 500)
                            || eventDue && start - key >= 180);
                        if (important) key = start;
                        var jpg = changed ? frame.Overview(important ? 960 : 640) : [];
                        var summary = changed ? source.Title(layer.Source!) : "";
                        if (summary == null) { lastWindow = null; continue; }
                        lock (sync)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (screen() != display || revision != rules.Revision) continue;
                            Memory.Push(new Moment(frame.Time, pointer, display.Handle, jpg, summary, important, layer.Source!.Surface), settings);
                            sampledSpeech = onset;
                            if (newImage) Interlocked.Increment(ref changes);
                            Interlocked.Exchange(ref lastSample, frame.Time);
                            Interlocked.Increment(ref samples);
                        }
                        Sample?.Invoke(frame.Time, stamp);
                        // Keep a pending change until the OCR worker can accept the current contents.
                        // A short-lived notification gets priority even during another task.
                        int spacing = eventDue ? 100 : busy() ? 500 : 260;
                        if (pending && start - described >= spacing && Interlocked.Exchange(ref reading, 1) == 0)
                        {
                            described = start;
                            pending = false;
                            noted = priority;
                            _ = Describe(frame, changedAt, revision, ct);
                        }
                    }
                    else Memory.Expire(start, settings);
                }
                int fps = settings.Fps(busy() || start - motion < 1300 || start < Interlocked.Read(ref boostUntil));
                int Delay(int rate) => Math.Max(1, (int)Math.Ceiling(1000d / rate - (Environment.TickCount64 - start)));
                if (fps == settings.Fps(true)) await Task.Delay(Delay(fps), ct);
                else if (await signal.WaitAsync(Delay(fps), ct))
                {
                    // Coalesce bursts and give the window a chance to paint before capturing.
                    motion = Environment.TickCount64;
                    await Task.Delay(Math.Max(22, Delay(settings.Fps(true))), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            lock (sync)
            {
                if (ct.IsCancellationRequested) return;
                Stop(true);
            }
            Failure?.Invoke(ex.GetType().Name);
        }
    }

    async Task Describe(LocalFrame frame, long changedAt, long revision, CancellationToken ct)
    {
        try
        {
            // Recognize copies the region before its first await. Only the local OCR bitmap survives the frame.
            var layer = frame.Layers.First(l => l.Source != null);
            var text = await Reading.RecognizeWindow(frame, layer, ct);
            var lines = text.Lines.Select(l => new ScreenLine(ProtectedScreen.Clean(l.Text), l.Bounds.Left, l.Bounds.Top,
                l.Bounds.Right, l.Bounds.Bottom)).Where(l => l.Text.Length > 0).Take(250).ToArray();
            lock (sync)
            {
                if (!ct.IsCancellationRequested && revision == rules.Revision && rules.Allows(layer.Source!.Surface))
                    Memory.Describe(changedAt, frame.Screen.Handle, string.Join("\n", lines.Select(l => l.Text)), configuration(), lines);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // OCR is optional. The title and protected local frame remain available.
        }
        finally { Volatile.Write(ref reading, 0); }
    }
}
