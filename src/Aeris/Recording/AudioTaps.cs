using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Aeris.Recording;

internal sealed class AudioTaps(Action<Track, long, byte[]> receive, Action<Track> failed) : IAsyncDisposable
{
    internal static readonly WaveFormat Format = new(16000, 16, 1);
    WasapiRecorder? microphone, system;
    volatile int process;
    int lastFailure;
    long retryAt;

    // DataAvailable borrows the WASAPI buffer for the duration of this call only.
    void Attach(WasapiRecorder recorder, Track track, Func<bool> enabled)
    {
        recorder.DataAvailable += (samples, flags, _, _) =>
        {
            if (samples.IsEmpty || (flags & AudioClientBufferFlags.Silent) != 0 || !enabled()) return;
            long stamp = Environment.TickCount64 - samples.Length / 32;
            receive(track, stamp, samples.ToArray());
        };
        recorder.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null && enabled()) failed(track);
        };
        recorder.StartRecording();
    }

    internal void StartMicrophone(Func<bool> enabled)
    {
        try
        {
            microphone = new WasapiRecorderBuilder().WithFormat(Format).WithBufferLength(100).Build();
            Attach(microphone, Track.Microphone, enabled);
        }
        catch (Exception) { failed(Track.Microphone); }
    }

    internal async Task Follow(int pid, Func<bool> enabled)
    {
        if (pid == process) return;
        process = 0;
        if (system != null)
        {
            await system.DisposeAsync().ConfigureAwait(false);
            system = null;
        }
        if (pid <= 0 || lastFailure == pid && Environment.TickCount64 < retryAt) return;
        try
        {
            system = await new WasapiRecorderBuilder().WithFormat(Format).WithBufferLength(100)
                .WithProcessLoopback((uint)pid, ProcessLoopbackMode.IncludeTargetProcessTree).BuildAsync().ConfigureAwait(false);
            process = pid;
            Attach(system, Track.System, () => process == pid && enabled());
        }
        catch (Exception)
        {
            lastFailure = pid;
            retryAt = Environment.TickCount64 + 30000;
            process = 0;
            failed(Track.System);
        }
    }

    public async ValueTask DisposeAsync()
    {
        process = 0;
        try { if (microphone != null) await microphone.DisposeAsync().ConfigureAwait(false); }
        finally { if (system != null) await system.DisposeAsync().ConfigureAwait(false); }
    }
}
