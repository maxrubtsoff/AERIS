using System.Diagnostics;
using Aeris.Windows;
using Aeris.Speech;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Opt in on the test PC only. The profile, content and expected effects
    // are unique to this run. No access to existing browser windows.
    static async Task ExternalCaptionTest(string? voice)
    {
        var root = Directory.CreateDirectory(Path.Combine(Output, $"external-{Guid.NewGuid():N}")).FullName;
        var page = Path.Combine(root, "page.html");
        File.WriteAllText(page, """
            <!doctype html><meta charset="UTF-8"><title>Loading</title>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
            <style>body{padding:80px} a,button{display:block;font:28px Arial;margin:24px;padding:12px}</style>
            <script>let n = 0; function hit(key){document.title = 'Trial ' + (++n) + ' ' + key; return false}</script>
            <a href="https://example.invalid/inbox" onclick="return hit('mail')">Яндекс.Почта</a>
            <button onclick="hit('map')">Новая карта</button>
            <a href="#wrong" onclick="return hit('wrong')">Выписка</a>
            <button onclick="hit('wrong')">Выписка</button>
            <button disabled>Доставка</button>
            <script>requestAnimationFrame(() => {document.title = "Trial 0"})</script>
            """);
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google", "Chrome", "Application", "chrome.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = root };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, "profile"), "--no-first-run",
            "--no-default-browser-check", "--disable-background-networking", "--disable-extensions", "--disable-sync", "--disable-backgrounding-occluded-windows",
            "--window-size=980,850", "--window-position=150,140",
            "--new-window", new Uri(page).AbsoluteUri }) start.ArgumentList.Add(arg);
        using var browser = Process.Start(start) ?? throw new Exception("isolated browser");
        nint window = 0;
        bool Owned() => !browser.HasExited && window != 0 && Native.Pid(window) == browser.Id;
        try
        {
            await Until(() =>
            {
                browser.Refresh();
                window = browser.MainWindowHandle;
                return Owned() && (Native.Title(window).StartsWith("Loading") || Native.Title(window).StartsWith("Trial 0"));
            }, "local page", 20000);
            host = new Desktop(new OptionsFile(Path.Combine(root, "settings")), () => { },
                id => id == browser.Id, devices: voice != null,
                speech: callback => new SpeechHost(callback, Path.GetFullPath("tests/speech/dialogue.py")));
            host.Start();
            using var audio = voice == null ? null : await Dictation.Enroll(voice);
            await Task.Delay(480);
            host.Open();
            Assert(Native.GetForegroundWindow() != host.Panel.Hwnd(), "notification took focus");
            if (Owned()) Native.SetForegroundWindow(window);
            await Until(() => Owned() && Native.GetForegroundWindow() == window, "own foreground");
            host.Panel.Hide();
            await Until(() => Owned() && Native.Title(window).StartsWith("Trial 0"), "page rendered", 6000);
            await Task.Delay(350);
            Assert(host.Workspace.Identify(window) is { Surface.Browser: true } view && host.Workspace.Allows(view),
                "external window not accessible");
            var events = new List<string>();
            host.Trace += events.Add;
            async Task Request(string command, string? expected, string? title = null)
            {
                Assert(Owned() && Native.GetForegroundWindow() == window, "wrong window");
                events.Clear();
                var watch = Stopwatch.StartNew();
                string previous = Native.Title(window);
                bool spoken = audio != null && title is "Trial 1 mail" or "Trial 2 mail";
                if (spoken) await audio!.Say("Аэрис, " + command.ToLowerInvariant() + ".", pace: true);
                else host.Submit(command);
                await Until(() => host.Pending != null || !host.Control.Running, "review", 12000);
                Assert(host.Browsers.Count == 0, "unexpected built-in browser");
                if (expected == null)
                {
                    Assert(host.Pending == null && !events.Contains("dispatch") && previous == Native.Title(window),
                        "unexpected action");
                    Console.WriteLine($"{command} · no input, {host.LastMessage}");
                    return;
                }
                Assert(!events.Contains("speech-request"), "unexpected voice output");
                if (host.Pending is { } review)
                {
                    Assert(previous == Native.Title(window) && review.Items.Single().Target.Contains(expected),
                        "unexpected review target " + host.LastMessage);
                    Assert(title == null, "unexpected approval for navigation");
                    host.Respond(review.Id, false);
                }
                else Assert(title != null, "missing review for uncertain button");
                await Until(() => !host.Control.Running, "click outcome", 10000);
                string target = title ?? previous;
                if (title != null) await Until(() => Owned() && Native.Title(window).StartsWith(target), "JS click count");
                Assert(Owned() && Native.Title(window).StartsWith(target) &&
                    events.Count(x => x == "dispatch") == (title == null ? 0 : 1), "wrong result " + host.LastMessage);
                Console.WriteLine($"{command} · elapsed {watch.ElapsedMilliseconds} ms, {target}");
                await Task.Delay(120);
            }
            async Task LinkRequests()
            {
                await Request("Открой Яндекс Почту", "Яндекс.Почта", "Trial 1 mail");
                await Request("Нажми Яндекс Почту", "Яндекс.Почта", "Trial 2 mail");
            }
            if (audio == null) await LinkRequests();
            else
            {
                audio.Measure();
                fixture = browser;
                try { await audio.Run("external", LinkRequests); }
                finally { fixture = null!; }
            }
            await Request("Открой новую карту", "Новая карта");
            await Request("Нажми на ссылку Яндекс Почта", "Яндекс.Почта", "Trial 3 mail");
            await Request("Открой выписку", null);
            await Request("Нажми доставку", null);
            host.Protection.Ignore(new(ExclusionType.Site, "private.test"));
            await Request("Нажми Яндекс Почту", null);
            Assert(Owned() && Native.Title(window).StartsWith("Trial 3 mail") && host.Browsers.Count == 0, "stray click");
            Console.WriteLine("External page PASS: real browser, local page, three clicks, refusal, duplicates, disabled, site guard, no model");
        }
        finally
        {
            host?.Command(LocalCommand.End);
            if (Owned()) PostMessageW(window, 0x10, 0, 0);
            else if (!browser.HasExited) browser.CloseMainWindow();
            if (!browser.WaitForExit(6000)) Console.WriteLine("Isolated profile still closing");
        }
    }
}
