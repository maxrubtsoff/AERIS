using System.Collections.Concurrent;
using System.Security.Cryptography;
using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.Recording;

internal sealed class SessionRecorder
{
    readonly Archive archive;
    readonly ProtectedScreen source;
    readonly Workspace workspace;
    readonly Boundaries rules;
    readonly Func<Display> current;
    readonly Func<bool> enabled;
    readonly bool devices;
    readonly Action<string> warn;
    readonly CancellationTokenSource stop = new();
    readonly ConcurrentQueue<(Track Track, long At, long Revision, byte[] Bytes)> audio = new();
    readonly long began = Environment.TickCount64;
    readonly Task<Clip> result;
    volatile AppWindow? audible;
    long samples;

    internal long Frames => Interlocked.Read(ref samples);
    internal Archive Archive => archive;
    internal Task<Clip> Completion => result;

    internal SessionRecorder(Archive archive, ProtectedScreen source, Workspace workspace, Boundaries rules,
        Func<Display> current, Func<bool> enabled, bool devices, Action<string> warn)
    {
        this.archive = archive;
        this.source = source;
        this.workspace = workspace;
        this.rules = rules;
        this.current = current;
        this.enabled = enabled;
        this.devices = devices;
        this.warn = warn;
        result = Task.Run(Run);
    }

    internal void Stop() => stop.Cancel();

    internal void Audio(Track type, long stamp, byte[] bytes)
    {
        if (stop.IsCancellationRequested || !enabled() || audio.Count >= 512 ||
            (type == Track.System ? !archive.Settings.SystemAudio : !archive.Settings.Microphone))
        {
            CryptographicOperations.ZeroMemory(bytes);
            return;
        }
        audio.Enqueue((type, Math.Max(0, stamp - began), rules.Revision, bytes));
    }

    void FlushAudio(ClipWriter writer, bool valid)
    {
        while (audio.TryDequeue(out var packet))
        {
            try
            {
                if (valid && packet.Revision == rules.Revision && packet.Bytes.Length is > 0 and <= 32000)
                    writer.Write(packet.Track, packet.At, packet.Bytes);
            }
            finally { CryptographicOperations.ZeroMemory(packet.Bytes); }
        }
    }

    async Task<Clip> Run()
    {
        using var writer = archive.Start();
        var ct = stop.Token;
        var settings = archive.Settings;
        var taps = new AudioTaps(Audio, kind => warn(kind == Track.System ?
            "Не удалось записать звук активного приложения." : "Микрофон для записи недоступен."));
        var images = settings.Illustrations ? new RecordingImages() : null;
        bool blank = false;
        long duration;
        try
        {
            if (devices && settings.Microphone) taps.StartMicrophone(() => !ct.IsCancellationRequested && enabled());
            while (!ct.IsCancellationRequested)
            {
                long time = Environment.TickCount64;
                var screen = current();
                var scene = enabled() ? await source.Read(ct, images).ConfigureAwait(false) : null;
                if (scene == null) images?.Clear();
                ct.ThrowIfCancellationRequested();
                bool Valid() => enabled() && scene != null && scene.StillAllowed(workspace, rules, current()) &&
                    images?.Allowed(workspace) != false;
                if (devices && settings.SystemAudio)
                {
                    var front = Native.GetForegroundWindow();
                    var app = Valid() ? scene!.Windows.FirstOrDefault(w => w.Window.Handle == front)?.Window : null;
                    audible = app != null && workspace.IsolatedAudio(app) ? app : null;
                    await taps.Follow(audible?.Pid ?? 0, () => !ct.IsCancellationRequested && enabled()
                        && audible is { } item && Native.GetForegroundWindow() == item.Handle && workspace.Visible(item))
                        .ConfigureAwait(false);
                }
                ct.ThrowIfCancellationRequested();
                bool live = Valid();
                FlushAudio(writer, live);
                if (live || !blank)
                {
                    var view = live ? scene! : new ScreenView(time, screen, rules.Revision, [], null);
                    var picture = live && images != null ? view.LocalRecording(images) : view.Image(1920);
                    ct.ThrowIfCancellationRequested();
                    if (live && !Valid()) continue;
                    writer.Write(Track.Video, Math.Max(0, view.At - began), picture.Bytes);
                    Interlocked.Increment(ref samples);
                    blank = !live;
                }
                int delay = Math.Max(1, (int)(1000d / settings.Rate - (Environment.TickCount64 - time)));
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            images?.Clear();
            duration = Environment.TickCount64 - began;
            audible = null;
            try { await taps.DisposeAsync().ConfigureAwait(false); }
            finally { FlushAudio(writer, samples > 0 && !blank); }
        }
        return writer.Finish(duration);
    }
}
