using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed record EarlyRead(long Segment, AppWindow Window, Display Display, long Revision,
        long Activity, CancellationTokenSource Lifetime)
    {
        public Inspection? Value { get; set; }
        public long At { get; set; }
        public string[]? FirstLabels { get; set; }
        public long FirstAt { get; set; }
    }

    sealed record SpokenView(long From, long Through, Display Display, long Revision, long Rules, EarlyRead? Early);

    EarlyRead? earlyRead;
    long inputEpoch;
    internal long InputEpoch => Interlocked.Read(ref inputEpoch);

    // Runs only on the dispatcher. The input thread invalidates the result without waiting for UIA.
    void ForgetRead()
    {
        if (earlyRead is not { } old) return;
        earlyRead = null;
        old.Lifetime.Cancel();
    }

    void PrepareObservation(long start)
    {
        if (moving || Control.Paused || Muted || Pending != null || hearing && start != listeningSince) return;
        // Passive work only. The speaker may still change the destination.
        Observer.Signal(important: true);
        if (!isolated && Options.Tools.Contains(Tool.Integration))
            installed ??= Task.Run(InstalledPrograms.Read);
        if (earlyRead?.Segment == start) return;
        Track();
        if (target == 0 || target != Native.GetForegroundWindow() || Workspace.Identify(target) is not { } window ||
            !Workspace.Allows(window)) return;
        ForgetRead();
        var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        earlyRead = new(start, window, Screen, Protection.Revision, InputEpoch, lifetime);
        _ = PrepareObservation(earlyRead);
    }

    async Task PrepareObservation(EarlyRead item)
    {
        using var lifetime = item.Lifetime;
        var ct = lifetime.Token;
        try
        {
            bool Current() => !closed && earlyRead == item && !ct.IsCancellationRequested &&
                item.Display == Screen && item.Revision == Protection.Revision && !moving &&
                Native.GetForegroundWindow() == item.Window.Handle && Workspace.Identify(item.Window.Handle) == item.Window &&
                Workspace.Allows(item.Window);

            // One UIA read at a time. Coalesce bursts of paints while a read is
            // pending. A silent window never causes a polling loop of UIA scans.
            long changes = -1;
            while (Current())
            {
                if (changes != Observer.Changes)
                {
                    changes = Observer.Changes;
                    var data = await Task.Run(() =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return Workspace.Allows(item.Window) && item.Revision == Protection.Revision &&
                            Screen == item.Display && Native.GetForegroundWindow() == item.Window.Handle
                            ? Inspection.Read(item.Window, item.Display, ct) : null;
                    }, ct).WaitAsync(ct);
                    if (data == null || !Current() || data.Caption != Privacy.Clean(Native.Title(item.Window.Handle))) return;
                    long at = Environment.TickCount64;
                    // Do not replace an in-speech observation by a later paint
                    // while the final transcript is still being decoded.
                    if (endpoint > 0 && at > endpoint && item.Value != null) break;
                    if (item.Value == null || item.Value.DocumentVersion != data.DocumentVersion ||
                        item.Value.Caption != data.Caption)
                    {
                        item.FirstAt = at;
                        item.FirstLabels = Labels(data).Take(512).ToArray();
                    }
                    item.Value = data;
                    item.At = at;
                    Trace?.Invoke("read-ahead");
                }
                if (!hearing || endpoint > 0) break;
                await Task.Delay(320, ct);
            }
            if (Current()) await Task.Delay(Timeout.Infinite, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or
            System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException or
            UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { }
        finally
        {
            if (earlyRead == item) earlyRead = null;
        }
    }

    static IEnumerable<string> Labels(Inspection data) => data.Elements
        .Where(f => !f.Protected && f.Kind is "Text" or "StatusBar" or "Button" or "Hyperlink")
        .Select(f => f.Label).Where(l => l.Length is > 0 and <= 200);

    SpokenView? TakeRead(long? segment)
    {
        if (hearing && segment != listeningSince || moving) return null;
        var item = earlyRead is { Value: not null } read && read.Segment == segment ? read : null;
        ForgetRead();
        if (!hearing || speechScreen != screenRevision || endpoint <= voicedAt)
            return item == null ? null : new(0, 0, Screen, screenRevision, Protection.Revision, item);
        return new(voicedAt, endpoint, Screen, screenRevision, Protection.Revision, item);
    }
}
