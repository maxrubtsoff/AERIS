using System.Diagnostics;
using Aeris.Speech;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Use the ordinary product process and both directions of its IPC. The test only supplies PCM
    // through Cable. No test code constructs an utterance, transcript or speaker embedding here.
    sealed class Dictation : IDisposable
    {
        readonly List<SpeechEvent> stream = [];
        readonly string voice;
        int mark;
        Guid profile;
        SpeechTrial? trial;
        string? timings;

        internal void Measure()
        {
            timings = Path.Combine(Output, $"speech-work-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Environment.ProcessId}.jsonl");
            Console.WriteLine("Speech timings " + Path.GetFileName(timings));
        }

        internal void Retry() => trial?.Retry();

        internal Task Run(string code, Func<Task> exercise) => RunVerified(code, async () =>
        {
            await exercise();
            return true;
        });

        internal async Task RunVerified(string code, Func<Task<bool>> exercise)
        {
            if (timings == null) { await exercise(); return; }
            using var attempt = new SpeechTrial(code, voice, timings);
            trial = attempt;
            attempt.Start();
            try { attempt.Passed = await exercise(); }
            finally { trial = null; }
        }

        Dictation(string voice)
        {
            this.voice = voice;
            host.VoiceEvent += Receive;
        }

        void Receive(SpeechEvent e) => stream.Add(e);

        async Task<SpeechEvent> Expect(string what, int ms = 15000)
        {
            var page = stream.Skip(mark);
            bool Hit(SpeechEvent e) => e.Event == what || e.Event == "error" ||
                what == "final" && (e.Final || e.Event == "noise");
            await Until(() => page.Any(Hit), "dictation " + what, ms);
            var result = page.First(Hit);
            Assert(result.Event != "error", $"dictation {result.Source} {result.Kind}");
            return result;
        }

        internal static async Task<Dictation> Start(OptionsFile data, string voice = "aidar", string recognizer = "auto")
        {
            host.Dispose();
            host = new Desktop(data, () => throw new Exception("unexpected close"), pid => pid == fixture.Id,
                speech: callback => new SpeechHost(callback, Path.GetFullPath("tests/speech/dialogue.py")));
            host.Trace += name => events.Add((name, timer.Elapsed.TotalMilliseconds));
            host.Start();
            host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
                Voice = host.Options.Voice with { Recognizer = recognizer }, Cloud = new(false),
                Transfer = new(Transfer.Warn, 220, 180) });
            await FocusFixture();
            return await Enroll(voice);
        }

        internal static async Task<Dictation> Enroll(string voice)
        {
            var audio = new Dictation(voice);
            var phrases = Speakers.EnrollmentPhrases(host.Options.Name, host.Options.Commands, host.Options.Consent);
            List<float[]> examples = [];
            foreach (var phrase in phrases)
            {
                audio.mark = audio.stream.Count;
                host.Speech.Enroll(phrase, false, examples.Count >= 3);
                await audio.Expect("listening", 85000);
                host.Speech.Post(new { op = "advance", text = phrase, voice });
                await audio.Expect("fed");
                var sample = await audio.Expect("sample");
                Assert(sample.Id == phrase && sample.Audio == null, "wrong sample or original audio retained");
                examples.Add(sample.Embedding!);
            }
            audio.profile = host.Voices.Save("Учебный", examples.ToArray(), phrases: phrases);
            host.Voices.Load();
            audio.mark = audio.stream.Count;
            host.Listen();
            var ready = await audio.Expect("listening", 80000);
            Console.WriteLine($"Dictation {voice}: {ready.Device}, {ready.Kind ?? "standard"}, nine local examples");
            return audio;
        }

        internal async Task<int> Meter()
        {
            mark = stream.Count;
            host.Speech.Post(new { op = "meter" });
            return int.Parse((await Expect("meter")).Id!);
        }

        internal async Task Silent(int blocks)
        {
            mark = stream.Count;
            host.Speech.Post(new { op = "advance", pace = true, measure = true, blocks });
            await Expect("fed", blocks * 32 + 5000);
            Assert(!stream.Skip(mark).Any(e => e.Event is "utterance" or "onset"), "false detection");
        }

        internal void EnablePlanner() => host.Configure(host.Options with { Cloud = new(true) });

        internal async Task<SpeechEvent> Say(string words, bool pace = false, bool gesture = false,
            bool measure = false, bool answer = false, bool point = false)
        {
            if (trial != null) pace = measure = true;
            var watch = Stopwatch.StartNew();
            mark = stream.Count;
            host.Speech.Post(new { op = "advance", text = words, voice, pace, gesture, measure, answer, point });
            await Expect("fed");
            var e = await Expect("final");
            var score = e.Embedding?.Length == Speakers.Dimension ?
                Speakers.Cosine(host.Voices.Available[profile].Center, e.Embedding) : 0;
            Console.WriteLine($"ASR {watch.ElapsedMilliseconds} ms ({(pace ? "1x" : "accelerated")}), {score:F3} · {words} -> {e.Text ?? e.Event}");
            Assert(stream.Skip(mark).Count(x => x.Event == "onset") == 1, "unexpected turn boundary " + words);
            return e;
        }

        internal bool Paced => timings != null;

        internal async Task Correction(string text, string correction, int gap)
        {
            mark = stream.Count;
            host.Speech.Post(new { op = "advance", text, correction, gap, voice, pace = true, measure = true });
            await Expect("fed");
            var page = stream.Skip(mark);
            await Until(() => page.Count(e => e.Final) >= 2 || page.Any(e => e.Event is "noise" or "error"),
                "both parts of correction", 8000);
            var results = page.Where(e => e.Final).Select(e => e.Text).ToArray();
            Console.WriteLine($"Correction {gap} ms · {string.Join(" / ", results)}");
            Assert(page.Count(e => e.Event == "onset") == 2 && results.Length == 2 &&
                Commands.Normalize(results[0] ?? "") == Commands.Normalize(text) &&
                Commands.Normalize(results[1] ?? "") == Commands.Normalize(correction), "incorrect transcripts");
        }

        internal async Task<string> Result(string words)
        {
            await Say(words);
            await Until(() => !host.Control.Running || host.Pending != null, "outcome " + words, 12000);
            return host.LastMessage ?? "";
        }

        internal async Task End()
        {
            await Say("Отбой.");
            Assert(!host.Active && !host.Control.Running && !host.Observer.Running &&
                host.History.Count == 0 && host.Pending == null, "voice session end");
        }

        internal async Task Decline(Func<bool> unchanged)
        {
            var id = host.Pending?.Id ?? throw new InvalidOperationException("No active review");
            var refused = await Say("Отказываюсь.");
            if (Speakers.Identify(host.Voices.Available, refused.Embedding ?? [], true) != null) return;
            Assert(host.Pending is { Pending: true } review && review.Id == id && unchanged(),
                "unverified refusal triggered a change");
            Console.WriteLine("Refusal below voice threshold, repeating with wake word");
            Retry();
            await Say("Аэрис, отказываюсь.");
        }

        internal async Task Allow()
        {
            Assert(host.Pending is { Pending: true }, "no current consent: " + host.LastMessage);
            string phrase = host.Pending!.Risk == Risk.High ? "Аэрис, разрешаю выполнить." : "Подтверждаю.";
            Guid id = host.Pending.Id;
            await Say(phrase);
            await Until(() => host.Pending?.Id != id, "consent for " + phrase, 1800);
        }

        public void Dispose()
        {
            host.VoiceEvent -= Receive;
            host.Command(LocalCommand.End);
            host.DeleteVoice(profile);
            host.Speech.Command("off");
        }
    }
}
