using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;
using Aeris.UI;
using Aeris.Web;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Pinned external application. No game assets or code are linked into AERIS.
    const string Site = "2048-478b6ec346e3787f589e4af751378d06ded4cbbc";
    const string ArchiveHash = "ABA89E4AA20419312F712D7F6D4D038F0E25096591120E2F483F7364108CED29";
    static readonly Uri WebTaskPage = new("https://play.test/");

    static Action<CoreWebView2> ExternalPage()
    {
        using var file = File.OpenRead(Path.Combine("artifacts", "night", "sites", Site + ".zip"));
        Assert(Convert.ToHexString(SHA256.HashData(file)) == ArchiveHash, "external test site changed");
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var resources = new Dictionary<string, byte[]>();
        foreach (var item in zip.Entries.Where(i => i.Name != "" && i.FullName.StartsWith(Site + "/")))
        {
            using var input = item.Open();
            using var data = new MemoryStream();
            input.CopyTo(data);
            resources.Add(item.FullName[Site.Length..], data.ToArray());
        }
        Assert(resources.ContainsKey("/index.html"), "index missing");
        return core =>
        {
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var uri = new Uri(e.Request.Uri);
                string name = uri.AbsolutePath == "/" ? "/index.html" : uri.AbsolutePath;
                if (uri.Host != WebTaskPage.Host || uri.Scheme != "https" || e.Request.Method != "GET" ||
                    !resources.TryGetValue(name, out var bytes))
                {
                    e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(), 404, "Blocked", "");
                    return;
                }
                var mime = Path.GetExtension(name) switch
                {
                    ".html" => "text/html; charset=utf-8", ".css" => "text/css", ".js" => "text/javascript",
                    ".woff" => "font/woff", ".woff2" => "font/woff2", ".ttf" => "font/ttf",
                    ".png" => "image/png", ".ico" => "image/x-icon", _ => "application/octet-stream"
                };
                const string policy = "default-src 'self'; connect-src 'none'; script-src 'self'; " +
                    "style-src 'self' 'unsafe-inline'; img-src 'self' data:; frame-src 'none'";
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(bytes, false), 200, "OK",
                    $"Content-Type: {mime}\r\nCache-Control: no-store\r\nContent-Security-Policy: {policy}\r\n");
            };
        };
    }

    static async Task<BrowserWindow> OpenWebTask(bool startBlank = false)
    {
        var path = new OptionsFile(Path.Combine(Output, $"site-{Guid.NewGuid():N}"));
        host = new Desktop(path, () => throw new Exception("unexpected close"), _ => false, devices: false)
        {
            BrowserFixture = ExternalPage()
        };
        host.Start();
        var browser = host.CreateBrowser();
        browser.WindowState = WindowState.Maximized;
        var page = await browser.AddAsync(startBlank ? null : WebTaskPage);
        await Until(() => browser.Ready && (startBlank || page.Host == WebTaskPage.Host), "site initialization", 15000);
        await FocusOwned(browser.Handle, Environment.ProcessId);
        page.Web.Focus();
        await Task.Delay(480);
        return browser;
    }

    static async Task WebObservation()
    {
        var browser = await OpenWebTask();
        var page = browser.Current!;
        var window = host.Workspace.Identify(browser.Handle)!;
        Assert(host.Workspace.Visible(window), "site not visible");
        await using (var preview = File.Create(Path.Combine(Output, "web-initial.png")))
            await page.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, preview);
        var sw = Stopwatch.StartNew();
        var read = await Task.Run(() => Inspection.Read(window, host.Screen, default));
        Console.WriteLine($"First UIA inspection {sw.Elapsed.TotalMilliseconds:F2} ms, {read.Elements.Length} controls");
        Assert(read.Elements.Any(f => f.Kind == "Hyperlink" && f.Label == "New Game") &&
            read.Elements.Count(f => f.Kind == "Text" && f.Label is "2" or "4") == 2, "visible initial numbers");
        foreach (var fact in read.Elements)
            Console.WriteLine($"{fact.Kind} {fact.Rect.Center.X},{fact.Rect.Center.Y} {fact.Rect.Width}×{fact.Rect.Height} {fact.Label} {fact.Value}");
        sw.Restart();
        for (int i = 0; i < 10; i++)
            await Task.Run(() => Inspection.Read(window, host.Screen, default));
        Console.WriteLine($"Web observation PASS: UIA {sw.Elapsed.TotalMilliseconds / 10:F2} ms/read");
        sw.Restart();
        var viewport = await Viewport.Read(host, window, default);
        Console.WriteLine($"Initial layout {sw.Elapsed.TotalMilliseconds:F2} ms, plain {viewport?.Plain}, focus {viewport?.Focused}");
        Console.WriteLine(viewport?.Text);
        Assert(viewport != null && viewport.Text.Contains("Сетка 4×4") &&
            viewport.Text.Count(c => c == '∅') == 15, "missing visible cells");
        sw.Restart();
        for (int i = 0; i < 10; i++)
            Assert((await Viewport.Read(host, window, default))?.Text == viewport!.Text, "unstable viewport");
        Console.WriteLine($"Layout PASS: {sw.Elapsed.TotalMilliseconds / 10:F2} ms/read");
    }
}
