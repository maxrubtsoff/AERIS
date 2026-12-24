using System.Text;
using Aeris.UI;
using Aeris.Web;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void SchedulePage(CoreWebView2 core)
    {
        const string schedule = """
            <!doctype html><meta charset=utf-8><title>Переходы по времени</title>
            <style>
            body{font:20px Arial;margin:26px} section{display:grid;grid-template-columns:repeat(3,150px);gap:7px}
            section div{background:#ecd;padding:14px;height:26px}
            </style>
            <h2>Расписание</h2><section>
            <div>Линия</div><div>Начало</div><div>Окончание</div>
            <div>Восточная</div><div></div><div>19:30</div>
            </section>
            <p id="position">Интервал 1</p>
            <script>
            let current = 1;
            document.addEventListener("keydown", event => {
                if (!event.isTrusted || event.altKey || event.ctrlKey || event.shiftKey || event.metaKey) return;
                const change = {ArrowLeft:-1, ArrowRight:1, ArrowUp:-5, ArrowDown:5}[event.key];
                if (!change) return;
                event.preventDefault();
                current += change;
                document.getElementById("position").textContent = "Интервал " + current;
            });
            </script>
            """;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Response != null) return;
            string body = new Uri(e.Request.Uri).AbsolutePath switch
            {
                "/" => schedule,
                "/field" => schedule + "<input value=SENTINEL type=password>",
                "/secret" => schedule + "<b>Секретный ключ</b><div>SENTINEL</div>",
                "/child" => schedule + "<iframe src='https://other.test/empty'></iframe>",
                "/hidden" => schedule + """
                    <div style="opacity:0">SENTINEL</div>
                    <div style="visibility:hidden">SENTINEL</div>
                    <div style="position:absolute;left:3000px">SENTINEL</div>
                    <div style="text-indent:-10000px">SENTINEL</div>
                    <div style="position:relative">SENTINEL<b style="position:absolute;inset:0;background:#ccc">Верх</b></div>
                    """,
                _ => ""
            };
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(body)), 200,
                "OK", "Content-Type: text/html; charset=UTF-8\r\nCache-Control: no-store\r\n");
        };
    }

    static async Task<BrowserWindow> OpenSchedule(Action<CoreWebView2>? fixture = null)
    {
        host = new Desktop(new(Path.Combine(Output, $"schedule-{Guid.NewGuid():N}")),
            () => throw new Exception("unexpected close"), _ => false, devices: false)
        { BrowserFixture = fixture ?? SchedulePage };
        host.Start();
        var browser = host.CreateBrowser();
        await browser.AddAsync(new("https://calendar.test/"));
        await Until(() => browser.Ready, "schedule initialization", 15000);
        await FocusOwned(browser.Handle, Environment.ProcessId);
        browser.Current!.Web.Focus();
        await Task.Delay(180);
        host.Activate();
        return browser;
    }

    static async Task WebLayoutTest()
    {
        var browser = await OpenSchedule();
        var original = host.Workspace.Identify(browser.Handle)!;
        using (var planner = new ScriptedPlanner(prompt =>
        {
            Assert(prompt.Available.Contains("layout") && prompt.Screen.Contains("Расписание"), "no current page");
            return PlanReply(ActionRow("layout", ""));
        }, prompt =>
        {
            Assert(prompt.Screen.Contains("Сетка 2×3") && prompt.Screen.Contains("|Восточная|∅|19:30|") &&
                !prompt.Screen.Contains("SENTINEL"), "no geometry " + prompt.Screen);
            return PlanReply(ActionRow("answer", "Восточная", "Восточная до 19:30.", expect: "19:30"));
        }))
        {
            host.Submit("Покажи время окончания в таблице на этой странице.");
            await Until(() => !host.Control.Running, "schedule answer");
            Assert(host.LastMessage == "Восточная до 19:30." && host.Marker.IsVisible, "unverified row " + host.LastMessage);
            planner.Verify(2);
        }

        // A provider can ask for fresh positions while the window caption changes.
        // Never pay twice for the same read or follow the user into a different tab.
        using (var planner = new ScriptedPlanner(prompt =>
        {
            browser.Dispatcher.Invoke(() => browser.Title = "Новое время на том же сайте");
            return PlanReply(ActionRow("layout", ""));
        }, prompt =>
        {
            Assert(prompt.Screen.Contains("Сетка 2×3"), "second request for the same observation");
            return Answer("Вижу обновлённую схему.");
        }))
        {
            host.Submit("Покажи расписание на этой странице.");
            await Until(() => !host.Control.Running, "new caption");
            Assert(host.LastMessage == "Вижу обновлённую схему.", "caption " + host.LastMessage);
            planner.Verify(2);
        }

        foreach (var route in new[] { "hidden", "field", "secret", "child" })
        {
            browser.Navigate(browser.Current!, new("https://calendar.test/" + route));
            Assert(await Viewport.Read(host, original, default) == null, "stale document");
            await Until(() => browser.Ready, route);
            var view = host.Workspace.Identify(browser.Handle)!;
            var page = await Viewport.Read(host, view, default);
            if (route == "hidden")
                Assert(page != null && page.Text.Contains("Верх") && !page.Text.Contains("SENTINEL"), "hidden " + page?.Text);
            else Assert(page == null, "unexpected access " + route);
        }
        var previous = browser.Current!;
        var added = await browser.AddAsync(new("https://calendar.test/"));
        await Until(() => browser.Ready, "new tab");
        var current = host.Workspace.Identify(browser.Handle)!;
        var pending = Viewport.Read(host, current, default);
        browser.Select(previous);
        Assert(await pending == null, "in-flight content after switch");
        await Until(() => browser.Ready, "old tab");
        browser.Select(added);
        await Until(() => browser.Ready, "return to tab");
        var pageNow = host.Workspace.Identify(browser.Handle)!;
        Assert(await Viewport.Read(host, pageNow, default) != null, "new visible document");
        using (var planner = new ScriptedPlanner(prompt =>
        {
            browser.Dispatcher.Invoke(() => browser.Select(previous));
            return PlanReply(ActionRow("layout", ""));
        }))
        {
            host.Submit("Покажи расписание на этой странице.");
            await Until(() => !host.Control.Running, "tab changed during provider call");
            Assert(host.LastMessage!.Contains("сверить расположение"), "switched during response " + host.LastMessage);
            planner.Verify(1);
        }
        browser.Select(added);
        await Until(() => browser.Ready, "return from provider switch");
        pageNow = host.Workspace.Identify(browser.Handle)!;
        host.Protection.Ignore(new(ExclusionType.Site, "calendar.test"));
        Assert(await Viewport.Read(host, pageNow, default) == null, "site exclusion");
        host.Protection.End();
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation] });
        Assert(await Viewport.Read(host, pageNow, default) == null, "API disabled");
        host.Command(LocalCommand.End);
        Console.WriteLine("Web layout PASS: 2×3 schedule, prompt, position, hidden text, secret, field, frame, stale, switch, site, disabled");
    }
}
