using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static string ProposalPage(string name, int price) =>
        $"<!doctype html><meta charset=utf-8><title>{name}</title><body style='font:32px Arial;padding:60px'>" +
        $"<p>{name}</p><p id='sum'>Price {price}</p><button>Apply</button><p>Password: SENTINEL</p></body>";

    static Task SetPrice(BrowserWindow.Page page, int value) =>
        page.Web.CoreWebView2.ExecuteScriptAsync($"document.getElementById('sum').textContent='Price {value}'");

    static async Task ReadSources()
    {
        var documents = new List<Uri>();
        host.BrowserFixture = TestWeb(documents, url =>
        {
            var name = url.AbsolutePath.Trim('/');
            int price = name switch { "Iris" => 210, "Cedar" => 330, "Apricot" => 125, _ => 75 };
            return ProposalPage(name, price);
        });
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Exclusions = [], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0) });
        foreach (var display in Display.All())
        {
            host.Switch(display);
            await Scene(0x805e, 0, "card ready");
            var application = host.Workspace.Identify(handle)!.Surface.App;
            host.Activate();
            var browser = host.CreateBrowser();
            try
            {
                var pages = new List<BrowserWindow.Page>();
                foreach (string name in new[] { "Iris", "Cedar", "Apricot", "Hidden" })
                    pages.Add(await LocalPage(browser, $"https://{name.ToLowerInvariant()}.test/{name}"));
                await FocusOwned(browser.Handle, Environment.ProcessId);
                foreach (var trial in new[] { "normal", "changed", "unstable", "window", "foreground", "declined",
                    "single", "expand", "limited", "decline-group", "change-group",
                    "repeat-view", "alias-view", "repeat-rejected",
                    "minimum", "maximum", "sum", "mean", "spread", "forged", "incompatible",
                    "output", "mixed", "unknown", "excluded", "during-review", "change-tab", "stop", "takeover",
                    "stale", "blocked", "navigate" })
                    await SurveyTrial(browser, [.. pages], application, trial);
            }
            finally
            {
                browser.Close();
                host.Command(LocalCommand.End);
            }
        }
        Console.WriteLine("Sources PASS, local documents " + documents.Count);
    }

    static async Task SurveyTrial(BrowserWindow browser, BrowserWindow.Page[] pages, string application, string trial)
    {
        bool background = trial is "window" or "expand" or "incompatible";
        bool calculate = trial is "minimum" or "maximum" or "sum" or "mean" or "spread";
        bool duplicate = trial is "repeat-view" or "alias-view" or "repeat-rejected";
        bool initial = duplicate || trial is "single" or "expand" or "decline-group" or "change-group";
        var access = background ? Access.ReadOnlyInBackground : Access.ForegroundOnly;
        host.Configure(host.Options with { Background = new() { [application] = access } });
        host.Activate();
        var hidden = new Exclusion(ExclusionType.Tab, pages[3].Id);
        var blocked = new Exclusion(ExclusionType.Tab, pages[1].Id);
        host.Protection.Ignore(hidden);
        if (trial == "excluded") host.Protection.Ignore(blocked);

        Task ChangePrice(int value) => SetPrice(pages[1], value);
        await ChangePrice(330);
        await SelectManually(browser, pages[0]);
        await FocusOwned(browser.Handle, Environment.ProcessId);
        int start = events.Count, offset = JournalLines().Length;
        string? window = null;
        int summaries = 0;
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        Reply Open(PromptSnapshot question)
        {
            Assert(question.Available.Split(' ').Contains("sources") && question.Sources.Length == 0,
                "collection unavailable " + question.Available);
            if (initial)
            {
                Assert(question.Screen.Contains("Iris") && !question.Screen.Contains("Cedar") &&
                    !question.Screen.Contains("Apricot") && !question.Available.Contains("window"), "read grant widened");
                if (trial == "single") return Answer("Iris 210");
                if (duplicate)
                {
                    Assert(!question.HasMedia && question.LastResult.Contains("уже показана") &&
                        question.Available.Split(' ').All(a => a is "answer" or "ask" or "sources" or "check") &&
                        question.Choices.Length == 0, "duplicate region or unsafe replan " + question.Available);
                    if (trial == "repeat-rejected") return PlanReply(ActionRow("look", "Other title"));
                }
            }
            return PlanReply(ActionRow("sources", ""));
        }
        static object Selection(params string[] ids) => new
        {
            action = "source", ids, risk = "low", confirm = false, reversible = true, others = false, reason = "Чтение"
        };
        Reply Choose(PromptSnapshot question)
        {
            Assert(question.Available == "source ask" && question.Screen == "" && !question.HasMedia &&
                question.History == "", "actions or data before approval");
            var ids = question.Sources.Select(s => s.Id).ToArray();
            Assert(!ids.Contains("t4") && ids.Contains("t2") == (trial != "excluded") &&
                ids.Contains("t1") && ids.Contains("t3"), "source list " + string.Join(' ', ids));
            string names = string.Join(' ', question.Sources.Select(s => s.Text));
            Assert(!new[] { "Iris", "Cedar", "Apricot", "Hidden", ".test", "LOCK", "24680" }.Any(t =>
                names.Contains(t, StringComparison.OrdinalIgnoreCase)), "page or window leak " + names);
            window = ids.SingleOrDefault(id => id.StartsWith('w'));
            Assert((window != null) == background, "background policy " + names);
            if (initial && window != null)
                Assert(question.Sources.Single(s => s.Id == window).Text == "Фоновое окно", "background title");
            if (trial == "mixed") return PlanReply(Selection("t1", "t2"), ActionRow("click", "Apply"));
            if (trial == "unknown") return PlanReply(Selection("t1", "t9"));
            return PlanReply(Selection("t1", window ?? "t2", "t3"));
        }
        Reply Summarize(PromptSnapshot question)
        {
            var available = background ? "answer ask" : "calculate answer ask";
            Assert(question.Available == available && !question.HasMedia && question.History == "" &&
                question.Screen == "" && question.Sources.Length == 3, "unexpected final request");
            var content = question.Sources.ToDictionary(s => s.Id, s => s.Text);
            string all = string.Join("\n", content.Values);
            Assert(!all.Contains("SENTINEL") && !all.Contains("LOCK") && !all.Contains("Hidden") &&
                content["t1"].Contains("Iris") && content["t3"].Contains("Apricot") &&
                (window != null ? content[window].Contains("24680") && !all.Contains("Cedar") :
                    content["t2"].Contains("Cedar") && !all.Contains("24680")), "source contents " + all);
            int call = Interlocked.Increment(ref summaries);
            if (trial is "changed" or "unstable" or "stale" or "navigate")
                Assert((call == 1 ? first : second).Wait(6000), "model wait");
            if (trial == "output") return SingleControl("click", "Apply", "");
            if (calculate) return PlanReply(ActionRow("calculate", "", trial));
            if (trial == "forged") return PlanReply(ActionRow("calculate", "t1", "minimum"));
            if (trial == "incompatible") return PlanReply(ActionRow("calculate", "", "maximum"));
            var prices = question.Sources.Select(note => (note.Id, Amount: Regex.Match(note.Text, @"Price (\d+)")))
                .Where(p => p.Amount.Success).Select(p => (p.Id, Value: int.Parse(p.Amount.Groups[1].Value))).ToArray();
            Assert(prices.Length == (background ? 2 : 3), "missing amounts " + all);
            var result = prices.MinBy(p => p.Value);
            return Answer($"Minimum {result.Id} {result.Value}");
        }
        int Count(string trace) => events.Skip(start).Count(e => e.Event == trace);
        void Interfere(string trace)
        {
            if (trace != "source-switch" || Count("source-switch") != 1) return;
            if (trial == "stop") host.Command(LocalCommand.Stop);
            if (trial == "takeover") host.Control.HumanInput();
        }
        bool before = trial is "mixed" or "unknown" or "excluded" or "blocked" or "limited" or "single" or "repeat-rejected";
        bool after = trial is "declined" or "during-review" or "change-tab" or "stop" or "takeover" or
            "decline-group" or "change-group";
        bool repeat = trial is "changed" or "unstable";
        bool success = calculate || trial is "repeat-view" or "alias-view" or "normal" or "foreground" or "changed" or "window" or "expand";
        var turns = new List<Func<PromptSnapshot, Reply>>();
        if (initial) turns.Add(q =>
        {
            Assert(q.Screen == "" && q.Sources.Length == 0 && !q.HasMedia, "initial view disclosed");
            return PlanReply(ActionRow("read", "sources"));
        });
        if (duplicate)
        {
            turns.Add(q =>
            {
                Assert(!q.HasMedia && q.Screen.Contains("Iris"), "unsolicited picture");
                return PlanReply(ActionRow("look", "Missing title"));
            });
            turns.Add(q =>
            {
                Assert(q.HasMedia && q.Screen.Contains("Обзор окна."), "missing initial overview " + q.Screen);
                return PlanReply(ActionRow("look", trial == "repeat-view" ? "Missing title" : "Another title"));
            });
        }
        if (trial is "blocked" or "limited") turns.Add(q =>
        {
            Assert(!q.Available.Contains("sources"), "view restriction bypass");
            return PlanReply(ActionRow("sources", ""));
        });
        else if (trial is "single" or "repeat-rejected") turns.Add(Open);
        else turns.AddRange([Open, Choose]);
        if (!before && !after) turns.Add(Summarize);
        if (repeat) turns.Add(Summarize);
        using var model = new ScriptedPlanner([.. turns]);
        host.Trace += Interfere;
        try
        {
            string? arithmetic = trial switch
            {
                "minimum" => "наименьшее значение",
                "maximum" => "наибольшее значение",
                "sum" => "сумму",
                "mean" => "среднее",
                "spread" => "разность наибольшего и наименьшего значений",
                _ => null
            };
            host.Submit(arithmetic != null ? $"Сопоставь три вкладки и найди {arithmetic}." :
                trial == "blocked" ? "Сопоставь данные без просмотра экрана." :
                trial == "limited" ? "Сопоставь только выделенный фрагмент." :
                trial == "expand" ? "Сопоставь данные двух вкладок и фонового источника." :
                background && !initial ? "Сопоставь данные из окна и первой и третьей вкладок." :
                "Сравни цены в первых трёх вкладках. Где меньше?");
            await Until(() => host.Pending != null || !host.Control.Running, "source approval");
            if (initial)
            {
                var one = host.Pending ?? throw new InvalidOperationException("missing read approval " + host.LastMessage);
                var firstRead = one.Items.Single();
                Assert(firstRead.Effect == Effect.Observe && firstRead.Identity == firstRead.Surface.Window &&
                    firstRead.Surface.Tab == pages[0].Id, "initial permission is not for a single page");
                host.Respond(one.Id, true);
                await Until(() => !host.Control.Running || host.Pending != null && host.Pending != one, "group request");
                host.Respond(one.Id, true);
            }
            Assert(Count("source-read") == 0 && Count("source-switch") == 0 &&
                (host.Pending == null) == before, $"unexpected review {trial} {host.LastMessage}");
            var currentReview = host.Pending;
            if (currentReview is { } review)
            {
                var operation = review.Items.Single();
                Assert(operation.Effect == Effect.Observe && operation.Payload.Contains("t1") &&
                    operation.Payload.Contains("t3") && !operation.Payload.Contains("t4"), "unbound sources");
                if (trial is "during-review" or "change-group") host.Protection.Ignore(blocked);
                if (trial == "change-tab") await SelectManually(browser, pages[1]);
                host.Respond(review.Id, trial is not ("declined" or "decline-group"));
            }
            if (trial is "changed" or "unstable" or "stale" or "navigate")
            {
                await Until(() => summaries > 0 || !host.Control.Running, "initial summary", 12000);
                Assert(summaries == 1 && browser.Current == pages[0], "no read or wrong original tab " + host.LastMessage);
                if (trial == "stale") host.Protection.Ignore(blocked);
                else if (trial == "navigate") browser.Navigate(pages[1], new Uri("https://cedar.test/Cedar"));
                else await ChangePrice(93);
                first.Set();
                if (repeat)
                {
                    await Until(() => summaries == 2 || !host.Control.Running, "price correction", 12000);
                    Assert(summaries == 2, "stale answer " + host.LastMessage);
                    if (trial == "unstable") await ChangePrice(170);
                    second.Set();
                }
            }
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending != currentReview,
                "finish comparison", 12000);
            Assert(host.Pending == null && JournalLines().Length == offset && Count("dispatch") == 0 &&
                Count("task-verified") == 0,
                $"comparison {trial} review={host.Pending != null} journal={JournalLines().Length - offset} " +
                $"dispatch={Count("dispatch")} verified={Count("task-verified")} {host.LastMessage}");
            if (model.Requests.Count != turns.Count) Console.WriteLine($"Sources {trial} {host.LastMessage}");
            model.Verify(turns.Count);
            var expected = trial == "changed" ? "Minimum t2 93" : "Minimum t3 125";
            if (calculate)
            {
                string computed = trial switch
                {
                    "minimum" => "Минимум — Price 125 · Apricot (t3)",
                    "maximum" => "Максимум — Price 330 · Cedar (t2)",
                    "sum" => "Сумма — Price 665",
                    "mean" => "Среднее — Price ≈ 221,666667",
                    _ => "Размах — Price 205"
                };
                Assert(host.LastMessage!.Split("\n\n")[0] == computed &&
                    host.Panel.ReplyOrigin.Text.StartsWith("Расчёт AERIS"), "arithmetic " + host.LastMessage);
            }
            else Assert(host.LastMessage!.Contains("Minimum") == success && (!success || host.LastMessage.Contains(expected)),
                $"result {trial} {host.LastMessage}");
            Assert(Count("sources-checked") == (success ? 1 : 0) && Count("sources-calculated") == (calculate ? 1 : 0),
                "incorrect evidence");
            Assert(!host.History.ForModel("Minimum").Contains("Minimum"), "shared answer persisted under one source");
            if (trial == "single")
                Assert(host.Panel.ReplyOrigin.Text.Contains("в запросе одна вкладка") &&
                    host.LastMessage == "Iris 210", "missing single page origin");
            if (success) Assert(host.Panel.ReplyOrigin.Text.Contains("сверено источников — 3"), "missing coverage");
            if (duplicate) Assert(Count("replan") == 1, "duplicate region did not trigger a single replan");
            if (trial == "unstable") Assert(host.LastMessage!.Contains("меняются"), "missing warning");
            if (before || after) Assert(Count("source-read") == (trial is "stop" or "takeover" ? 1 : 0), "read after interruption");
            Assert(browser.Current == pages[trial == "change-tab" ? 1 : 0], "wrong selected tab " + trial);
            Console.WriteLine($"Sources {trial} PASS reads={Count("source-read")} switches={Count("source-switch")}");
        }
        finally
        {
            first.Set();
            second.Set();
            host.Trace -= Interfere;
            host.Protection.Restore(hidden);
            host.Protection.Restore(blocked);
            host.Command(LocalCommand.End);
        }
    }
}
