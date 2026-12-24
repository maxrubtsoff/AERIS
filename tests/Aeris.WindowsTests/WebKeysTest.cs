using System.Windows;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task WebKeysTest()
    {
        var browser = await OpenSchedule();
        host.Configure(host.Options with { Transfer = new(Transfer.Explicit) });
        var test = new ScheduleTraversal(browser);
        await test.Complete();
        await test.DenyOrRestrict();
        await test.Interrupt();
        await test.ChangeTarget();
        host.Command(LocalCommand.End);
        Console.WriteLine("Web keys PASS: single, series, goal, decline, cycle, stale proof, transfer, pause, stop, focus, tab, site, disabled");
    }

    sealed class ScheduleTraversal(BrowserWindow browser)
    {
        const string goal = "Перейди стрелками к интервалу 4 на странице.";
        const string single = "Нажми стрелку вправо.";
        readonly List<string> trace = [];

        static Reply Layout(PromptSnapshot prompt) => PlanReply(ActionRow("layout", ""));
        static Func<PromptSnapshot, Reply> Key(string key, string kind = "series", bool available = true) => prompt =>
        {
            Assert(prompt.Screen.Contains("Сетка 2×3") && prompt.Available.Contains("arrow") == available, "arrow scope");
            return PlanReply(ActionRow("arrow", key, kind));
        };
        static Func<PromptSnapshot, Reply> Check(string result) => prompt => PlanReply(ActionRow("check", result));

        async Task Begin(string request = goal, bool expectApproval = true)
        {
            trace.Clear();
            host.Trace -= trace.Add;
            host.Trace += trace.Add;
            host.Submit(request);
            await Until(() => host.Pending != null || !host.Control.Running, "proposed keys");
            Assert((host.Pending != null) == expectApproval, "unexpected review " + host.LastMessage);
            if (!expectApproval) return;
            Assert(host.LastMessage!.Contains("calendar.test") && host.LastMessage.Contains(request) &&
                host.LastMessage.Contains(request == goal ? "← ↑ → ↓" : "→ один раз"), "missing scope " + host.LastMessage);
        }

        static void Respond(bool accept = true) => host.Respond(host.Pending!.Id, accept);

        async Task Verify(int position, int presses, int consents = 1)
        {
            await Until(() => !host.Control.Running || trace.Count(t => t == "consent") > consents, "end of navigation");
            Assert(!host.Control.Running && host.Pending == null, "another approval " + host.LastMessage);
            await Task.Delay(80);
            string text = await browser.Current!.Web.ExecuteScriptAsync("document.getElementById('position').textContent");
            Console.WriteLine($"Schedule {text}, expected {position}, {host.LastMessage} · {string.Join(' ', trace)}");
            Assert(text == $"\"Интервал {position}\"" && trace.Count(t => t == "arrow-pressed") == presses &&
                trace.Count(t => t == "consent") == consents, "keyboard or consent count");
        }

        internal async Task Complete()
        {
            using (var plan = new ScriptedPlanner(Layout, Key("right"), Key("right"), Key("right"), Check("Интервал 4")))
            {
                await Begin();
                Respond();
                await Verify(4, 3);
                Assert(host.LastMessage!.Contains("«Интервал 4»") && host.LastMessage.Contains("— 3"), "missing proof");
                plan.Verify(5);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("right", "once")))
            {
                await Begin(single);
                Respond();
                await Verify(5, 1);
                plan.Verify(2);
            }
        }

        internal async Task DenyOrRestrict()
        {
            using (var plan = new ScriptedPlanner(Layout, Key("left", "once")))
            {
                await Begin(single, expectApproval: false);
                await Verify(5, 0, 0);
                plan.Verify(2);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("left")))
            {
                await Begin();
                Respond(false);
                await Verify(5, 0);
                plan.Verify(2);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("left"), Key("right"), Key("left")))
            {
                await Begin();
                Respond();
                await Verify(5, 2);
                Assert(host.LastMessage!.Contains("тот же шаг"), "repeating");
                plan.Verify(4);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("up"), Check("Расписание")))
            {
                await Begin();
                Respond();
                await Verify(0, 1);
                Assert(host.LastMessage!.Contains("не найдено"), "old proof");
                plan.Verify(3);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("right"), _ => PlanReply(ActionRow("arrow", "up", "series", confirm: true))))
            {
                await Begin();
                Respond();
                await Until(() => trace.Count(e => e == "consent") == 2 || !host.Control.Running, "higher risk");
                Assert(host.Pending != null && host.LastMessage!.Contains("↑ один раз"), "old approval reused");
                Respond(false);
                await Verify(1, 1, 2);
                plan.Verify(3);
            }
            using (var plan = new ScriptedPlanner(Layout, Key("left"), _ => Answer("Готово.")))
            {
                await Begin();
                Respond();
                await Verify(0, 1);
                Assert(host.LastMessage!.Contains("нужна новая"), "unverified success");
                plan.Verify(3);
            }
        }

        internal async Task Interrupt()
        {
            foreach (var mode in new[] { "pause", "hand", "stop" })
            {
                void TakeOver(string label)
                {
                    if (label != "arrow-pressed" || trace.Count(t => t == "arrow-pressed") != 1) return;
                    if (mode == "hand") host.Control.HumanInput();
                    else host.Command(mode == "stop" ? LocalCommand.Stop : LocalCommand.Pause);
                }
                bool stop = mode == "stop";
                int position = mode == "pause" ? 1 : mode == "hand" ? 2 : 3;
                using var plan = stop ? new ScriptedPlanner(Layout, Key("right"))
                    : new ScriptedPlanner(Layout, Key("right"), Check($"Интервал {position}"));
                await Begin();
                host.Trace += TakeOver;
                try
                {
                    Respond();
                    await Until(() => trace.Contains("arrow-pressed") || !host.Control.Running, mode);
                    await Task.Delay(200);
                    Assert(trace.Contains("arrow-pressed") && host.Control.Running == (mode != "stop"), mode + " " + host.LastMessage);
                    if (mode != "stop") host.Command(mode == "pause" ? LocalCommand.Resume : LocalCommand.Grant);
                    if (mode != "stop") await Until(() => !host.Control.Running, mode);
                    await Verify(position, 1);
                    plan.Verify(stop ? 2 : 3);
                }
                finally { host.Trace -= TakeOver; }
            }
        }

        internal async Task ChangeTarget()
        {
            var other = new Window { Width = 260, Height = 110, Top = 60, Left = 60, ShowInTaskbar = false };
            void ActivateOther(string label)
            {
                if (label != "arrow-ready") return;
                other.Show();
                other.Activate();
            }
            using (var plan = new ScriptedPlanner(Layout, Key("down")))
            {
                await Begin();
                host.Trace += ActivateOther;
                try
                {
                    Respond();
                    await Verify(3, 0);
                    Assert(Native.GetForegroundWindow() == other.Hwnd(), "focus loss");
                    plan.Verify(2);
                }
                finally { host.Trace -= ActivateOther; other.Close(); }
            }
            await FocusOwned(browser.Handle, Environment.ProcessId);
            browser.Current!.Web.Focus();
            var original = browser.Current;
            using (var plan = new ScriptedPlanner(Layout, Key("right")))
            {
                await Begin();
                await browser.AddAsync(new("https://calendar.test/"));
                await Until(() => browser.Ready, "other tab");
                Respond();
                await Verify(1, 0);
                plan.Verify(2);
            }
            browser.Select(original);
            await Until(() => browser.Ready, "original tab");
            original.Web.Focus();
            using (var plan = new ScriptedPlanner(Layout, Key("left")))
            {
                await Begin();
                host.Protection.Ignore(new(ExclusionType.Site, "calendar.test"));
                Respond();
                await Verify(3, 0);
                plan.Verify(2);
                host.Protection.End();
            }
            host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration] });
            using (var plan = new ScriptedPlanner(Layout, Key("down", available: false)))
            {
                await Begin(expectApproval: false);
                await Verify(3, 0, 0);
                plan.Verify(2);
            }
        }
    }
}
