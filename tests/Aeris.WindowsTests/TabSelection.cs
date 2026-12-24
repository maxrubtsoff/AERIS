using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Reply TabPlan(PromptSnapshot question, string target, bool confirm = false, bool complete = true,
        bool offered = true)
    {
        Assert(question.Available.Split(' ').Contains("tab") == offered, "unexpected tab tool " + question.Available);
        Assert(question.Screen == "" && !question.HasMedia, "page content before tab switch");
        foreach (var token in new[] { "Orchid", "Saffron", "Cobalt", "Harbor", ".test", "SENTINEL" })
            Assert(!question.Available.Contains(token) && !question.LastResult.Contains(token), "tab routing disclosed " + token);
        return PlanReply(new { action = "tab", target, complete, confirm, risk = "low",
            reversible = true, others = false, reason = "Переход между открытыми страницами" });
    }

    static async Task SelectManually(BrowserWindow browser, BrowserWindow.Page page)
    {
        browser.Select(page);
        await Until(() => browser.Ready && browser.Current == page, "manual selection");
    }

    static async Task<BrowserWindow.Page[]> TabExamples(BrowserWindow browser) =>
    [
        await LocalPage(browser, "https://a.test/Orchid"),
        await LocalPage(browser, "https://b.test/Saffron"),
        await LocalPage(browser, "https://a.test/Cobalt"),
        await LocalPage(browser, "https://c.test/Harbor")
    ];

    static async Task TabSelection()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration], Transfer = new(Transfer.Automatic, 150, 0),
            Cloud = new(), Exclusions = [] });
        var documents = new List<Uri>();
        host.BrowserFixture = TestWeb(documents);
        foreach (var display in Display.All())
        {
            host.Switch(display);
            host.Activate();
            var browser = host.CreateBrowser();
            try
            {
                var pages = await TabExamples(browser);
                await FocusOwned(browser.Handle, Environment.ProcessId);
                int initial = documents.Count;
                await TabPositions(browser, pages);
                Assert(documents.Count == initial, "reloaded a tab");
                await RestrictedTabs(browser, pages);
                await ChangingTabs(browser, pages);
                await ReadAfterSwitch(browser, pages);
                Console.WriteLine($"Tab selection at {display.Scale} PASS");
            }
            finally
            {
                browser.Close();
                host.Command(LocalCommand.End);
                host.Configure(host.Options with { Tools = [Tool.Integration], Exclusions = [] });
            }
        }
    }

    static async Task TabPositions(BrowserWindow browser, BrowserWindow.Page[] pages)
    {
        var pointer = Native.Cursor();
        int mark = events.Count;
        async Task Go(string goal, string target, int number, bool? approval = null)
        {
            var before = browser.Current;
            string result = await WidgetRequest(goal, q => TabPlan(q, target, approval.HasValue), approval);
            var expected = pages[number - 1];
            Assert(browser.Current == expected && browser.Ready && expected.Web.IsVisible &&
                pages.Where(p => p != expected).All(p => !p.Web.IsVisible),
                $"wanted tab {number}, actual {browser.SelectedIndex + 1}, {result}");
            Assert(host.Workspace.Identify(browser.Handle)?.Surface.Tab == expected.Id, "wrong registry identity");
            Assert(Native.Cursor() == pointer, "pointer moved during the tab sequence");
            Assert(Native.GetForegroundWindow() == browser.Handle, "lost browser focus after selection");
            Assert(before == expected ? !result.StartsWith("Проверено") :
                result == $"Проверено. Активна вкладка {number}.", "wrong tab message " + result);
        }
        await Go("Верни самую первую вкладку", "first", 1);
        await Go("Переключись на предыдущую", "previous", 1);
        await Go("Покажи вторую вкладку", "2", 2);
        await Go("Страницу справа от активной", "next", 3);
        await Go("Останемся на третьей", "3", 3);
        await Go("К крайней справа", "last", 3, false);
        await Go("Нужна самая последняя", "last", 4, true);
        await Go("Следующая страница", "next", 4);
        await Go("Перейди на номер двадцать", "20", 4);
        await Go("Назад на одну позицию", "previous", 3);
        await Go("Что написано на другой вкладке?", "2", 3);
        using (var blocked = new ScriptedPlanner())
        {
            host.Submit("Не переключай вкладку");
            await Until(() => !host.Control.Running, "local prohibition");
            blocked.Verify(0);
            Assert(browser.Current == pages[2], "prohibition ignored");
        }
        await Go("Вкладка номер четыре", "4", 4);
        var trace = events.Skip(mark).ToArray();
        Assert(trace.Count(e => e.Event == "tab-select") == 6 && trace.Count(e => e.Event == "tab-selected") == 6 &&
            !trace.Any(e => e.Event == "inspect-controls"), "unexpected reads or switches");
    }

    static async Task RestrictedTabs(BrowserWindow browser, BrowserWindow.Page[] pages)
    {
        var settings = host.Options;
        var current = host.Workspace.Identify(browser.Handle)!;
        async Task Blocked(bool offered)
        {
            int before = events.Count;
            string result = await WidgetRequest("Мне нужна соседняя вторая вкладка", q => TabPlan(q, "2", offered: offered));
            Assert(browser.Current == pages[3] && host.Workspace.Identify(browser.Handle) == current &&
                !events.Skip(before).Any(e => e.Event == "tab-select") &&
                !result.Contains("Проверено") && !result.Contains("Saffron"), "protected tab " + result);
        }
        foreach (var rule in new Exclusion[]
        {
            new(ExclusionType.Tab, pages[1].Id), new(ExclusionType.Site, "b.test"),
            new(ExclusionType.Tab, pages[3].Id), new(ExclusionType.Window, current.Surface.Window),
            new(ExclusionType.Application, current.Surface.App)
        })
        {
            host.Configure(settings with { Exclusions = [rule] });
            await Blocked(rule.Value == pages[1].Id || rule.Value == "b.test");
        }
        host.Configure(settings with { Tools = [Tool.Automation, Tool.Input] });
        await Blocked(false);
        host.Configure(settings);
        await pages[1].Web.ExecuteScriptAsync("""
            const nested = document.createElement('iframe');
            nested.src = 'https://child.test/Hidden';
            document.body.appendChild(nested);
            """);
        await Until(() => pages[1].Frames.Contains("child.test"), "subframe in hidden tab");
        host.Configure(settings with { Exclusions = [new(ExclusionType.Site, "child.test")] });
        await Blocked(true);
        host.Configure(settings);
        Console.WriteLine("Tab and site rules, active exclusions and permissions PASS");
    }

    static async Task ChangingTabs(BrowserWindow browser, BrowserWindow.Page[] pages)
    {
        var start = pages[3];
        var target = pages[1];
        const string goal = "Открой вторую вкладку";
        var before = browser.TabRevision;
        var result = await WidgetRequest(goal, q => TabPlan(q, "2", true), true, async () =>
        {
            browser.Navigate(target, new("https://b.test/Saffron?revision=2"));
            await Until(() => !target.Busy && target.Success && browser.TabRevision != before, "hidden page changed");
        });
        Assert(browser.Current == start && result == Desktop.Changed, "hidden page navigation accepted " + result);
        void Stop(string stage)
        {
            if (stage == "tab-select") host.Command(LocalCommand.Stop);
        }
        host.Trace += Stop;
        try { result = await WidgetRequest(goal, q => TabPlan(q, "2")); }
        finally { host.Trace -= Stop; }
        Assert(result.StartsWith("Остановлено") && browser.Current == start, "stop before tab selection " + result);

        using (var release = new ManualResetEventSlim())
        using (var provider = new ScriptedPlanner(q =>
        {
            Assert(release.Wait(5000), "tab decision delay");
            return TabPlan(q, "2");
        }))
        {
            host.Submit(goal);
            await Until(() => provider.Requests.Count == 1, "pending tab plan");
            await SelectManually(browser, pages[0]);
            await SelectManually(browser, start);
            release.Set();
            await Until(() => !host.Control.Running, "late response after manual selection");
            Assert(browser.Current == start && host.LastMessage == Desktop.Changed, "late switch");
            provider.Verify(1);
        }
        using (var model = new ScriptedPlanner(q => TabPlan(q, "2")))
        {
            host.Submit(goal);
            await Until(() => browser.Current == target && !browser.Ready, "switch in progress");
            Assert(host.Workspace.Identify(browser.Handle) == null, "transition has a readable page");
            await SelectManually(browser, start);
            await Until(() => !host.Control.Running, "interrupted verification");
            Assert(host.LastMessage == Report.Unknown.Text && browser.Current == start, "user selection overwritten");
            model.Verify(1);
        }
        result = await WidgetRequest(goal, q => TabPlan(q, "2", true), true, async () =>
        {
            await LocalPage(browser, "https://d.test/Jasmine");
            await SelectManually(browser, start);
        });
        Assert(browser.Count == 5 && browser.Current == start && result == Desktop.Changed,
            "changed tab count accepted " + result);

        var rule = new Exclusion(ExclusionType.Tab, target.Id);
        try
        {
            result = await WidgetRequest(goal, q => TabPlan(q, "2", true), true, () =>
            {
                host.Protection.Ignore(rule);
                return Task.CompletedTask;
            });
            Assert(browser.Current == start && !result.Contains("Проверено"), "excluded after review " + result);
        }
        finally { host.Protection.Restore(rule); }

        result = await WidgetRequest(goal, q => TabPlan(q, "2", true), true, FocusFixture);
        Assert(browser.Current == start && Native.GetForegroundWindow() == handle && !result.Contains("Проверено"),
            "inactive browser switched " + result);
        result = await WidgetRequest(goal, q => TabPlan(q, "2", offered: false));
        Assert(browser.Current == start && !result.Contains("Проверено"), "offered outside the browser " + result);
        await FocusOwned(browser.Handle, Environment.ProcessId);
        Console.WriteLine("Stale tabs, manual interruption and Stop PASS");
    }

    static async Task ReadAfterSwitch(BrowserWindow browser, BrowserWindow.Page[] pages)
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration] });
        const string goal = "Переключи на первую вкладку и назови заголовок";
        Reply Request(PromptSnapshot q)
        {
            Assert(q.CanRead && q.Screen.Length == 0 && !q.HasMedia && !q.Available.Contains("layout") &&
                q.History.Length == 0 && q.LastResult.Contains("вкладка 1"), "premature disclosure after switch");
            return PlanReply(ActionRow("read", "view"));
        }
        Reply Verify(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Orchid") && !q.Screen.Contains("Saffron") && !q.Screen.Contains("Cobalt") &&
                !q.Screen.Contains("Harbor") && !q.Screen.Contains("SENTINEL"), "wrong page after consent");
            return Answer("Заголовок — Orchid.");
        }
        foreach (bool allow in new[] { false, true })
        {
            await SelectManually(browser, pages[3]);
            using var provider = new ScriptedPlanner(q => TabPlan(q, "first", complete: false), Request, Verify);
            host.Submit(goal);
            await Until(() => host.Pending != null || !host.Control.Running, "tab read review");
            Assert(browser.Current == pages[0] && host.Pending?.Items.Single().Effect == Effect.Observe &&
                provider.Requests.Count == 2, "read without approval " + host.LastMessage);
            host.Respond(host.Pending!.Id, allow);
            await Until(() => !host.Control.Running, "tab read after consent");
            if (allow)
            {
                provider.Verify(3);
                Assert(host.LastMessage!.Contains("Orchid"), "failed permitted reading " + host.LastMessage);
            }
            else Assert(provider.Requests.Count == 2, "blocked read reached the provider");
        }
        Console.WriteLine("Separate consent for data from selected tab PASS");
    }
}
