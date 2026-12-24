using System.Windows;
using System.Windows.Controls;
using Aeris.UI;
using Aeris.Windows;
using Aeris.Cloud;
using Aeris.Speech;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Use real speech engines through the product pipes. Only the two WASAPI endpoints are replaced.
    static async Task Dialogue(OptionsFile path)
    {
        host.Dispose();
        host = new Desktop(path, () => throw new Exception("unexpected close"), pid => pid == fixture.Id,
            speech: receive => new SpeechHost(receive, Path.GetFullPath("tests/speech/dialogue.py")));
        host.Start();
        await FocusFixture();
        List<SpeechEvent> stream = [];
        host.VoiceEvent += e => stream.Add(e);
        int mark = 0;
        async Task<SpeechEvent> Wait(string kind, int ms = 15000)
        {
            bool Match(SpeechEvent e) => e.Event == kind || e.Event == "error" ||
                kind == "final" && (e.Final || e.Event == "noise");
            await Until(() => stream.Skip(mark).Any(Match), "speech " + kind + " " + host.LastMessage, ms);
            var result = stream.Skip(mark).First(Match);
            Assert(result.Event != "error", $"speech process {result.Source} {result.Kind}");
            return result;
        }

        void Advance(string? text = null, string voice = "aidar", int blocks = 0, double echo = .045)
        {
            mark = stream.Count;
            host.Speech.Post(new { op = "advance", text, voice, blocks, echo });
        }

        async Task<SpeechEvent> Status()
        {
            mark = stream.Count;
            host.Speech.Command("snapshot");
            return await Wait("snapshot");
        }

        async Task FirstVoice(string voice, int count)
        {
            host.Open();
            await Until(() => host.Panel.FirstVoice.IsVisible, "first voice link");
            Render(host.Panel, "first-use");
            var wizard = host.Panel.Dispatcher.InvokeAsync(() => host.Panel.FirstVoice.RaiseEvent(new(Button.ClickEvent)));
            await Until(() => Application.Current.Windows.OfType<Enrollment>().Any(w => w.IsVisible), "voice wizard");
            var form = Application.Current.Windows.OfType<Enrollment>().Single();
            try
            {
                Assert(host.Screen.Work.Covers(form.Bounds()), "wizard outside working monitor");
                Render(form, "profile");
                form.Record.RaiseEvent(new(Button.ClickEvent));
                Assert(form.State.Text.Contains("имя") && form.Record.IsEnabled, "recorded before name");
                form.ProfileName.Text = voice;
                var phrases = Speakers.EnrollmentPhrases(host.Options.Name, host.Options.Commands, host.Options.Consent);
                for (int i = 0; i < count; i++)
                {
                    Assert(form.Phrase.Text == phrases[i] && form.Record.IsEnabled &&
                        form.Finish.IsVisible == (i >= 5), "registration index " + i);
                    mark = stream.Count;
                    form.Record.RaiseEvent(new(Button.ClickEvent));
                    var opened = await Wait("listening", 80000);
                    Assert(form.State.Text.Contains("Говорите") && !form.Record.IsEnabled, "wizard microphone");
                    Advance(phrases[i], voice);
                    await Wait("fed");
                    var sample = await Wait("sample");
                    Assert(sample.Id == opened.Id && sample.Audio == null, "wrong sample or original audio retained");
                }
                if (count == 0)
                {
                    mark = stream.Count;
                    form.Record.RaiseEvent(new(Button.ClickEvent));
                    await Wait("listening", 80000);
                    host.Command(LocalCommand.Stop);
                }
                else if (count < 5) form.Cancel.RaiseEvent(new(Button.ClickEvent));
                else if (count == 5)
                {
                    Assert(form.Finish.IsVisible && form.Finish.IsEnabled, "early finish unavailable");
                    Render(form, "profile-optional");
                    form.Finish.RaiseEvent(new(Button.ClickEvent));
                }
                await wizard.Task.WaitAsync(TimeSpan.FromSeconds(4));
                if (count < 5)
                {
                    host.Voices.Load();
                    Assert(host.Panel.FirstVoice.IsVisible && host.Voices.Available.Count == 0 &&
                        (count == 0 || stream.Last(e => e.Event == "sample").Embedding!.All(x => x == 0)),
                        "partial profile retained");
                    Console.WriteLine("Cancelled enrollment PASS: no profile, sample cleared");
                    return;
                }
                var ready = await Wait("listening", 65000);
                Assert(ready.Device is "cpu" or "cuda" && !host.Panel.FirstVoice.IsVisible &&
                    host.LastMessage!.Contains("Голос добавлен"), "did not enter listening mode");
                host.Voices.Load();
                var saved = host.Voices.Available.Values.Single();
                Assert(saved.Name == voice && saved.Examples == null && saved.Center.Any(x => x != 0) &&
                    saved.Stop != null && saved.End != null && (count == 5
                        ? saved.Controls == null && saved.Confirmation == null
                        : saved.Controls?.Count == 3 && saved.Confirmation != null), "wizard profile roundtrip");
                Console.WriteLine($"Enrolled {voice} on {ready.Device}, WPF first use PASS: {count} samples, reload, no audio");
            }
            finally
            {
                if (form.IsVisible) form.Close();
            }
            host.Command(LocalCommand.End);
            await FocusFixture();
        }

        async Task Add(string voice)
        {
            List<float[]> vectors = [];
            var phrases = Speakers.EnrollmentPhrases(host.Options.Name, host.Options.Commands, host.Options.Consent);
            foreach (var phrase in phrases)
            {
                mark = stream.Count;
                host.Speech.Enroll(phrase, false, vectors.Count >= 3);
                await Wait("listening", 80000);
                Advance(phrase, voice);
                await Wait("fed");
                var sample = await Wait("sample");
                Assert(sample.Id == phrase && sample.Audio == null, "unexpected recording");
                vectors.Add(sample.Embedding!);
            }
            host.Voices.Save(voice, vectors.ToArray(), phrases: phrases);
            host.Voices.Load();
            mark = stream.Count;
            host.Listen();
            Console.WriteLine($"Enrolled {voice} on {(await Wait("listening", 65000)).Device}");
        }

        async Task<SpeechEvent> Tell(string text, string voice = "aidar", string? expected = null)
        {
            Advance(text, voice);
            var fed = await Wait("fed");
            var result = await Wait("final");
            Console.WriteLine($"Digital {voice} {text} -> {result.Text ?? result.Event}");
            Assert(Commands.Normalize(result.Text ?? "") == Commands.Normalize(expected ?? text), "phrase " + text);
            return fed;
        }

        async Task Change(VoiceSettings options, string name = "Алиса")
        {
            mark = stream.Count;
            host.Configure(host.Options with { Name = name, Voice = options });
            await Wait("listening");
            Assert(path.Load().Name == name && host.Voices.Available.Count == 2, "lost settings");
        }

        await FirstVoice("aidar", 0);
        await FirstVoice("aidar", 1);
        await FirstVoice("aidar", 5);
        host.DeleteVoice(host.Voices.Available.Keys.Single());
        await FirstVoice("aidar", 9);
        mark = stream.Count;
        host.Speech.Post(new { op = "say", text = "Недопустимый вывод" });
        Assert((await Status()).Kind == "finished" && !stream.Any(e => e.Event == "speaking"), "legacy speech output");
        await Tell("Аэрис, включи фильтр.", "kseniya");
        Assert(!host.Active && Last.StartsWith("0 5 "), "unregistered speech");
        await Tell("Аэрис, не отправляй файл.");
        Assert(host.Active && host.History.Recall("файл")?.Text.StartsWith("не отправляй") == true, "negation");
        await Tell("Отбой.");
        Assert(!host.Active, "end");
        await Tell("Аэрис.");
        Assert(host.Active && !host.Control.Running, "wake");
        await Tell("Не отправляй файл.");
        Assert(host.History.Recall("файл") != null && !host.Control.Running, "negation after pause");
        host.Command(LocalCommand.End);
        await Add("kseniya");
        // Supply real audio at wall-clock speed so a partial transcript, if available, can
        // travel through the worker before the end of the utterance.
        bool readyBeforeFinal = false;
        bool usedStream = false;
        bool finishedSpeech = false;
        var paceClock = new System.Diagnostics.Stopwatch();
        void Pacing(SpeechEvent e)
        {
            if (e.Event == "onset") paceClock.Restart();
            if (e.Event != "utterance") return;
            finishedSpeech |= e.Final;
            Console.WriteLine($"Paced {(e.Final ? "final" : "partial")} {e.Text} at {paceClock.ElapsedMilliseconds} ms");
        }
        void Seen(string name)
        {
            if (name == "read-ahead" && !finishedSpeech) readyBeforeFinal = true;
            if (name == "used-early-read") usedStream = true;
            if (name is "read-ahead" or "dispatch" or "verified")
                Console.WriteLine($"Paced {name} at {paceClock.ElapsedMilliseconds} ms");
            if (name == "dispatch") Assert(finishedSpeech, "premature click");
        }
        host.Trace += Seen;
        host.VoiceEvent += Pacing;
        mark = stream.Count;
        host.Speech.Post(new { op = "advance", text = "Аэрис, включи фильтр.", voice = "kseniya", echo = .045, pace = true });
        await Wait("fed");
        var transcript = await Wait("final");
        await Until(() => !host.Control.Running, "voice action");
        Assert(Commands.Normalize(transcript.Text ?? "") == "аэрис включи фильтр" &&
            host.Active && Last == "1 1 Маяк", "second speaker");
        Assert(!usedStream || readyBeforeFinal, "preparation arrived late");
        Console.WriteLine($"Paced read ahead {readyBeforeFinal}, used {usedStream}");
        host.Trace -= Seen;
        host.VoiceEvent -= Pacing;
        host.Command(LocalCommand.End);
        await Change(host.Options.Voice);
        Advance("Аэрис, не отправляй файл.");
        await Wait("fed");
        string old = Commands.Normalize((await Wait("final")).Text ?? "");
        Assert(!host.Active && old is "аэрис не отправляй файл" or "aeris не отправляй файл", "old name " + old);
        await Tell("Алиса, не отправляй файл.");
        Assert(host.Active && host.History.Recall("файл") != null, "custom name");
        host.Command(LocalCommand.End);
        await Tell("Алиса.");
        Assert(host.Active, "custom name alone");
        await Tell("Не отправляй файл.");
        Assert(host.History.Recall("файл") != null, "custom two turns");
        Console.WriteLine("Digital wake PASS: two voices, both names, visual replies, negation, real filter");

        await Tell("Угу.");
        await Tell("Который час?");
        Assert(host.LastMessage!.StartsWith("Сейчас ") && !stream.Any(e => e.Event == "speaking"), "silent clock");
        const string vocabulary = "Созвездие, Битрикс24, Пегас";
        Assert(host.Options.Voice.Vocabulary.Length == 0, "preloaded speech hints");
        await Change(host.Options.Voice with { Vocabulary = vocabulary }, "Аэрис");

        await Scene(0x805d, 0, "player ready");
        using (var planner = ScriptedPlanner.FromScreen(Execute("click", "Открыть отчёт", "Отчёт открыт")))
        {
            await Tell("Открой отчёт.");
            await Until(() => Last == "opened report" && !host.Control.Running, "report by speech");
            planner.Verify(1);
        }
        Assert((await Status()).Kind == "finished", "old answer survived change");
        host.Submit("Нажми Отправить файл");
        await Until(() => host.Pending != null || !host.Control.Running, "synthetic send prompt");
        Assert(host.Pending is { Risk: Risk.High }, "missing prompt");
        var review = host.Pending!.Id;
        mark = stream.Count;
        host.Speech.Post(new { op = "advance", noise = true });
        await Wait("fed");
        bool detected = stream.Skip(mark).Any(e => e.Event == "onset");
        if (detected) await Wait("final");
        Assert(host.Pending?.Id == review && Last == "opened report", "noise while pending");
        Console.WriteLine("Noise during consent, VAD " + detected + ", untouched");
        await Tell("Аэрис, разрешаю выполнить.", "baya");
        Assert(host.Pending?.Id == review && Last == "opened report", "unregistered approval");
        await Tell("Подожди.");
        Assert(host.Control.Paused, "pause");
        await Tell("Угу.");
        Assert(host.Control.Paused, "backchannel resumed an explicit pause");
        await Tell("Продолжай.");
        Assert(!host.Control.Paused && host.Pending?.Id == review, "continue");
        await Tell("Замолчи.");
        Assert(host.Control.Running && (await Status()).Kind == "finished", "silence");
        await Tell("Не объясняй, просто делай.");
        Assert(host.Control.Running && (await Status()).Kind == "finished", "work quietly");
        await Tell("Не слушай.");
        await Tell("Аэрис, включи фильтр.");
        await Tell("Открой отчёт.", "kseniya");
        Assert(host.Muted && host.Pending?.Id == review && Last == "opened report", "mute");
        await Tell("Нажми кнопку Окей в Эксель.", expected: "Нажми кнопку ОК в Excel.");
        await Tell("Аэрис, открой Битрикс двадцать четыре и один эс.", expected: "Аэрис, открой Битрикс24 и 1С.");
        await Tell("Найди проект Пегас.");
        await Tell("Открой программу Созвездие.");
        Assert(host.Muted && host.Pending?.Id == review && Last == "opened report", "vocabulary triggered an action");
        await Tell("Стоп.");
        Assert(host.Active && host.Muted && !host.Control.Running && host.Pending == null &&
            (await Status()).Kind == "finished" && Last == "opened report", "stop");
        await Tell("Слушай.");
        Assert(!host.Muted, "listen");
        int costCalls = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (_, _) =>
        {
            Interlocked.Increment(ref costCalls);
            return Task.FromResult(Answer("Локальная проверка.") with { Usage = new(1000, 100) });
        });
        host.Submit("Что такое учебный пример?");
        await Until(() => !host.Control.Running, "mock charge");
        Assert(costCalls == 1, "unexpected requests before cost inquiry");
        host.SimulatedProvider = null;
        foreach (var (question, period) in new[] { ("Сколько стоила последняя задача?", Period.Task),
            ("Сколько потратили за день?", Period.Day) })
        {
            var statement = await host.StatementAsync(period);
            await Tell(question);
            await Until(() => host.LastMessage?.Contains(Desktop.Total(statement)) == true, "display total");
            Assert(costCalls == 1 && host.LastMessage!.Contains("оценке") &&
                (period != Period.Task || statement.Estimate == .00015m && statement.Requests == 1) &&
                host.LastMessage.Contains(Desktop.Total(statement)),
                "spoken amount " + host.LastMessage);
        }
        Console.WriteLine("Digital spending PASS: last task and day, displayed from local statistics");
        await Change(host.Options.Voice with { Vocabulary = "" }, "Аэрис");
        await Scene(0x8062, 0, "text-chat 0");
        int first = JournalLines().Length;
        int Count() => JournalLines().Skip(first).Count(l => l.StartsWith("text-received "));
        host.Submit("Нажми Отправить сообщение");
        await Until(() => host.Pending != null, "approval before exclusion");
        var excluded = host.Workspace.Identify(handle)!;
        await Tell("Игнорируй это окно.");
        Assert(!host.Workspace.Visible(excluded) && host.Pending == null && !host.Control.Running &&
            Count() == 0 && (await Status()).Kind == "finished", "excluded spoken request survived");
        await Tell("Угу.");
        Assert((await Status()).Kind == "finished" && Count() == 0, "resumed excluded content");
        host.Submit("Верни это окно");
        Assert(host.Workspace.Visible(excluded), "restore excluded test chat");
        Console.WriteLine("Digital privacy PASS: pending offer and audio discarded on exclusion");
        host.Submit("Нажми Отправить сообщение");
        await Until(() => host.Pending != null || !host.Control.Running, "confirmation via short phrase");
        Assert(host.Pending is { Risk: Risk.Significant }, "no standard request");
        var offer = host.Pending!.Id;
        await Tell("Который час?");
        Assert(host.Pending?.Id == offer && host.LastMessage!.StartsWith("Сейчас") &&
            host.LastMessage.Contains("Ирина") && Count() == 0, "side answer during consent " + host.LastMessage);
        await Tell("Подтверждаю.", "baya");
        Assert(host.Pending != null && Count() == 0, "unknown voice");
        await Tell("Подтверждаю.", "kseniya");
        await Until(() => !host.Control.Running, "registered short confirmation");
        Assert(Count() == 1 && Last.Contains("Ирина"), "synthetic recipient");
        await Tell("Отбой.");
        Assert(!host.Active && !host.Observer.Running, "spoken end");
        mark = stream.Count;
        host.DeleteVoice(host.Voices.Available.Single(v => v.Value.Name == "kseniya").Key);
        await Wait("listening");
        await Tell("Аэрис, включи фильтр.", "kseniya");
        Assert(!host.Active && Count() == 1, "deleted speaker was accepted");
        foreach (var id in host.Voices.Available.Keys.ToArray()) host.Voices.Delete(id);
        host.Speech.Command("off");
        Console.WriteLine("Digital dialogue PASS: interruption, resume, question, switch, mixed language, consent, stop, deletion");
    }
}
