using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Aeris.Recording;
using NAudio.Wave;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // One synthetic Silero phrase from an in-memory pipe. Both real devices feed only peak meters.
    static async Task AudioTapTest()
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON")!)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(Path.GetFullPath("tests/speech/phrase.py"));
        using var child = Process.Start(info)!;
        var errors = child.StandardError.ReadToEndAsync();
        var data = await child.StandardOutput.ReadToEndAsync();
        await child.WaitForExitAsync();
        Assert(child.ExitCode == 0, (await errors)[..Math.Min(120, errors.Result.Length)]);
        byte[] pcm = Convert.FromBase64String(data.Trim().Split('\n').Last());
        Assert(pcm.Length is > 6000 and < 128000, "unexpected size");
        var levels = new ConcurrentDictionary<Track, int>();
        var lost = new ConcurrentQueue<Track>();
        await using var taps = new AudioTaps((track, at, block) =>
        {
            int peak = 0;
            foreach (short sample in MemoryMarshal.Cast<byte, short>(block)) peak = Math.Max(peak, Math.Abs((int)sample));
            Array.Clear(block);
            levels.AddOrUpdate(track, peak, (_, old) => Math.Max(old, peak));
        }, lost.Enqueue);
        using var source = new RawSourceWaveStream(new MemoryStream(pcm), AudioTaps.Format);
        using var player = new WasapiPlayerBuilder().Build();
        player.Init(source);
        await taps.Follow(Environment.ProcessId, () => true);
        taps.StartMicrophone(() => true);
        await Task.Delay(350);
        player.Play();
        await Task.Delay(pcm.Length / 32 + 600);
        await taps.Follow(0, () => false);
        Console.WriteLine("Peak only: " + string.Join(", ", levels.Select(p => $"{p.Key} {p.Value}")) +
            " unavailable " + string.Join(",", lost));
        Assert(lost.IsEmpty && levels.GetValueOrDefault(Track.System) > 400 && levels.GetValueOrDefault(Track.Microphone) > 10, "WASAPI capture");
        Console.WriteLine("Audio taps PASS: physical microphone and loopback of this process only, RAM only");
    }
}
