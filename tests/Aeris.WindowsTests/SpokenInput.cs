using Aeris.Speech;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpokenGestures(Dictation audio)
    {
        var before = Native.Cursor();
        var screens = Display.All();
        host.Switch(screens[0]);
        try
        {
            await audio.Say("Аэрис.");
            Assert(host.Active, "gesture activation");
            foreach (var screen in screens.Take(2))
            {
                if (screen != screens[0]) await audio.Say("Перейди на второй монитор.");
                Assert(host.Screen == screen && host.Active, "spoken screen change");
                await Scene(0x8053, 0, "ready to drag");
                await Task.Delay(250);
                var app = host.Workspace.Identify(handle)!;
                var state = await Task.Run(() => Inspection.Read(app, screen, default));
                var source = state.Elements.First(e => e.Label == "Посылка").Rect.Center;
                var end = state.Elements.First(e => e.Label == "Склад").Rect.Center;
                var away = new Pixel((source.X + end.X) / 2, end.Y + 50);
                bool Point(Pixel at) => Native.TopAt(at) == handle && Native.Pid(handle) == fixture.Id &&
                    SetCursorPos(at.X, at.Y) && Native.Cursor() == at;
                Assert(Point(source), "source");
                long moved = 0, left = 0, origin = 0;
                void Follow(SpeechEvent e)
                {
                    if (e.Event == "origin") origin = e.Start;
                    if (e.Event != "cue") return;
                    if (e.Id == "there" && Point(end)) moved = Environment.TickCount64;
                    if (e.Id == "away" && Point(away)) left = Environment.TickCount64;
                }
                async Task Identify(string question, Pixel at, string label)
                {
                    Assert(Point(at), "point before question");
                    left = origin = 0;
                    host.VoiceEvent += Follow;
                    SpeechEvent heard;
                    try { heard = await audio.Say(question, pace: true, point: true); }
                    finally { host.VoiceEvent -= Follow; }
                    await Until(() => !host.Control.Running || host.Pending != null, "pointing answer");
                    Assert(origin > 0 && left > origin && Native.Cursor() == away && host.Pending == null &&
                        heard.Words is { Length: > 1 } timestamps && timestamps.All(w => w.End > w.Start) &&
                        timestamps[^1].End <= left + 100 && host.LastMessage!.Contains(label),
                        $"wrong word binding {question} · {host.LastMessage} · {heard.Words?.Length} words");
                    Console.WriteLine($"A3 spoken point PASS: {screen.Scale} · {question} · {label}, moved +{left-origin} ms");
                    host.Panel.Hide();
                }
                using (var model = new ScriptedPlanner(prompt =>
                {
                    Assert(Commands.Normalize(prompt.Request) == "что за точка" && prompt.Screen.Length == 0 &&
                        prompt.Available.Contains("gesture("), "pointer observation " + prompt.Request);
                    return PlanReply(ActionRow("gesture", "точка", "identify"));
                }))
                {
                    await Identify("Что это?", source, "Посылка");
                    Assert(model.Requests.Count == 0, "paid for local gesture");
                    await Identify("Что за точка?", end, "Склад");
                    model.Verify(1);
                }
                Assert(Point(source), "return pointer");
                left = origin = 0;
                host.VoiceEvent += Follow;
                SpeechEvent response;
                try { response = await audio.Say("Перетащи вот это сюда.", pace: true, gesture: true); }
                finally { host.VoiceEvent -= Follow; }
                var words = response.Words ?? [];
                Console.WriteLine($"Point: {moved-origin} ms, away {left-origin} ms, words " +
                    string.Join(", ", words.Select(w => $"{w.Text}: {w.Start-origin}..{w.End-origin}")));
                await Until(() => !host.Control.Running || host.Pending != null, "gesture offer");
                Assert(origin > 0 && moved > origin && left > moved && Native.Cursor() == away &&
                    host.Pending != null && host.LastMessage!.Contains("Посылка") && host.LastMessage.Contains("Склад") &&
                    Last == "ready to drag", "wrong gesture " + host.LastMessage);
                await audio.Allow();
                await Until(() => !host.Control.Running, "gesture");
                Assert(Last == "delivered" && !host.Input.Held && host.LastMessage!.Contains("Проверено"),
                    "delivery " + Last + " " + host.LastMessage);
                Console.WriteLine("A3 spoken PASS: " + screen.Scale);
            }
            await audio.End();
        }
        finally
        {
            host.Command(LocalCommand.End);
            if (Native.TopAt(Native.Cursor()) == handle) SetCursorPos(before.X, before.Y);
            host.Switch(screens[0]);
        }
    }

    static async Task SpokenSearch(Dictation audio)
    {
        await FocusFixture();
        host.Configure(host.Options with { Search = SearchFixture });
        List<Uri> documents = [];
        host.BrowserFixture = TestWeb(documents);
        long origin = 0, opened = 0, final = 0;
        int windows = 0;
        bool earlyRequest = false;
        void Clock(SpeechEvent e)
        {
            if (e.Event == "origin") origin = e.Start;
            if (e.Event != "utterance") return;
            Console.WriteLine($"Speech +{Environment.TickCount64 - origin} ms: {e.Text}");
            if (e.Final) final = Environment.TickCount64;
            if (documents.Count != 0) earlyRequest = true;
        }
        void Log(string value)
        {
            if (value != "browser-open") return;
            opened = Environment.TickCount64;
            windows++;
        }
        host.VoiceEvent += Clock;
        host.Trace += Log;
        try
        {
            await audio.Say("Аэрис, открой браузер и найди фотографии гор, нет, лучше океана.", pace: true);
            Console.WriteLine($"Browser visible +{opened-origin} ms, transcript +{final-origin} ms");
            Assert(origin > 0 && opened > origin && opened < final && !earlyRequest && windows == 1, "no early preparation");
            var browser = host.Browsers.Single();
            await Until(() => !host.Control.Running, "search launch " + host.LastMessage, 22000);
            bool OceanOnly() => documents.All(u => u.Host == "images.test" && u.AbsolutePath == "/images/search" &&
                Uri.UnescapeDataString(u.Query) == "?q=фотографии океана");
            Assert(browser.Ready && documents.Count == 1 && OceanOnly(), "correction in one turn " +
                browser.Ready + " " + host.LastMessage + " " + string.Join(" ", documents));
            host.VoiceEvent -= Clock;
            const string first = "Найди фотографии гор.", correction = "Нет, лучше океана.";
            int count = 1;
            foreach (int gap in audio.Paced ? new[] { 540, 1200 } : new[] { 200 })
            {
                if (audio.Paced) await audio.Correction(first, correction, gap);
                else
                {
                    await audio.Say(first);
                    await Task.Delay(gap);
                    await audio.Say(correction);
                }
                await Until(() => !host.Control.Running, "search in two turns");
                count++;
                Assert(windows == 1 && browser.Ready && documents.Count == count && OceanOnly(),
                    "correction in two turns " + host.LastMessage + " " + string.Join(" ", documents));
            }
            await audio.End();
            Console.WriteLine($"A2 spoken PASS: one window, {count} local WebView2 queries after correction, ocean only");
        }
        finally
        {
            host.VoiceEvent -= Clock;
            host.Trace -= Log;
            foreach (var browser in host.Browsers.ToArray()) browser.Close();
            host.BrowserFixture = null;
        }
    }
}
