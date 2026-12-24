using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    internal static readonly string Output = Path.GetFullPath("artifacts/night/windows");
    static readonly string Journal = Path.Combine(Output, $"invoice-{Guid.NewGuid():N}.txt");
    static Process fixture = null!;
    static Desktop host = null!;
    static nint handle;
    static int secondaryPid;
    static readonly Stopwatch timer = new();
    static readonly List<(string Event, double Ms)> events = [];
    static string[] JournalLines()
    {
        using var stream = File.Open(Journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        int last = text.LastIndexOf('\n');
        return last < 0 ? [] : text[..last].ReplaceLineEndings("\n").Split('\n');
    }

    static string Last => JournalLines().LastOrDefault() ?? "";

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--native-context"])
        {
            CheckNativeAgentPruning();
            CheckNativeContext();
            CheckNativeActions().GetAwaiter().GetResult();
            return 0;
        }
        if (args is ["--local-agent", ..])
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        }
        if (args is ["--local-work"])
        {
            LocalWork.Run();
            return 0;
        }
        if (args is ["--plan-trial"] or ["--plan-trial", "--score"] or ["--plan-trial", "--score", "--schema"])
        {
            PlanTrial.Run(args.Length >= 2, args.Length == 3);
            return 0;
        }
        Directory.CreateDirectory(Output);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.Source = new Uri("/Aeris;component/UI/Theme.xaml", UriKind.Relative);
        app.Startup += async (_, _) =>
        {
            int code = 0;
            try
            {
                if (args is ["--split", "paint" or "chrome", "probe" or "oracle" or "live"])
                {
                    await SplitTrial(args[1], args[2]);
                    return;
                }
                if (args is ["--paint-draw", var drawPrompt])
                {
                    await PaintDrawTrial(drawPrompt);
                    return;
                }
                if (args is ["--shell-live"])
                {
                    await ShellAndBrowserLive();
                    return;
                }
                if (args is ["--mega-live"])
                {
                    await MegaWorkflowLive();
                    return;
                }
                if (args is ["--stage5-live", "crosswindow" or "safety" or "transfer" or "clock"])
                {
                    await Stage5Live(args[1]);
                    return;
                }
                if (args is ["--terra-context", "fill" or "fill-small"])
                {
                    await SplitTrial("paint", "live", args[1] == "fill-small");
                    return;
                }
                if (args is ["--control-references"]) { CheckReferences(); return; }
                if (args is ["--terra-context", "fields" or "catalog" or "multi" or "chain" or "tab" or "search" or "launch" or "session" or "shell"])
                {
                    await ContextTrial(args[1]);
                    return;
                }
                if (args is ["--window-layers"]) { CheckWindowLayers(); return; }
                if (args is ["--proxy-settings"]) { CheckProxySettings(); return; }
                if (args is ["--ui-redesign"]) { await CheckUiRedesign(); return; }
                if (args is ["--microphone-check"]) { await MicrophoneOnly(); return; }
                if (args is ["--silero-profile"]) { await TestVoice(); return; }
                if (args is ["--transcription"]) { await TranscriptionChecks(); return; }
                if (args is ["--openrouter-pc", "cable" or "microphone" or "transcript", "browser" or "paint" or "paint-square" or "calculator"])
                {
                    await OpenRouterPc(args[1], args[2]);
                    return;
                }
                if (args is ["--openrouter-pc", ..]) throw new ArgumentException("Unknown OpenRouter trial");
                if (args is ["--external-page"] or ["--external-page", "aidar" or "kseniya"])
                {
                    await ExternalCaptionTest(args.ElementAtOrDefault(1));
                    return;
                }
                if (args is ["--launch-installed", var process, var name, .. var mode] && mode is [] or ["--complete"])
                {
                    await LaunchInstalled(process, name, mode.Length > 0);
                    return;
                }
                if (args is ["--check-installed", var appName, .. var phrases])
                {
                    await CheckInstalled(appName, phrases);
                    return;
                }
                if (args is ["--published", var path]) { await Task.Run(() => Published(path)); return; }
                if (args is ["--clipboard-blocks"]) { ClipboardBlocks(); return; }
                CheckWindowLayers();
                CheckProfiles();
                if (!args.Contains("--browser-only")) ArchiveTest();
                if (args.Contains("--context-bench")) ContextBenchmark();
                else if (args.Contains("--speech-failures")) await SpeechFailures();
                else if (args.Contains("--audio-taps")) await AudioTapTest();
                else if (args.Contains("--browser-only")) await BrowserTests();
                else if (args is ["--web-observe"]) await WebObservation();
                else if (args is ["--web-task"] or ["--web-task", "--from-link"]) await WebTask(args.Length == 2);
                else if (args is ["--web-layout"]) await WebLayoutTest();
                else if (args is ["--web-keys"]) await WebKeysTest();
                else if (args is ["--web-visit"]) await WebVisitTest();
                else if (!args.Contains("--profiles-only") && !args.Contains("--archive-only")) await VerifyDesktop(args);
                Console.WriteLine("PASS");
            }
            catch (Exception ex)
            {
                code = 1;
                Console.Error.WriteLine(ex);
            }
            finally
            {
                host?.Dispose();
                if (fixture != null && !fixture.HasExited)
                {
                    if (Native.Pid(handle) == fixture.Id) PostMessageW(handle, 0x10, 0, 0);
                    if (!fixture.WaitForExit(2000)) fixture.Kill();
                }
                fixture?.Dispose();
                app.Shutdown(code);
            }
        };
        return app.Run();
    }

    static void Assert(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    static async Task Until(Func<bool> ready, string condition, int ms = 5000)
    {
        long end = Environment.TickCount64 + ms;
        while (!ready())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException(condition);
            await Task.Delay(20);
        }
    }

    static Task FocusFixture() => FocusOwned(handle, fixture.Id);
    static async Task FocusOwned(nint handle, int pid)
    {
        Assert(Native.Pid(handle) == pid && (pid == fixture?.Id || pid == Environment.ProcessId &&
            (host.Browsers.Any(b => b.Handle == handle) || host.Drafts.Any(d => d.Hwnd() == handle) ||
             host.FileWindow?.Hwnd() == handle)), "wrong target");
        if (!Native.SetForegroundWindow(handle) && Native.GetForegroundWindow() != handle)
        {
            // Windows can deny the focus request if the last input belonged to another process.
            // A single click is allowed only on the blank client area of this exact fixture.
            Native.SetWindowPos(handle, -1, 0, 0, 0, 0, 3);
            await Task.Delay(130);
            Native.GetWindowRect(handle, out var r);
            var p = new Pixel(r.Left + 22, r.Top + (pid == Environment.ProcessId ? 60 : 85));
            if (Native.GetForegroundWindow() != handle && Input.Free() && Native.TopAt(p) == handle && Native.Pid(handle) == pid)
            {
                var previous = Native.Cursor();
                if (SetCursorPos(p.X, p.Y) && Native.TopAt(Native.Cursor()) == handle)
                {
                    var clicks = new[] { new Key { Mouse = 2 }, new Key { Mouse = 4 } };
                    SendInput(2, clicks, Marshal.SizeOf<Key>());
                    SetCursorPos(previous.X, previous.Y);
                }
            }
            Native.SetWindowPos(handle, -2, 0, 0, 0, 0, 3);
        }
        await Until(() => Native.GetForegroundWindow() == handle, "fixture foreground", 1800);
        await Task.Delay(95);
    }

    static void Render(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)window.ActualWidth * 2, (int)window.ActualHeight * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Output, name + ".png"));
        png.Save(file);
    }

    static async Task VerifyDesktop(string[] args)
    {
        foreach (var d in Display.All()) Console.WriteLine($"monitor {d.Bounds} scale {d.Scale}");
        var exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../Invoices", new DirectoryInfo(AppContext.BaseDirectory).Name, "Invoices.exe"));
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.ArgumentList.Add(Journal);
        fixture = Process.Start(start)!;
        await Until(() => { fixture.Refresh(); return File.Exists(Journal) && fixture.MainWindowHandle != 0; }, "fixture startup");
        handle = fixture.MainWindowHandle;
        var primary = Display.All()[0];
        Native.SetWindowPos(handle, 0, primary.Work.Center.X - 350, primary.Work.Center.Y - 200, 0, 0, 5);
        await FocusFixture();
        Native.GetWindowRect(handle, out var initialWindow);
        Console.WriteLine($"fixture {initialWindow} monitor {Display.At(initialWindow.Center).Handle}");
        Assert(Last.StartsWith("0 5 "), Last);
        var path = new OptionsFile(Path.Combine(Output, "profile-" + Desktop.ShareFolder(Guid.NewGuid())));
        var interrupted = args.Contains("--partial-input") ? new InterruptedInput() : null;
        host = new Desktop(path, () => throw new Exception("unexpected close"), pid => pid == fixture.Id ||
            pid == Volatile.Read(ref secondaryPid), devices: false, submit: interrupted == null ? null : interrupted.Send);
        if (args is ["--local-agent", "--speaker", var agentVoice, "--recognizer", var recognizer, .. var spokenTrials])
        {
            timer.Restart();
            Assert(recognizer is "auto" or "cpu", "unsupported agent recognizer");
            using var speaker = await Dictation.Start(path, agentVoice, recognizer);
            speaker.Measure();
            await LocalAgent(spokenTrials, speaker);
            return;
        }
        if (args.Contains("--devices")) { await Devices(path); return; }
        if (args.Contains("--dialogue")) { await Dialogue(path); return; }
        if (args is ["--spoken-names", var voice, .. var rest] && rest is [] or ["--installed"])
        {
            timer.Restart();
            using var speaker = await Dictation.Start(path, voice);
            speaker.Measure();
            await speaker.Run("names", () => SpokenNames(speaker, rest.Length != 0));
            return;
        }
        if (args is ["--spoken-work", .. var only]) { timer.Restart(); await SpokenWork(path, only); return; }
        if (args is ["--voice-response", var rounds, .. var mode])
        {
            Assert(mode.All(m => m is "--on-demand" or "--whisper" or "--active"), "unexpected voice timing option");
            timer.Restart();
            using var speaker = await Dictation.Start(path, recognizer: mode.Contains("--whisper") ? "cuda" : "auto");
            await VoiceResponse(speaker, int.Parse(rounds), !mode.Contains("--on-demand"), mode.Contains("--active"));
            return;
        }
        if (args is ["--spoken-input"] or ["--spoken-input", "--paced"])
        {
            timer.Restart();
            using var speaker = await Dictation.Start(path);
            if (args.Contains("--paced")) speaker.Measure();
            await speaker.Run("A3", () => SpokenGestures(speaker));
            await speaker.Run("A2", () => SpokenSearch(speaker));
            return;
        }
        if (args is ["--spoken-one-c", var training, .. var options] && options is [] or ["--paced"])
        {
            timer.Restart();
            using var speaker = await Dictation.Start(path);
            if (options.Length != 0) speaker.Measure();
            await speaker.Run("B3", () => OneCTest(training, speaker));
            return;
        }
        host.Control.Settings = new(Transfer.Warn, 260, 200);
        host.Trace += name =>
        {
            events.Add((name, timer.Elapsed.TotalMilliseconds));
            Console.WriteLine($"{name} {events[^1].Ms:F2} ms");
        };
        host.Start();
        await Task.Delay(150);
        if (args is ["--dom-plan"]) { await DomPlan(); return; }
        if (args is ["--plan-stream"]) { await PlanStream(); return; }
        if (args is ["--local-agent", .. var trials]) { timer.Restart(); await LocalAgent(trials); return; }
        if (args.Contains("--decision-speed")) { await DecisionSpeed(args.Contains("--expect-status")); return; }
        if (args.Contains("--reordered-cells")) { timer.Restart(); await ReorderedCells(); return; }
        if (args.Contains("--recovery")) { timer.Restart(); await Recovery(); return; }
        if (args.Contains("--dialogs")) { timer.Restart(); await DialogTests(); return; }
        if (args.Contains("--watch-only")) { timer.Restart(); await WatchTests(); return; }
        if (args.Contains("--long-operation")) { timer.Restart(); await LongOperations(); return; }
        if (args is ["--input-delivery"]) { await ShortInput(); await Delivery(); return; }
        if (interrupted != null) { timer.Restart(); await ShortInput(); await interrupted.Verify(); return; }
        if (args.Contains("--editing-only")) { timer.Restart(); await Editing(); return; }
        if (args.Contains("--settings-only")) { await PreferencesTest(path); return; }
        if (args.Contains("--folders")) { timer.Restart(); await FolderTests(path); return; }
        if (args.Contains("--file-tools")) { timer.Restart(); await FileToolTests(path); return; }
        if (args.Contains("--batch-only")) { timer.Restart(); await BatchTests(); return; }
        if (args.Contains("--checklist")) { await CompareRead(); return; }
        if (args.Contains("--lists-only")) { timer.Restart(); await Lists(); return; }
        if (args.Contains("--chat-only")) { timer.Restart(); await Chat(); return; }
        if (args.Contains("--learning-only")) { timer.Restart(); await Learning(); return; }
        if (args.Contains("--side-questions")) { timer.Restart(); await SideQuestions(); return; }
        if (args.Contains("--direct-only")) { timer.Restart(); await DirectCommands(); return; }
        if (args.Contains("--unseen")) { timer.Restart(); await UnseenControls(); return; }
        if (args.Contains("--mouse-only")) { timer.Restart(); await MouseTests(); return; }
        if (args.Contains("--range-only")) { timer.Restart(); await RangeTests(); return; }
        if (args.Contains("--fragments-only")) { timer.Restart(); await FragmentTests(); return; }
        if (args.Contains("--clipboard-only")) { timer.Restart(); await ClipboardTests(); return; }
        if (args.Contains("--languages-only")) { timer.Restart(); await LanguageTests(); return; }
        if (args.Contains("--widgets-only")) { timer.Restart(); await WidgetTests(); return; }
        if (args.Contains("--requested-view")) { timer.Restart(); await RequestedView(); return; }
        if (args.Contains("--reply-source")) { timer.Restart(); await ReplySource(); return; }
        if (args.Contains("--focus-activity")) { timer.Restart(); await ActivationActivity(); return; }
        if (args.Contains("--choose-window")) { timer.Restart(); await ChooseWindow(); return; }
        if (args.Contains("--clarify")) { timer.Restart(); await Clarifications(); return; }
        if (args.Contains("--windows-only")) { timer.Restart(); await ArrangeWindows(); return; }
        if (args.Contains("--sources")) { timer.Restart(); await ReadSources(); return; }
        if (args.Contains("--tabs-only")) { timer.Restart(); await TabSelection(); return; }
        if (args.Contains("--tab-boundary")) { timer.Restart(); await TabBoundary(); return; }
        if (args.Contains("--pair-speed")) { timer.Restart(); await PairSpeed(); return; }
        if (args.Contains("--status-only")) { timer.Restart(); await SystemReadings(); return; }
        if (args.Contains("--system-only"))
        {
            timer.Restart();
            await SystemDeviceTests();
            await SystemReadings();
            return;
        }
        if (args.Contains("--vision-only")) { host.Activate(); timer.Restart(); await Vision(); return; }
        if (args.Contains("--privacy-only")) { timer.Restart(); await PrivacyTest(); return; }
        if (args.Contains("--stage2-only")) { timer.Restart(); await Stage2PrivacyAndEditCheck(); return; }
        if (args.Contains("--stage4-only")) { timer.Restart(); await Stage4UniversalCapabilitiesCheck(); return; }
        if (args.Contains("--record-only")) { timer.Restart(); await RecordTest(); return; }
        if (args.Contains("--illustrations")) { timer.Restart(); await Pictures(); return; }
        if (args.Contains("--video-only")) { timer.Restart(); await VideoTest(); return; }
        if (args.Contains("--keyboard-only")) { timer.Restart(); await Keyboard(); return; }
        if (args.Contains("--scroll-areas")) { timer.Restart(); await ScrollAreas(); return; }
        if (args.Contains("--pages-only")) { timer.Restart(); await Pages(); return; }
        if (args.Contains("--page-speed")) { timer.Restart(); await PageSpeed(); return; }
        if (args.Contains("--decisions-only")) { timer.Restart(); await Decisions(); return; }
        if (args.Contains("--messages-only")) { timer.Restart(); await Messages(); return; }
        if (args.Contains("--programs-only")) { timer.Restart(); await Programs(); return; }
        if (args.Contains("--observe-only")) { timer.Restart(); await ObserveProfiles(); return; }
        if (args.Contains("--memory-only")) { timer.Restart(); await ScreenMemory(); return; }
        if (args.Contains("--gestures-only")) { timer.Restart(); await Gestures(); return; }
        if (args.Contains("--monitors-only")) { timer.Restart(); await Monitors(); return; }
        if (args.Contains("--handoff-only")) { timer.Restart(); await HandoffModes(); return; }
        if (args.Contains("--details-only")) { timer.Restart(); await Details(); return; }
        if (args.Contains("--session-index")) { timer.Restart(); await SearchTests(); return; }
        if (args.Contains("--context-only")) { timer.Restart(); await ContextTests(); return; }
        if (args.Contains("--response")) { await Response(); return; }
        if (args.Contains("--stream-response")) { await StreamResponse(); return; }
        if (args.Contains("--reports-only")) { timer.Restart(); await ReportRecovery(); return; }
        if (args.Contains("--verify-focus")) { timer.Restart(); await VerifyAfterFocus(); return; }
        if (args.Contains("--routing-only")) { timer.Restart(); await Routing(); return; }
        if (args.Contains("--spending-only")) { timer.Restart(); await SpendingChecks(); return; }
        if (args.Contains("--late-provider")) { timer.Restart(); await LateProvider(); return; }
        if (args is ["--one-c", var root]) { timer.Restart(); await OneCTest(root); return; }
        Assert(host.Icon.IsVisible && host.Icon.Current == Pose.Idle, "mascot");
        Assert(host.HotkeyReady, "hotkey unavailable");
        Assert(Native.GetForegroundWindow() == handle, "icon took focus");
        Render(host.Icon, "idle");
        host.Open();
        await Task.Delay(90);
        host.Message("Уведомление");
        Render(host.Panel, "notification");
        Render(host.Icon, "listen");
        timer.Restart();
        host.Submit("Аэрис, включи фильтр");
        await Until(() => !host.Control.Running, "switch filter", 7500);
        Console.WriteLine(host.Panel.Reply.Text);
        Assert(Last == "1 1 Маяк" && events.Any(x => x.Event == "verified"), Last);
        Render(host.Panel, "result");
        await FocusFixture();
        host.Submit("Покажи фильтр");
        await Until(() => !host.Control.Running, "point only");
        Assert(host.Marker.IsVisible && Last == "1 1 Маяк", "unexpected click");
        Assert(host.Observer.Samples > 0 && host.Observer.Memory.Bytes > 0, "capture");
        Render(host.Marker, "hint");
        await FocusFixture();
        host.Submit("Покажи как выключить фильтр");
        await Until(() => host.Marker.IsVisible, "before handoff");
        Render(host.Icon, "work");
        Keys(0x87); // F24, simulated activity in the isolated invoice window
        await Until(() => host.Control.State().State == WaitReason.Yield, "input hook", 200);
        PostMessageW(handle, 0x8051, 0, 0);
        await Until(() => !host.Control.Running, "manual finish");
        Assert(Last.StartsWith("2 5 ") && events.Count(x => x.Event == "dispatch") == 1, Last);
        await FocusFixture();
        host.Submit("Покажи как включить фильтр");
        await Until(() => host.Marker.IsVisible, "before stop");
        timer.Restart();
        host.Icon.Stop.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        await Task.Delay(1400);
        Assert(!host.Control.Running && host.Active && Last.StartsWith("2 5 "), "late input");
        await FocusFixture();
        host.Submit("Покажи как включить фильтр");
        await Until(() => host.Marker.IsVisible, "before hotkey");
        timer.Restart();
        Keys(0x11, 0x12, 0x78);
        await Until(() => !host.Control.Running, "emergency stop", 500);
        await Task.Delay(1400);
        Assert(events.Count(x => x.Event == "stop") == 2 && Last.StartsWith("2 5 "), "late input after hotkey");
        await FocusFixture();
        host.Submit("Игнорируй это окно до конца сеанса");
        host.Submit("Включи фильтр");
        await Until(() => !host.Control.Running, "excluded");
        Assert(host.LastMessage == Desktop.Excluded && Last.StartsWith("2 5 "), "exclusion");
        host.Submit("Верни это окно");
        var screens = Display.All();
        if (screens.Length > 1)
        {
            host.Submit("Перейди на второй монитор");
            await Task.Delay(250);
            Assert(screens[1].Bounds.Covers(host.Icon.Bounds()), "wrong monitor");
            Assert(path.Load().Position == host.Options.Position, "position");
            host.Submit("Включи фильтр");
            await Until(() => !host.Control.Running, "foreign screen");
            Assert(Last.StartsWith("2 5 "), "crossed display boundary");
            host.Switch(screens[0]);
        }
        await FocusFixture();
        host.Submit("Сколько потратили за день?");
        await Until(() => host.LastMessage == "Запросов не было.", "local daily cost");
        await Vision();
        host.Submit("Нажми Заменить");
        await Until(() => host.Pending != null || !host.Control.Running, "approval");
        Assert(host.Pending != null && host.Panel.Reply.Text.Contains("Альфа") &&
            host.Panel.Reply.Text.IndexOf("Альфа", StringComparison.Ordinal) < 225, host.Panel.Reply.Text);
        Render(host.Panel, "confirm");
        Guid first = host.Pending!.Id;
        Assert(!host.VoiceConsent("Аэрис, разрешаю выполнить", false, true, Environment.TickCount64), "foreign speaker");
        Assert(!host.VoiceConsent("Аэрис, разрешаю выполнить", true, true, 0), "preemptive consent");
        Assert(Last.StartsWith("2 5 "), "premature operation");
        PostMessageW(handle, 0x8052, 0, 0);
        await Task.Delay(110);
        host.Respond(first, true);
        await Until(() => host.Pending != null && host.Pending.Id != first || !host.Control.Running, "reapproval");
        Assert(Last.StartsWith("2 5 ") && host.Pending != null && host.Panel.Reply.Text.Contains("Бета"), host.Panel.Reply.Text);
        await Task.Delay(40);
        Assert(host.VoiceConsent("Аэрис, разрешаю выполнить", true, true, Environment.TickCount64), "enrolled response");
        await Until(() => !host.Control.Running, "approved action");
        Assert(Last == "replace Бета" && JournalLines().Count(s => s.StartsWith("replace")) == 1, Last + host.LastMessage);
        host.Command(LocalCommand.End);
        var frames = host.Observer.Samples;
        await Task.Delay(620);
        Assert(!host.Observer.Running && host.Observer.Memory.Bytes == 0 && host.Observer.Samples == frames, "capture after end");
        Assert(!host.Active && host.History.Count == 0 && host.Panel.Reply.Text == "" && !host.Marker.IsVisible, "end");
        host.Settings();
        await Task.Delay(150);
        var editor = host.PreferencesWindow!;
        Render(editor, "settings");
        editor.Navigate("Модели");
        await Task.Delay(80);
        Render(editor, "models");
        editor.Navigate("Расходы");
        await Task.Delay(120);
        Render(editor, "spending");
        editor.Navigate("Команды");
        Render(editor, "keys");
        editor.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Assert(host.PreferencesWindow == null, editor.Error.Text);
        var reloaded = path.Load();
        Assert(reloaded.Shortcuts[LocalCommand.Stop] == new Hotkey(3, 0x78), "key roundtrip");
        reloaded.Shortcuts[LocalCommand.Stop] = Preferences.ParseShortcut("Ctrl+Alt+F8");
        reloaded.Commands[LocalCommand.Stop] = "Хватит";
        reloaded.Name = "Север";
        host.Configure(reloaded);
        Assert(path.Load().Name == "Север", "name roundtrip");
        await FocusFixture();
        host.Submit("Север, покажи как включить фильтр");
        await Until(() => host.Marker.IsVisible, "custom name");
        Keys(0x11, 0x12, 0x77);
        await Until(() => !host.Control.Running && events.Count(e => e.Event == "stop") == 3, "custom hotkey", 500);
        host.Submit("Покажи как включить фильтр");
        host.Submit("Хватит");
        await Task.Delay(1400);
        Assert(Last == "replace Бета" && !host.Control.Running && events.Count(e => e.Event == "stop") == 4, "custom stop");
        await ScreenInput();
        host.Command(LocalCommand.End);
        await Planning();
        await Gestures();
        await Editing();
        await BatchTests();
        await Lists();
        await Chat();
        await Learning();
        await DirectCommands();
        await UnseenControls();
        await RequestedView();
        await ReplySource();
        await PrivacyTest();
        await RecordTest();
        await VideoTest();
        await Keyboard();
        await Pages();
        await Decisions();
        await Messages();
        await Programs();
        await ScreenMemory();
        await Monitors();
        await HandoffModes();
        await Details();
        await ContextTests();
        await ReportRecovery();
        await Routing();
        await SpendingChecks();
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Key
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(8)] public int Dx;
        [FieldOffset(12)] public int Dy;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(20)] public uint Mouse;
    }

    static void Keys(params ushort[] keys)
    {
        Assert(Native.GetForegroundWindow() == handle && Native.Pid(handle) == fixture.Id, "keyboard isolation");
        var packet = keys.Select(k => new Key { Type = 1, Vk = k })
            .Concat(keys.Reverse().Select(k => new Key { Type = 1, Vk = k, Flags = 2 })).ToArray();
        Assert(SendInput((uint)packet.Length, packet, Marshal.SizeOf<Key>()) == packet.Length, "key injection");
    }

    [DllImport("user32")] static extern uint SendInput(uint count, Key[] packet, int size);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern bool PostMessageW(nint hwnd, int message, nint w, nint l);
}
