using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Speech;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Paid, opt-in. Never called by the regular Windows suite.
    sealed class TimedPlanner(ProviderConnection connection) : IModelClient
    {
        internal int Calls;
        public async Task<Reply> AskAsync(Query query, CancellationToken token)
        {
            Assert(query.Profile == OpenRouter.Qwen4 && Interlocked.Increment(ref Calls) <= 12, "model or request count");
            var timer = Stopwatch.StartNew();
            Reply reply;
            try { reply = await connection.AskAsync(query, token); }
            catch (System.Net.Http.HttpRequestException ex)
            {
                Console.WriteLine($"Qwen4 HTTP {(int?)ex.StatusCode} in {timer.ElapsedMilliseconds} ms");
                throw;
            }
            Console.WriteLine($"Qwen4 {timer.ElapsedMilliseconds} ms, image={query.Image?.Length ?? 0}");
            var plan = Plan.Parse(reply.Text, query.ResponseSchema != null);
            Console.WriteLine(plan == null ? "Invalid plan" : "Plan " + string.Join(", ", plan.Steps.Select(s => s.Action)));
            return reply;
        }
    }

    static async Task OpenRouterPc(string source, string target)
    {
        bool physical = source == "microphone", transcript = source == "transcript";
        Assert(Credentials.Installed(Model.Custom, OpenRouter.Qwen4), "missing OpenRouter key");
        var root = Directory.CreateDirectory(Path.Combine(Output, "openrouter")).FullName;
        var file = new OptionsFile(root);
        file.Save(new Options
        {
            Cloud = new(true, new PlannerRef(Model.Custom, "Qwen4"))
            {
                Profiles = new() { ["Qwen4"] = OpenRouter.Qwen4 }, Inworld = !transcript
            },
            Limits = new(Session: .06m, Day: .45m)
        });
        bool paint = target is "paint" or "paint-square";
        string[] phrases = target switch
        {
            "paint" => ["Покажи, где здесь ластик.", "Выбери инструмент карандаш."],
            "paint-square" => ["Нарисуй жёлтый квадрат."],
            "calculator" => ["Открой калькулятор и нажми семь."],
            "browser" => ["Покажи, где здесь расписание.", "Нажми на ссылку расписание."],
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        };
        var calculator = target == "calculator" ? await CalculatorTrial.Prepare() : null;
        int pid = -1;
        host = new Desktop(file, () => { }, id => id == pid || calculator?.Allowed(id) == true, devices: !transcript,
            speech: physical || transcript ? null : callback => new SpeechHost(callback, Path.GetFullPath("tests/speech/dialogue.py")));
        var proxy = new OptionsFile(OptionsFile.Home).Load().Cloud.NetworkProxy();
        using var provider = new ProviderConnection(host.Book, proxy);
        var planner = new TimedPlanner(provider);
        host.SimulatedProvider = planner;
        host.TestTranscriber = new Inworld(host.Book, proxy);
        calculator?.RestrictLaunch(host);
        host.Start();
        using var device = physical ? await SpeakerTest(phrases) : null;
        using var cable = physical || transcript ? null : await Dictation.Enroll("eugene");
        using var app = calculator == null ? await FreshWindow(root, paint) : null;
        var window = app?.MainWindowHandle ?? 0;
        pid = app?.Id ?? -1;
        bool Owned() => app != null && !app.HasExited && Native.Pid(window) == pid;
        var steps = new List<string>();
        long end = 0;
        SpeechEvent? result = null;
        host.Trace += step =>
        {
            steps.Add(step);
            if (end > 0) Console.WriteLine($"+{Environment.TickCount64 - end} ms {step}");
        };
        host.VoiceEvent += e =>
        {
            if (e.Event is "speaking" or "gap" or "noise" or "endpoint")
                Console.WriteLine($"Mic {e.Event} {Math.Max(0, e.Through - e.Start)} ms");
            if (e.Final)
            {
                bool enrolled = Speakers.Identify(host.Voices.Available, e.Embedding ?? [], false) != null;
                Console.WriteLine($"ASR {e.Source ?? "local"} +{Environment.TickCount64 - end} ms, voice match {enrolled}");
            }
            if (e.Event == "endpoint") end = e.Through;
            if (e.Final || e.Event is "noise" or "error") result = e;
        };
        try
        {
            if (Owned() && !Native.SetForegroundWindow(window) && Native.GetForegroundWindow() != window)
                await Task.Run(() => Accessible.RequestFocus(window, Owned));
            if (Owned() && Native.GetForegroundWindow() != window)
            {
                Native.SetWindowPos(window, -1, 0, 0, 0, 0, 3);
                try
                {
                    await Task.Delay(300);
                    Native.GetWindowRect(window, out var r);
                    var p = paint ? new Pixel((r.Left + r.Right) / 2, r.Top + 18) : new Pixel(r.Left + 42, r.Top + 210);
                    var previous = Native.Cursor();
                    if (Owned() && Input.Free() && Native.TopAt(p) == window && SetCursorPos(p.X, p.Y))
                    {
                        try
                        {
                            if (Native.TopAt(Native.Cursor()) == window && Owned())
                                SendInput(2, [new Key { Mouse = 2 }, new Key { Mouse = 4 }], System.Runtime.InteropServices.Marshal.SizeOf<Key>());
                        }
                        finally { SetCursorPos(previous.X, previous.Y); }
                    }
                }
                finally { if (Owned()) Native.SetWindowPos(window, -2, 0, 0, 0, 0, 3); }
            }
            if (calculator == null) await Until(() => Owned() && Native.GetForegroundWindow() == window, "own foreground");
            host.Open();
            host.Panel.Hide();
            await Task.Delay(900);
            if (calculator == null) Assert(Owned() && Native.GetForegroundWindow() == window, "own window");
            var canvas = target == "paint-square" ? await SquareTrial.Blank(window) : null;
            bool passed = true;
            for (int i = 0; i < phrases.Length; i++)
            {
                if (calculator == null) Assert(Owned() && Native.GetForegroundWindow() == window, "wrong window");
                int before = planner.Calls;
                end = 0;
                result = null;
                steps.Clear();
                if (transcript)
                {
                    end = Environment.TickCount64;
                    host.Submit(phrases[i]);
                }
                else if (device != null)
                {
                    var playback = Stopwatch.StartNew();
                    await PlaySample(device, i);
                    Console.WriteLine($"Playback {playback.ElapsedMilliseconds} ms");
                    await Until(() => result != null, "microphone endpoint", 8000);
                }
                else await cable!.Say(phrases[i], pace: true);
                passed &= transcript || result?.Source == "inworld";
                if (result?.Text != null)
                {
                    var expected = Commands.Normalize(phrases[i]).Split(' ');
                    var actual = Commands.Normalize(result.Text).Split(' ');
                    Console.WriteLine($"Exact words {actual.SequenceEqual(expected)}, matched {expected.Intersect(actual).Count()}/{expected.Length}");
                }
                await Until(() => host.Pending != null || !host.Control.Running || steps.Contains("offline"), "task", 90000);
                Assert(!steps.Contains("offline"), "planner unavailable, no automatic paid retries");
                Console.WriteLine($"Task {i + 1}, {planner.Calls - before} model calls");
                Assert(planner.Calls > before && host.Pending == null, "no plan or unexpected approval");
                Assert(steps.Contains("begin") && !steps.Contains("consent"), "no accepted task or unexpected approval");
                var totals = await host.StatementAsync(Period.Task);
                foreach (var item in totals.Items)
                    Console.WriteLine($"{item.Label} calls={item.Calls} estimate_USD={item.Estimated:0.#########} held_USD={item.Held:0.#########}");
                Assert(totals.Items.Any(item => item.Label == Inworld.Label) == !transcript &&
                    totals.Items.Any(item => item.Label == OpenRouter.Qwen4.Label), "incomplete task costs");
                if (canvas != null || calculator != null)
                {
                    if (canvas != null)
                    {
                        Assert(steps.Contains("dispatch"), "no input in Paint");
                        await canvas.Check();
                    }
                    else await calculator!.Check(steps);
                    Assert(steps.Contains("task-verified"), "agent did not verify the task");
                }
                else if (i == 0)
                {
                    Assert(!steps.Contains("dispatch"), "unexpected action");
                    passed &= steps.Contains("marker") && host.LastMessage?.Contains(paint ? "Ластик" : "Расписание") == true;
                }
                else
                {
                    Assert(steps.Count(s => s == "dispatch") == 1, "single action");
                    passed &= steps.Contains("task-verified");
                    if (paint)
                    {
                        var appWindow = host.Workspace.Identify(window)!;
                        var state = await Task.Run(() => Inspection.Read(appWindow, host.Screen, default));
                        Assert(state.Elements.Any(f => f.Label == "Карандаш" && f.Checked == true), "pencil not selected");
                    }
                    else await Until(() => Native.Title(window).StartsWith("Schedule 1"), "confirmed click");
                }
            }
            Assert(passed, "missing point or Inworld final");
            Console.WriteLine($"PASS {target} · {source}");
        }
        finally
        {
            Console.WriteLine(Desktop.Total(await host.StatementAsync(Period.Session)));
            host.Command(LocalCommand.End);
            // Leave the new document and the result display available for inspection.
            if (Owned() && target != "paint-square") PostMessageW(window, 0x10, 0, 0);
        }
    }

    static async Task<Process> FreshWindow(string root, bool paint)
    {
        Process app;
        if (paint)
        {
            var existing = Process.GetProcessesByName("mspaint").Select(p => p.Id).ToHashSet();
            bool Fresh(Process p) => !existing.Contains(p.Id) && p.MainWindowHandle != 0;
            using var launch = Process.Start(new ProcessStartInfo("mspaint.exe") { UseShellExecute = true });
            await Until(() => Process.GetProcessesByName("mspaint").Any(Fresh), "Paint", 15000);
            app = Process.GetProcessesByName("mspaint").Single(Fresh);
            await Task.Delay(1000);
            Assert(app.MainWindowTitle.StartsWith("Без имени - ") || app.MainWindowTitle.StartsWith("Безымянный") || app.MainWindowTitle.StartsWith("Untitled"),
                "Paint must show a blank document");
        }
        else
        {
            string page = Path.Combine(root, "schedule.html");
            File.WriteAllText(page, """
                <!doctype html><meta charset="utf-8"><title>Schedule 0</title>
                <style>body{padding:80px}a{display:block;font:28px Arial;padding:24px}</style>
                <script>let n = 0; function select(){document.title = 'Schedule ' + (++n);
                  document.body.innerHTML = '<h1>Расписание открыто</h1><p>Понедельник, 9 часов</p>';return false}</script>
                <a href="https://example.invalid/help">Справка</a><a href="https://example.invalid/time" onclick="return select()">Расписание</a>
                <a href="https://example.invalid/layout">Схема зала</a>
                """);
            var chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Google", "Chrome", "Application", "chrome.exe");
            var info = new ProcessStartInfo(chrome) { UseShellExecute = false };
            foreach (string arg in new[] { "--user-data-dir=" + Path.Combine(root, Guid.NewGuid().ToString("N")),
                "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--disable-sync",
                "--disable-extensions", "--window-size=980,850", "--new-window", new Uri(page).AbsoluteUri })
                info.ArgumentList.Add(arg);
            app = Process.Start(info)!;
            await Until(() => { app.Refresh(); return app.MainWindowTitle.StartsWith("Schedule 0"); }, "Chrome", 15000);
        }
        return app;
    }

    static async Task PlaySample(Process source, int index)
    {
        await source.StandardInput.WriteLineAsync(index.ToString());
        await source.StandardInput.FlushAsync();
        Assert(await source.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)) == "ok", "playback");
    }

    static Process Silero(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("AERIS_SPEECH_PYTHON")!)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-B", "-u", Path.GetFullPath("tests/speech/source.py") }.Concat(args))
            info.ArgumentList.Add(arg);
        return Process.Start(info)!;
    }

    // Only the synthetic reference is cached. Keep it separate from both the
    // owner's voices and the isolated app's microphone and spending records.
    static async Task<Voice> TestVoice()
    {
        const string name = "Silero Eugene v5.6";
        var cache = new Profiles(Path.Combine(Output, "silero-eugene-v1"));
        cache.Load();
        Assert(cache.Unreadable == 0, "test profile unreadable");
        if (cache.Available.Count == 0)
        {
            using var generator = Silero("--eugene-profile");
            var data = await generator.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
            await generator.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert(generator.ExitCode == 0 && data != null, "Silero profile generation");
            var vectors = System.Text.Json.JsonSerializer.Deserialize<float[][]>(data!)!;
            cache.Save(name, vectors);
            cache.Load();
            Console.WriteLine("Saved synthetic reference without playback");
        }
        else Console.WriteLine("Reused synthetic reference");
        var voice = cache.Available.Values.Single();
        Assert(voice.Name == name && voice.Examples == null, "unexpected test profile");
        return voice;
    }

    static async Task<Process> SpeakerTest(string[] phrases)
    {
        var voice = await TestVoice();
        var source = Silero(phrases);
        bool ready = false;
        void Record(SpeechEvent e) => ready |= e.Event == "listening";
        host.VoiceEvent += Record;
        try
        {
            Assert(await source.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) == "ready", "source");
            var voices = (Dictionary<Guid, Voice>)host.Voices.Available;
            Assert(voices.Count == 0, "unexpected enrolled speaker in test workspace");
            voices.Add(Guid.NewGuid(), voice);
            host.Listen();
            await Until(() => ready, "decoder", 60000);
            return source;
        }
        catch { source.StandardInput.Close(); source.Dispose(); throw; }
        finally { host.VoiceEvent -= Record; }
    }

    static async Task MicrophoneOnly()
    {
        var file = new OptionsFile(Directory.CreateDirectory(Path.Combine(Output, "mic-check")).FullName);
        file.Save(new Options { Cloud = new(false) });
        host = new Desktop(file, () => { }, _ => false, devices: true);
        host.Start();
        const string phrase = "Покажи, где здесь расписание.";
        using var source = await SpeakerTest([phrase]);
        SpeechEvent? final = null;
        host.VoiceEvent += e => { if (e.Final) final = e; };
        await Task.Delay(750);
        await PlaySample(source, 0);
        await Until(() => final != null, "microphone endpoint", 10000);
        var match = Speakers.Identify(host.Voices.Available, final!.Embedding ?? [], false);
        bool exact = Commands.Normalize(final.Text ?? "") == Commands.Normalize(phrase);
        Console.WriteLine($"Microphone: voice match {match != null}, exact words {exact}");
        Assert(match != null && exact, "microphone voice or words");
    }
}
