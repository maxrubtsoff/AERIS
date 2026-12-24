using System.Text;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using global::Windows.Graphics.Imaging;
using global::Windows.Media.Ocr;
using global::Windows.Globalization;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static readonly WebSearch SearchFixture = new("https://search.test/results?word={query}", "https://images.test/images/search?q={query}");

    static Action<CoreWebView2> TestWeb(List<Uri> documents, Func<Uri, string>? page = null) => core =>
    {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = new Uri(e.Request.Uri);
            string body = "";
            if (e.ResourceContext == CoreWebView2WebResourceContext.Document)
            {
                documents.Add(uri);
                var name = uri.AbsolutePath.Trim('/');
                if (uri.Host == "images.test") name = "Ocean";
                body = page?.Invoke(uri) ?? $"<!doctype html><meta charset=utf-8><title>{name}</title><body style='font:32px Arial;padding:60px'><h1>{name}</h1>Лист {name}<p>ООО Маяк • 42000</p><button>Выбрать</button><p>Пароль: SENTINEL</p></body>";
            }
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)), 200,
                "OK", "Content-Type: text/html; charset=UTF-8\r\nCache-Control: no-store\r\n");
        };
    };

    static async Task BrowserTests()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var handlers = WebHandlers.Refresh();
        Assert(!handlers.Uncertain, "no Windows web associations");
        Assert(WebHandlers.ProcessName(@"""E:\Test Apps\New.Engine.EXE"" /web %1") == "new.engine" &&
            WebHandlers.ProcessName(@"D:\Tools\Другой.exe %1") == "другой" &&
            WebHandlers.ProcessName("unknown") == null, "executable metadata");
        var protectedSites = new Boundaries();
        protectedSites.Ignore(new(ExclusionType.Site, "private.test"));
        foreach (var process in handlers.Names)
            Assert(!protectedSites.Allows(handlers.Describe(process.ToUpperInvariant(), "window")), "unknown tab identity");
        Assert(protectedSites.Allows(handlers.Describe($"sample-{Guid.NewGuid():N}", "window")), "non-browser exclusion");
        Assert(!protectedSites.Allows(new WebHandlers().Describe("unknown", "window")), "unavailable catalog");
        var cold = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        for (int i = 0; i < 10; i++)
            Assert(handlers.Names.SetEquals(WebHandlers.Refresh().Names), "unstable web association");
        Console.WriteLine($"Browser associations PASS: {handlers.Names.Count} handlers, cold {cold:F1} ms, refresh {clock.Elapsed.TotalMilliseconds / 10:F2} ms");
        var path = new OptionsFile(Path.Combine(Output, $"browser-{Guid.NewGuid():N}"));
        host = new Desktop(path, () => throw new Exception("unexpected close"), _ => false, devices: false);
        Assert(host.Options.Search == new WebSearch(), "preselected provider");
        host.Configure(host.Options with { Search = SearchFixture });
        Assert(path.Load().Search == SearchFixture, "lost search preference");
        var documents = new List<Uri>();
        var loaded = new List<string>();
        var vector = new float[Speakers.Dimension];
        vector[3] = 1;
        var id = host.Voices.Save("Голос", [vector, vector, vector]);
        host.BrowserFixture = TestWeb(documents);
        host.Trace += loaded.Add;
        host.Start();
        await Task.Delay(130);
        void Say(string text, bool final = true) => host.OnSpeech(new("utterance", Text: text,
            Embedding: vector, Words: [], Start: Environment.TickCount64, Final: final));
        using (var substitute = new ScriptedPlanner(q =>
        {
            Assert(!q.Available.Contains("open(browser"), "offered the wrong browser");
            return SingleControl("open", "browser", "");
        }))
        {
            Say("Аэрис, открой браузер", false);
            await Task.Delay(250);
            Assert(host.Browsers.Count == 0, "started browser before hearing its name");
            Say("Аэрис, открой браузер Неизвестный.");
            await Until(() => !host.Control.Running, "named browser refusal");
            Assert(host.Browsers.Count == 0 && host.LastMessage!.Contains("Какой браузер"), "substituted browser");
            substitute.Verify(1);
        }
        host.Command(LocalCommand.End);
        long ended = Environment.TickCount64;
        await Until(() => Environment.TickCount64 > ended, "new speech segment after End");
        Console.WriteLine("No browser substitution PASS: partial name and incorrect provider proposal");
        long t0 = Environment.TickCount64;
        Say("Аэрис, открой браузер и найди фотографии гор", false);
        await Until(() => host.Browsers.Count == 1, "early window");
        long shown = Environment.TickCount64;
        var browser = host.Browsers[0];
        Say("Аэрис, открой браузер и найди фотографии гор", false);
        await Until(() => browser.Ready || browser.Current?.Success == false, "WebView2 startup", 20000);
        Console.WriteLine($"web ready {browser.Ready}, focus {Native.GetForegroundWindow() == browser.Handle}, " +
            $"visible {host.Workspace.Identify(browser.Handle) is { } view && host.Workspace.Visible(view)} " +
            $"rect {browser.Bounds()}");
        Assert(browser.Ready && documents.Count == 0 && loaded.Count(s => s == "browser-open") == 1, "early external effect or WebView startup");
        await FocusOwned(browser.Handle, Environment.ProcessId);
        Say("Аэрис, открой браузер и найди фотографии гор… нет, лучше океана");
        await Until(() => !host.Control.Running, "search");
        Assert(documents.Count == 1 && Uri.UnescapeDataString(documents[0].Query).Contains("фотографии океана") &&
            !Uri.UnescapeDataString(documents[0].Query).Contains("гор") && host.Browsers.Count == 1, "search correction: " + host.LastMessage);
        await Until(() => browser.Ready, "first load");
        Console.WriteLine($"Early launch {shown - t0} ms, 1 local search after correction");
        Say("Найди фотографии гор");
        await Task.Delay(330);
        Say("Нет, лучше океана");
        await Until(() => !host.Control.Running, "corrected search in two turns");
        Assert(documents.Count == 2 && documents.All(u => Uri.UnescapeDataString(u.Query).Contains("фотографии океана")),
            "partial leaked: " + host.LastMessage);
        await Until(() => browser.Ready, "second load");
        long start = Environment.TickCount64;
        host.OnSpeech(new("onset", Start: start));
        host.OnSpeech(new("onset", Start: start + 1));
        host.OnSpeech(new("utterance", Text: "Найди фотографии гор", Embedding: vector, Words: [], Start: start, Final: true));
        await Task.Delay(1150);
        Assert(documents.Count == 2 && host.Control.Running, "old search sent during second utterance");
        host.OnSpeech(new("utterance", Text: "Нет, лучше океана", Embedding: vector, Words: [], Start: start + 1, Final: true));
        await Until(() => !host.Control.Running, "correction after delayed recognition");
        Assert(documents.Count == 3 && documents.All(u => Uri.UnescapeDataString(u.Query).Contains("фотографии океана")),
            "wrong query after overlapping recognition");
        await Until(() => browser.Ready, "third load");
        Say("Найди фотографии гор");
        host.OnSpeech(new("onset", Start: Environment.TickCount64));
        host.OnSpeech(new("error", Source: "recognizer"));
        await Until(() => !host.Control.Running, "interrupted search");
        Assert(documents.Count == 3 && host.LastMessage!.Contains("Запрос не отправлен"), "sent after speech failure");
        Console.WriteLine("A2 PASS: delayed first transcript did not release a search, recognizer failure blocked the next");
        var mountainQuery = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            if (request.Text.Contains("фотографии гор")) waiting.TrySetResult();
            return mountainQuery.Task;
        });
        Say("Подбери и найди в интернете фотографии гор");
        await Until(() => waiting.Task.IsCompleted, "mountain request");
        Say("Найди фотографии океана");
        mountainQuery.SetResult(PlanReply(ActionRow("search", "browser", "фотографии гор")));
        await Until(() => !host.Control.Running, "late model correction");
        await Task.Delay(350);
        Assert(documents.Count == 4 && documents.All(u => Uri.UnescapeDataString(u.Query).Contains("фотографии океана")) &&
            loaded.Count(s => s == "browser-open") == 1, "late model sent outdated search " + host.LastMessage);
        host.SimulatedProvider = null;
        Console.WriteLine("A2 PASS: delayed mountain plan ignored, only ocean and one browser");
        var first = browser.Current!;
        browser.Navigate(first, new("https://a.test/Cobalt"));
        await Until(() => browser.Ready && first.Host == "a.test", "first tab");
        var second = await browser.AddAsync(new("https://a.test/Saffron"));
        await Until(() => browser.Ready && second.Host == "a.test", "second tab");
        var third = await browser.AddAsync(new("https://b.test/Orchid"));
        await Until(() => browser.Ready && third.Host == "b.test", "third tab");
        async Task Inspect(BrowserWindow window, BrowserWindow.Page page, string label, bool allowed)
        {
            await FocusOwned(window.Handle, Environment.ProcessId);
            window.Select(page);
            Assert(host.Workspace.Identify(window.Handle) == null, "transition has identity");
            await Until(() => window.Ready && window.Current == page, "selected " + label);
            await Task.Delay(140);
            var app = host.Workspace.Identify(window.Handle);
            Assert(app?.Surface.Tab == page.Id && app.Surface.Site == page.Host, "routing mismatch");
            Assert(host.Workspace.Visible(app!) == allowed && host.Workspace.Allows(app!, true, Tool.Integration) == allowed,
                "permission mismatch " + label + " " + host.LastMessage);
            using var frame = await Task.Run(() => host.Capture.Take(host.Screen, default));
            Assert((frame?.Contains(window.Handle) ?? false) == allowed, "captured excluded tab or missing page: " + label);
            var projection = await Task.Run(() => host.ProtectedScreen.Read(default));
            Assert((projection?.Windows.Any(w => w.Window.Handle == window.Handle) ?? false) == allowed, "video permission " + label);
            if (!allowed) return;
            var state = await Task.Run(() => Inspection.Read(app!, host.Screen, default));
            string data = state.Caption + " " + state.Context;
            Assert(data.Contains(label) && !data.Contains("SENTINEL"), "off-tab source or credential");
            string recorded = projection!.Text;
            Assert(recorded.Contains(label) && !recorded.Contains("SENTINEL"), "recorded protected text");
            string jpeg = await RawOcr(projection.Image(1920, true).Bytes);
            string png = await RawOcr(projection.Image(1920).Bytes);
            Assert(!jpeg.Contains("SENTINEL") && !png.Contains("SENTINEL"), "redaction image");
            var layer = frame!.Layers.First(l => l.Handle == window.Handle);
            var text = await Reading.RecognizeWindow(frame, layer, default, "en-US");
            Assert(text.Text.Contains(label) || text.Text.Contains(label.ToUpperInvariant()), "OCR " + label + " " + text.Text);
            foreach (var other in new[] { "Cobalt", "Saffron", "Orchid" }.Where(s => s != label))
                Assert(!text.Text.Contains(other) && !data.Contains(other) && !recorded.Contains(other)
                    && !jpeg.Contains(other) && !png.Contains(other), "inactive tab in video, OCR or UIA: " + other);
        }
        await Inspect(browser, first, "Cobalt", true);
        Say("Игнорируй эту вкладку до конца сеанса");
        Assert(host.LastMessage!.Contains("Исключено"), "voice tab ignore " + host.LastMessage);
        await Inspect(browser, first, "Cobalt", false);
        for (int i = 0; i < 10; i++)
        {
            browser.Select(second);
            browser.Select(first);
            Assert(host.Workspace.Identify(browser.Handle) == null, "fast switch exposed tab");
        }
        await Inspect(browser, second, "Saffron", true);
        await Inspect(browser, third, "Orchid", true);
        await Inspect(browser, first, "Cobalt", false);
        var moved = browser.DetachPage()!;
        await Until(() => moved.Ready, "move tab across windows", 7000);
        await Inspect(moved, first, "Cobalt", false);
        Assert(!host.Observer.Memory.Recall("Cobalt", host.Screen.Handle)?.Summary.Contains("Cobalt") ?? true,
            "ignored marker in memory");
        Say("Верни эту вкладку");
        await Inspect(moved, first, "Cobalt", true);
        Say("Игнорируй эту вкладку");
        host.Command(LocalCommand.End);
        host.Activate();
        await Inspect(moved, first, "Cobalt", true);
        path.Save(host.Options);
        using (var locked = File.OpenRead(Path.Combine(path.Root, "settings.json")))
        {
            Say("Никогда не смотри на этот сайт");
            Assert(host.LastMessage!.Contains("Не удалось сохранить") && path.Load().Exclusions.Count == 0 &&
                !host.Workspace.Visible(host.Workspace.Identify(moved.Handle)!) && host.Observer.Memory.Bytes == 0,
                "failed save bypassed protection " + host.LastMessage);
        }
        Say("Никогда не смотри на этот сайт");
        Assert(path.Load().Exclusions.Contains(new Exclusion(ExclusionType.Site, "a.test")), "persistent exclusion");
        await Inspect(moved, first, "Cobalt", false);
        await Inspect(browser, second, "Saffron", false);
        var fourth = await browser.AddAsync(new("https://a.test/Jade"));
        await Until(() => browser.Ready && fourth.Host == "a.test", "new blocked tab");
        await Inspect(browser, fourth, "Jade", false);
        await Inspect(browser, third, "Orchid", true);
        var prompts = new List<Query>();
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            prompts.Add(q);
            return Task.FromResult(prompts.Count == 1 ? PlanReply(ActionRow("look", "")) : Answer("Готово"));
        });
        host.Submit("Что сейчас видно здесь?");
        await Until(() => !host.Control.Running, "protected page", 12000);
        Assert(prompts.Count == 2 && prompts[1].Image is { Length: > 0 } && prompts[0].Image == null &&
            prompts.All(p => p.Text.Contains("Orchid") && !p.Text.Contains("Cobalt") && !p.Text.Contains("Saffron")
                && !p.Text.Contains("SENTINEL")), "prompt or picture " + host.LastMessage);
        var image = await RawOcr(prompts[1].Image!);
        Assert(!image.Contains("SENTINEL") && !image.Contains("Cobalt") && !image.Contains("Saffron") &&
            !image.Contains("Jade") && image.Contains("Orchid"), "unfiltered projection OCR: " + image);
        host.Command(LocalCommand.End);
        host.Voices.Delete(id);
        Assert(documents.All(uri => uri.Host is "a.test" or "b.test" or "images.test"), "external navigation");
        Console.WriteLine("WebView2 PASS: early, corrections, 4 tabs, 2 hosts, transition, move, temporary and permanent, OCR, UIA, prompt");
        host.SimulatedProvider = null;
        await SearchServices(documents);
    }

    static async Task<string> RawOcr(byte[] png)
    {
        using var buffer = new MemoryStream(png);
        var source = System.Windows.Media.Imaging.BitmapDecoder.Create(buffer, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var frame = new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        byte[] pixels = new byte[frame.PixelWidth * frame.PixelHeight * 4];
        frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            frame.PixelWidth, frame.PixelHeight, BitmapAlphaMode.Ignore);
        var engine = OcrEngine.TryCreateFromLanguage(new Language("en-US"));
        return (await engine.RecognizeAsync(bitmap)).Text;
    }
}
