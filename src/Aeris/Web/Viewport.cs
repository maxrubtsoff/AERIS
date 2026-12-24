using System.Runtime.InteropServices;
using System.Text.Json;
using Aeris.Core;
using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.Web;

// An immutable observation of one foreground tab. Only the fixed script in
// this assembly can read the page. A response is untrusted until revalidated.
internal sealed partial record Viewport(AppWindow Window, Box Bounds, Uri Address, PageLayout Layout,
    bool Focused, bool Plain, string Text)
{
    sealed record Reading(int Width, int Height, WebCell[]? Items, bool Focused, bool Plain, int Wait);
    static readonly JsonSerializerOptions format = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false, MaxDepth = 4, RespectNullableAnnotations = true
    };
    static readonly Lazy<string> script = new(() =>
    {
        using var content = typeof(Viewport).Assembly.GetManifestResourceStream("Aeris.Web.Viewport.js")!;
        using var reader = new StreamReader(content);
        return reader.ReadToEnd();
    });

    internal Caption[] Captions()
    {
        int X(double x) => Bounds.Left + (int)Math.Round(x * Bounds.Width / Layout.Width);
        int Y(double y) => Bounds.Top + (int)Math.Round(y * Bounds.Height / Layout.Height);
        return Layout.Items.Where(c => c.Text.Length > 0).Select(c => new Caption(c.Text,
            new(X(c.X - c.W / 2d), Y(c.Y - c.H / 2d), X(c.X + c.W / 2d), Y(c.Y + c.H / 2d)), "Text")).ToArray();
    }

    static Box Region(BrowserWindow.Page page)
    {
        var top = page.Web.PointToScreen(new(0, 0));
        var end = page.Web.PointToScreen(new(page.Web.ActualWidth, page.Web.ActualHeight));
        return new((int)Math.Round(top.X), (int)Math.Round(top.Y), (int)Math.Round(end.X), (int)Math.Round(end.Y));
    }

    internal static async Task<Viewport?> Read(Desktop desktop, AppWindow window, CancellationToken ct)
    {
        var workspace = desktop.Workspace;
        var browser = desktop.Browsers.FirstOrDefault(b => b.Handle == window.Handle);
        var page = browser?.Current;
        if (browser == null || page == null || !browser.Ready || !workspace.Allows(window, false, Tool.Integration) ||
            page.Web.Source is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } address ||
            address.IdnHost != window.Surface.Site) return null;
        var screen = desktop.Screen;
        var revision = desktop.Protection.Revision;
        var area = Region(page);
        bool Allowed() => screen == desktop.Screen && revision == desktop.Protection.Revision &&
            browser.Ready && browser.Current == page && page.Frames.Count == 0 && page.Id == window.Surface.Tab &&
            workspace.Allows(window, false, Tool.Integration) && Native.GetForegroundWindow() == window.Handle &&
            screen.Bounds.Covers(area) && Region(page) == area && page.Web.Source?.AbsoluteUri == address.AbsoluteUri &&
            page.Web.CoreWebView2.Source == address.AbsoluteUri;

        try
        {
            long until = Environment.TickCount64 + 3000;
            while (Allowed())
            {
                ct.ThrowIfCancellationRequested();
                var raw = await page.Web.ExecuteScriptAsync(script.Value).WaitAsync(TimeSpan.FromSeconds(2), ct);
                if (!Allowed() || raw.Length > 64000) return null;
                var data = JsonSerializer.Deserialize<Reading>(raw, format);
                if (data is { Wait: > 0 and <= 3000 })
                {
                    if (Environment.TickCount64 + data.Wait > until) return null;
                    await Task.Delay(data.Wait + 15, ct);
                    continue;
                }
                if (data is not { Wait: 0, Items: not null }) return null;
                var layout = new PageLayout(data.Width, data.Height, data.Items);
                string text = layout.Describe();
                if (text.Length == 0 || !Allowed()) return null;
                return new(window, area, address, layout, data.Focused, data.Plain, text);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException or TimeoutException)
        {
            // A closed page or an unrecognised response grants no permission to operate.
        }
        return null;
    }
}
