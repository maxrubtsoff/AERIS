using System.Diagnostics;
using System.Text;
using Aeris.Cloud;
using Aeris.Speech;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Devices(OptionsFile path)
    {
        host.Dispose();
        host = new Desktop(path, () => throw new Exception("unexpected close"), pid => pid == fixture.Id);
        host.Start();
        await FocusFixture();
        List<SpeechEvent> responses = [];
        host.VoiceEvent += e =>
        {
            responses.Add(e);
            Console.WriteLine($"Speech event {e.Event} {e.Source} {e.Kind} {e.Device}");
        };
        var python = Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON")!;
        var info = new ProcessStartInfo(python)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add("-u");
        info.ArgumentList.Add(Path.GetFullPath("tests/speech/source.py"));
        using var source = Process.Start(info)!;
        async Task Say(int n)
        {
            await source.StandardInput.WriteLineAsync(n.ToString());
            await source.StandardInput.FlushAsync();
            Assert(await source.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(9)) == "ok", "audio source");
        }
        try
        {
            Assert(await source.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(80)) == "ready", "speech fixture initialization");
            List<float[]> samples = [];
            foreach (int i in new[] { 0, 1, 2, 5, 4 })
            {
                responses.Clear();
                host.Speech.Enroll(i.ToString(), false, samples.Count >= 3);
                await Until(() => responses.Any(r => r.Event is "listening" or "error"), "enrollment start", 30000);
                Assert(!responses.Any(r => r.Event == "error"), "device start failed");
                await Task.Delay(550);
                await Say(i);
                await Until(() => responses.Any(r => r.Event is "sample" or "error"), "enrollment end", 6000);
                Assert(responses.Count(r => r.Event == "sample") == 1, $"no sample for {i}");
                var sample = responses.Single(r => r.Event == "sample");
                Assert(sample.Audio == null, "unexpected PCM");
                samples.Add(sample.Embedding!);
            }
            // Never persist even a synthetic microphone-derived test vector.
            var voices = (Dictionary<Guid, Voice>)host.Voices.Available;
            voices.Add(Guid.NewGuid(), new Voice("Synthetic", Speakers.Profile(samples.Take(3)), null, samples[3], samples[4]));
            responses.Clear();
            host.Listen();
            await Until(() => responses.Any(r => r.Event is "listening" or "error"), "recognizer", 65000);
            Assert(responses.Any(e => e.Event == "listening"), "no microphone");
            await Task.Delay(480);
            responses.Clear();
            await Say(11);
            await Until(() => responses.Any(e => e.Final), "unregistered speech");
            Assert(!host.Active && Last.StartsWith("0 5 "), "unregistered speaker executed something");
            Console.WriteLine($"foreign score {Speakers.Cosine(voices.First().Value.Center, responses.Last(e => e.Final).Embedding!):F3}");
            responses.Clear();
            Assert(!responses.Any(e => e.Event == "speaking"), "unexpected voice output");
            await FocusFixture();
            responses.Clear();
            Console.WriteLine("voice action");
            var t = Stopwatch.StartNew();
            await Say(3);
            var end = t.ElapsedMilliseconds;
            await Until(() => responses.Any(e => e.Final), "recognized command");
            var final = responses.Last(e => e.Final);
            Console.WriteLine($"score {Speakers.Cosine(voices.First().Value.Center, final.Embedding!):F3} match {Commands.Normalize(final.Text!) == "аэрис включи фильтр"} after playback {t.ElapsedMilliseconds - end} ms");
            await Until(() => !host.Control.Running, "voice action complete");
            bool applied = host.Active && Last == "1 1 Маяк";
            if (applied) Console.WriteLine($"voice proof after playback {t.ElapsedMilliseconds - end} ms");
            else
            {
                // Log comparisons with the known source, never microphone text.
                string recognized = Commands.Normalize(final.Text ?? "");
                Console.WriteLine($"voice action missed, active={host.Active}, name={Commands.Addressed(host.Options.Name, recognized, out _)}, " +
                    $"verb={recognized.Contains("включи")}, object={recognized.Contains("фильтр")}, review={host.Pending != null}");
                Assert(Last.StartsWith("0 5 "), "unverified change");
                if (!host.Active) host.Activate();
            }
            await StopDuringDecision(Say, responses, samples[3], applied);
            responses.Clear();
            await Say(4);
            await Until(() => responses.Any(e => e.Final), "end recognition");
            var bye = responses.Last(e => e.Final);
            Console.WriteLine($"end similarity {Speakers.Cosine(samples[4], bye.Embedding!):F3}");
            Console.WriteLine($"end score {Speakers.Cosine(voices.First().Value.Center, bye.Embedding!):F3} match {Commands.Normalize(bye.Text!) == "отбой"}");
            Assert(!host.Active && !host.Observer.Running, "voice end");
            Assert(applied, "initial voice action failed");
            Console.WriteLine("PHYSICAL VOICE PASS");
        }
        finally
        {
            host.Speech.Command("off");
            await source.StandardInput.WriteLineAsync("exit");
            source.StandardInput.Close();
            if (!source.WaitForExit(3000)) source.Kill();
        }
    }

    // The test provider deliberately completes after cancellation. No request
    // leaves this process, and the fixture is the only permitted target.
    static async Task StopDuringDecision(Func<int, Task> say, List<SpeechEvent> responses, float[] sample, bool applied)
    {
        int calls = 0, offset = JournalLines().Length;
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SimulatedProvider = new MeteredClient(host.Book, (_, _) =>
        {
            Interlocked.Increment(ref calls);
            return pending.Task;
        });
        host.SimulatedOnline = () => true;
        var timer = Stopwatch.StartNew();
        double released = 0, recognized = 0;
        bool early = false;
        void Heard(SpeechEvent e)
        {
            if (recognized == 0 && e.Event == "utterance" && Commands.Normalize(e.Text ?? "") == "стоп")
            {
                recognized = timer.Elapsed.TotalMilliseconds;
                early = !e.Final && e.Kind == "interrupt";
            }
        }
        void Released()
        {
            if (!host.Control.Running && released == 0) released = timer.Elapsed.TotalMilliseconds;
        }

        try
        {
            host.Submit("Измени отбор тестовой таблицы на долги");
            await Until(() => Volatile.Read(ref calls) == 1, "pending simulated request");
            Assert(host.Control.Running && host.Icon.Current == Pose.Work, "no pending work to stop");
            host.VoiceEvent += Heard;
            host.Control.Release += Released;
            responses.Clear();
            await say(5);
            double playback = timer.Elapsed.TotalMilliseconds;
            await Until(() => responses.Any(e => e.Final), "stop recognition");
            var stop = responses.Last(e => e.Final);
            Assert(host.Active && !host.Control.Running && host.LastMessage!.StartsWith("Остановлено") &&
                recognized > 0 && released >= recognized, "voice did not stop pending provider");
            Console.WriteLine($"stop similarity {Speakers.Cosine(sample, stop.Embedding!):F3} match {Commands.Normalize(stop.Text!) == "стоп"}");
            Console.WriteLine($"cancel after playback {released - playback:F2} ms, after recognition {released - recognized:F2} ms, early={early}");
            pending.SetResult(SingleControl(applied ? "off" : "on", "Фильтр", ""));
            await Task.Delay(480);
            Assert(!host.Control.Running && host.Pending == null && calls == 1 &&
                JournalLines().Length == offset, "late input after physical stop");
            Console.WriteLine("Late decision after physical stop PASS");
        }
        finally
        {
            host.VoiceEvent -= Heard;
            host.Control.Release -= Released;
            pending.TrySetCanceled();
            host.SimulatedProvider = null;
            host.SimulatedOnline = null;
        }
    }
}
