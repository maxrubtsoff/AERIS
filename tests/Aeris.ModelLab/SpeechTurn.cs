using System.Diagnostics;
using System.Text.Json;
using System.Net;
using System.Text.RegularExpressions;
using Aeris.Cloud;

namespace Aeris.ModelLab;

// A short pause can release one tentative transcript. Only Inworld's
// completed turn authorises execution, never a fixture or a local hypothesis.
sealed class SpeechTurn
{
    readonly TaskCompletionSource<string> preview = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly object sync = new();
    readonly List<(long stamp, int length)> revisions = [];
    string cloud = "", local = "", confirmed = "";
    bool paused;
    long? planning, ready, originalPlan;
    internal Task Final { get; }
    internal string Confirmed => Final.IsCompletedSuccessfully ? confirmed : throw new InvalidOperationException();
    internal static bool Equivalent(string draft, string final) =>
        draft.Trim().TrimEnd('.', '!', '?') == final.Trim().TrimEnd('.', '!', '?');

    void Update(string? hypothesis = null, bool? pause = null, bool fromLocal = false)
    {
        lock (sync)
        {
            if (pause.HasValue) paused = pause.Value;
            if (hypothesis != null)
            {
                if (fromLocal) local = hypothesis.Trim();
                else cloud = hypothesis.Trim();
            }
            // Avoid committing an arbitrary earlier prefix on the first pause.
            // Use consensus, or a fresh cloud hypothesis after the pause.
            if (paused && cloud.Length != 0 && (Equivalent(local, cloud) ||
                hypothesis != null && !fromLocal))
                preview.TrySetResult(cloud);
        }
    }

    internal void Discard()
    {
        originalPlan = planning;
        planning = ready = null;
    }

    internal sealed class CaptureTime
    {
        internal long? End;
        internal Action<string>? Local;
        internal Action<bool>? Pause;
        internal int LocalUpdates;
    }
    readonly CaptureTime timing;
    internal void Planning() => planning ??= Stopwatch.GetTimestamp();
    internal void ActionReady(long at) => ready ??= at;
    internal object Measurement(long dispatched)
    {
        double? Offset(long? stamp) => timing.End is long end && stamp is long t
            ? Math.Round(Stopwatch.GetElapsedTime(end, t).TotalMilliseconds, 1) : null;
        return new { endOfSpeech = timing.End.HasValue, audioSentMs = Offset(AudioSent),
            discardedRequestMs = Offset(originalPlan), localUpdates = timing.LocalUpdates,
            finalMs = Offset(Recognized), requestMs = Offset(planning),
            actionReadyMs = Offset(ready), firstActionMs = Offset(dispatched),
            previewUsed = planning < Recognized, updates = revisions.Select(r => new { ms = Offset(r.stamp), r.length }) };
    }
    internal long? AudioSent { get; private set; }
    internal long? Recognized { get; private set; }

    internal SpeechTurn(string stimulus, Spending book, IWebProxy? proxy, Guid session, Guid task, CancellationToken token, string mode = "--loop")
        : this(stimulus, new Inworld(book, proxy), session, task, mode, token, new CaptureTime()) { }

    SpeechTurn(string stimulus, Inworld source, Guid session, Guid task, string mode, CancellationToken token, CaptureTime clock)
        : this(source, session, task, Capture(stimulus, mode, source, clock, token), token, true, clock, stimulus) { }

    internal SpeechTurn(ITranscriber source, Guid session, Guid task,
        IAsyncEnumerable<byte[]> pcm, CancellationToken token, bool handshake = false, CaptureTime? clock = null, string stimulus = "")
    {
        timing = clock ?? new();
        Final = Listen();
        async Task Listen()
        {
            // Load the synthesizer before opening the billed socket. The first
            // empty block is a local readiness signal, never sent to Inworld.
            await using var blocks = pcm.GetAsyncEnumerator(token);
            if (handshake && (!await blocks.MoveNextAsync() || blocks.Current.Length != 0))
                throw new InvalidDataException("missing microphone handshake");
            int samples = 0, peak = 0, clipped = 0, updates = 0;
            double power = 0;
            async IAsyncEnumerable<byte[]> TimedPcm()
            {
                while (await blocks.MoveNextAsync())
                {
                    byte[] pcm = blocks.Current;
                    if (pcm.Length == 0 && timing.End.HasValue) break;
                    for (int i = 0; i < pcm.Length; i += 2)
                    {
                        int v = BitConverter.ToInt16(pcm, i);
                        peak = Math.Max(peak, Math.Abs(v));
                        if (Math.Abs(v) >= 32766) clipped++;
                        power += v * v;
                        samples++;
                    }
                    yield return pcm;
                }
                AudioSent = Stopwatch.GetTimestamp();
            }

            timing.Pause = pause => Update(pause: pause);
            timing.Local = text =>
            {
                timing.LocalUpdates++;
                Update(text, fromLocal: true);
            };
            string final = await source.Recognize(session, task, TimedPcm(), token, text =>
            {
                updates++;
                revisions.Add((Stopwatch.GetTimestamp(), text.Length));
                Update(text);
            });
            Recognized = Stopwatch.GetTimestamp();
            confirmed = final.Trim();
            Console.WriteLine(JsonSerializer.Serialize(new { samples, peak, clipped, updates,
                rms = Math.Round(Math.Sqrt(power / Math.Max(1, samples))),
                words = Regex.Matches(final, @"[\p{L}\p{N}]+").Count,
                transcript = stimulus.Length == 0 ? null : Diagnose(stimulus, final) }));
            if (confirmed.Length == 0) throw new InvalidDataException("empty transcript");
        }
    }

    // Keep diagnostic output confined to the known test phrase and close
    // spelling variants. Do not retain free speech, numbers or extra words.
    internal static string Diagnose(string expected, string actual)
    {
        static string[] Words(string s) => Regex.Matches(s.ToLowerInvariant(), @"[\p{L}\p{N}]+")
            .Select(m => m.Value).ToArray();
        var reference = Words(expected);
        var words = Words(actual);
        if (!words.Any()) return "(empty)";
        if (words.Intersect(reference).Count() < Math.Min(2, reference.Length)) return "(unrelated)";
        return string.Join(" ", words.Select(w => reference.Contains(w) ||
            Regex.IsMatch(w, "^[а-яё]{3,18}$") && reference.Any(r => r.Length >= 4 &&
                Math.Abs(w.Length - r.Length) <= 2 && r.StartsWith(w[..3], StringComparison.Ordinal)) ? w : "*"));
    }

    internal async Task<string> Ready(CancellationToken token)
    {
        await Task.WhenAny(preview.Task, Final).WaitAsync(token);
        if (!Final.IsCompleted) return await preview.Task;
        await Final;
        return confirmed;
    }

    // Replay the very same microphone samples at both gains. No input is
    // dispatched, and the temporary audio is cleared after the comparison.
    internal static async Task CompareLevels(string phrase, Spending book, IWebProxy? proxy,
        Guid session, Guid task, CancellationToken token)
    {
        var client = new Inworld(book, proxy);
        using var buffer = new MemoryStream(480000);
        try
        {
            await foreach (var chunk in Capture(phrase, "--levels", client, new CaptureTime(), token))
                buffer.Write(chunk);
            int peak = 0;
            byte[] data = buffer.GetBuffer();
            for (int i = 0; i < buffer.Length; i += 2)
                peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(data, i)));
            if (peak < 100) throw new InvalidDataException("microphone was silent");
            async IAsyncEnumerable<byte[]> Play(double gain)
            {
                for (int i = 0; i < buffer.Length; i += 3200)
                {
                    int length = (int)Math.Min(3200, buffer.Length - i);
                    var block = new byte[length];
                    try
                    {
                        for (int j = 0; j < length; j += 2)
                            BitConverter.TryWriteBytes(block.AsSpan(j), (short)Math.Round(BitConverter.ToInt16(data, i + j) * gain));
                        await Task.Delay(TimeSpan.FromMilliseconds(length / 32d), token);
                        yield return block;
                    }
                    finally { Array.Clear(block); }
                }
            }

            foreach (double gain in new[] { 1d, Math.Min(4, 28000d / peak) })
            {
                Console.WriteLine($"gain={gain:F2}");
                var turn = new SpeechTurn(client, session, task, Play(gain), token, stimulus: phrase);
                await turn.Final;
                if (book.Read(Period.Task, session, task).Held > 0) throw new InvalidDataException("unresolved speech charge");
            }
        }
        finally { Array.Clear(buffer.GetBuffer()); }
    }

    static async IAsyncEnumerable<byte[]> Capture(string phrase, string mode, Inworld stt, CaptureTime clock,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
    {
        string python = Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON") ?? throw new InvalidOperationException("Run Dev.ps1");
        bool human = mode is "--human" or "--human-local";
        using var source = Process.Start(new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true,
            ArgumentList = { "-B", human ? "tests/Aeris.ModelLab/live_voice.py" : "tests/Aeris.ModelLab/voice.py", phrase, "--stream", mode }
        })!;
        try
        {
            byte[] signal = new byte[1];
            await source.StandardOutput.BaseStream.ReadExactlyAsync(signal, token);
            if (signal[0] != 'R') throw new InvalidDataException("invalid microphone handshake");
            var pipe = source.StandardOutput.BaseStream;
            async Task<long> Timestamp()
            {
                var bytes = new byte[8];
                await pipe.ReadExactlyAsync(bytes, token);
                return (long)(BitConverter.ToInt64(bytes) * (decimal)Stopwatch.Frequency / 1_000_000_000);
            }
            if (human)
            {
                var diff = Stopwatch.GetElapsedTime(await Timestamp()).TotalMilliseconds;
                if (diff is < -5 or > 1000) throw new InvalidDataException("capture clock mismatch");
                stt.Prepare();
                Console.WriteLine("microphone ready");
            }
            else yield return [];
            signal[0] = (byte)'G';
            await source.StandardInput.BaseStream.WriteAsync(signal, token);
            await source.StandardInput.BaseStream.FlushAsync(token);
            int total = 0;
            if (human)
            {
                var size = new byte[4];
                while (true)
                {
                    await pipe.ReadExactlyAsync(size, token);
                    int length = BitConverter.ToInt32(size);
                    if (length == 0)
                    {
                        clock.End = await Timestamp();
                        if (total < 8000 || clock.End > Stopwatch.GetTimestamp())
                            throw new InvalidDataException("invalid voice timestamp");
                        // Allow closeStream immediately, before disposing the capture process.
                        yield return [];
                        yield break;
                    }
                    if (length is -65536 or -65537 && total > 0)
                    {
                        clock.Pause?.Invoke(length == -65536);
                        continue;
                    }
                    if (length is < 0 and >= -4096 && total > 0 && mode == "--human-local")
                    {
                        byte[] hypothesis = new byte[-length];
                        await pipe.ReadExactlyAsync(hypothesis, token);
                        clock.Local?.Invoke(System.Text.Encoding.UTF8.GetString(hypothesis));
                        Array.Clear(hypothesis);
                        continue;
                    }
                    if (length < 0 || length > 16384 || length % 2 != 0 || total + length > 480000)
                        throw new InvalidDataException("invalid audio block");
                    byte[] pcm = new byte[length];
                    try
                    {
                        await pipe.ReadExactlyAsync(pcm, token);
                        if (total == 0) yield return [];
                        total += length;
                        yield return pcm;
                    }
                    finally { Array.Clear(pcm); }
                }
            }
            while (true)
            {
                byte[] part = new byte[3200];
                int n = await source.StandardOutput.BaseStream.ReadAtLeastAsync(part, part.Length, false, token);
                if (n == 0) break;
                if ((total += n) > 480000 || n % 2 != 0) throw new InvalidDataException("microphone length");
                byte[] chunk = n == part.Length ? part : part[..n];
                try { yield return chunk; }
                finally { Array.Clear(chunk); Array.Clear(part); }
            }
            await source.WaitForExitAsync(token);
            if (source.ExitCode != 0 || total < 8000) throw new InvalidOperationException("microphone unavailable");
        }
        finally
        {
            stt.Reset();
            if (!source.HasExited) source.Kill(entireProcessTree: true);
        }
    }
}
