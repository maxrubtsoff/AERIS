using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task<BrowserWindow.Page> LocalPage(BrowserWindow browser, string address)
    {
        var page = await browser.AddAsync(new Uri(address));
        await Until(() => browser.Ready && browser.Current == page, "local tab", 15000);
        return page;
    }

    static async Task TabBoundary()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Exclusions = [],
            Transfer = new(Transfer.Automatic, 150, 0) });
        host.Activate();
        var documents = new List<Uri>();
        host.BrowserFixture = TestWeb(documents);
        var browser = host.CreateBrowser();
        try
        {
            var hidden = await LocalPage(browser, "https://a.test/Orchid");
            var visible = await LocalPage(browser, "https://b.test/Cobalt");
            await FocusOwned(browser.Handle, Environment.ProcessId);
            host.Configure(host.Options with { Exclusions = [new(ExclusionType.Tab, hidden.Id)] });
            var current = host.Workspace.Identify(browser.Handle)!;
            Assert(current.Surface.Tab == visible.Id && host.Workspace.Visible(current), "test browser not visible");

            foreach (var tool in new[] { Tool.Automation, Tool.Input })
            {
                host.Configure(host.Options with { Tools = [tool] });
                int mark = events.Count;
                host.Submit("Нажми Вкладка 1");
                await Until(() => host.Pending != null || !host.Control.Running, "header click");
                if (host.Pending != null) host.Respond(host.Pending.Id, true);
                await Until(() => !host.Control.Running, "header action complete");
                await Task.Delay(250);
                Assert(browser.Current == visible && browser.Ready && current == host.Workspace.Identify(browser.Handle) &&
                    !events.Skip(mark).Any(e => e.Event == "dispatch"), "tab exclusion bypass via header");
                Assert(!events.Skip(mark).Any(e => e.Event == "consent"), "proposed header action");
            }
            host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Input] });
            var state = await Task.Run(() => Inspection.Read(current, host.Screen, default));
            var button = state.Unique("Выбрать");
            Assert(button is { Kind: "Button" } && host.Workspace.At(current, button.Rect), "active page lost");
            Assert(state.Elements.Any(f => f.Protected) && state.Elements.All(f => !f.Label.Contains("SENTINEL")),
                "secret not hidden");
            Assert(!state.Elements.Any(f => f.Label == "Вкладка 1" || f.Label == "Адрес или поиск" || f.Label.Contains("Orchid")),
                "browser controls mixed with active page");
            var point = browser.Headers.PointToScreen(new(12, 12));
            var header = new Box((int)point.X, (int)point.Y, (int)point.X + 40, (int)point.Y + 12);
            Assert(Native.TopAt(header.Center) == browser.Handle && !host.Workspace.At(current, header), "tab bar is actionable");
            using var frame = await Task.Run(() => host.Capture.Take(host.Screen, default));
            var layer = frame!.Layers.Single(l => l.Handle == browser.Handle);
            Assert(layer.Page == current.PageBounds && layer.Page!.Value.Covers(button!.Rect), "page capture region");
            for (int y = header.Top; y < header.Bottom; y++)
            {
                int offset = (y - frame.Screen.Bounds.Top) * frame.Stride + (header.Left - frame.Screen.Bounds.Left) * 4;
                Assert(!frame.Data.AsSpan(offset, header.Width * 4).ContainsAnyExcept((byte)0), "tab bar pixels captured");
            }
            var ocr = await Reading.RecognizeWindow(frame, layer, default, "en-US");
            Assert(ocr.Text.Contains("Cobalt", StringComparison.OrdinalIgnoreCase) && !ocr.Text.Contains("Orchid"),
                "inactive tab or page lost in OCR");
            Assert(documents.Count == 2, "unexpected tab navigation");
            Console.WriteLine("Tab boundary PASS");
        }
        finally
        {
            browser.Close();
            host.Command(LocalCommand.End);
        }
    }
}
