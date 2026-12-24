using System.Diagnostics;
using System.Net;
using Aeris.Cloud;

namespace Aeris.ModelLab;

static class Microphone
{
    internal static async Task<string> Record(string phrase, Spending book, IWebProxy? proxy,
        Guid session, Guid task, CancellationToken token)
    {
        string python = Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON") ?? throw new InvalidOperationException("Run Dev.ps1");
        using var source = Process.Start(new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            ArgumentList = { "-B", "tests/Aeris.ModelLab/voice.py", phrase }
        })!;
        using var audio = new MemoryStream();
        try
        {
            await source.StandardOutput.BaseStream.CopyToAsync(audio, token);
            await source.WaitForExitAsync(token);
            if (source.ExitCode != 0 || audio.Length is < 8000 or > 480000 || audio.Length % 2 != 0)
                throw new InvalidOperationException("microphone unavailable");
            async IAsyncEnumerable<byte[]> Chunks()
            {
                for (int i = 0; i < audio.Length; i += 3200)
                {
                    token.ThrowIfCancellationRequested();
                    yield return audio.GetBuffer().AsSpan(i, Math.Min((int)audio.Length - i, 3200)).ToArray();
                    await Task.Yield();
                }
            }
            var stt = new Inworld(book, proxy);
            var timer = Stopwatch.StartNew();
            var text = await stt.Recognize(session, task, Chunks(), token);
            Console.WriteLine($"mic_ms={audio.Length / 32} stt_ms={timer.ElapsedMilliseconds}");
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("empty transcript");
            return text;
        }
        finally
        {
            if (!source.HasExited) source.Kill();
            Array.Clear(audio.GetBuffer());
        }
    }
}
