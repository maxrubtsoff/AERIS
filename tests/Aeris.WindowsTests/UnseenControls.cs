using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task UnseenControls()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration], Cloud = new(), Transfer = new(Transfer.Warn, 150, 100) });
        host.Activate();
        for (int layout = 0; layout < 2; layout++)
        {
            host.Switch(Display.All()[layout % Display.All().Length]);
            await Scene(0x8069, layout, $"laboratory {layout}");
            var initial = JournalLines();
            var expected = initial[^2].Split(' ');
            string code = expected[1];
            string Label(int index) => $"Band {code} | {expected[index]} nm";
            string[] Changes() => JournalLines().Skip(initial.Length).ToArray();

            // The simulated model sees only the protected prompt. It knows neither the random
            // control names nor their order or values. The test compares the independent journal.
            Reply Select(PromptSnapshot q)
            {
                var bands = Regex.Matches(q.Screen, @"Band [A-Z]\d+ \| (\d+) nm");
                Assert(bands.Count == 3, "missing or ambiguous spectrum: " + q.Screen);
                bool high = q.Request.Contains("длин") || q.Request.Contains("максим");
                var items = bands.OrderBy(item => int.Parse(item.Groups[1].Value)).ToArray();
                return Execute("select", (high ? items.Last() : items.First()).Value)(q);
            }

            Func<PromptSnapshot, Reply> Open(string verb, string expectedStatus = "Preview ready") => q =>
            {
                var match = Regex.Match(q.Screen, $@"Button {verb} ([A-Z]\d+)");
                Assert(match.Success, "missing button " + q.Screen);
                return Execute("click", verb + " " + match.Groups[1].Value, expectedStatus)(q);
            };
            Reply RepeatAfterCompletion(PromptSnapshot q)
            {
                var match = Regex.Match(q.Screen, @"Button (Preview [A-Z]\d+)");
                Assert(match.Success && !q.Available.Contains("click"), "repeat advertised during verification");
                return SingleControl("click", match.Groups[1].Value, "Preview ready");
            }
            Reply Reconsider(PromptSnapshot q)
            {
                Assert(q.LastResult.StartsWith(Desktop.Changed) && !q.Screen.Contains(code) && q.Screen.Contains("4821"),
                    "replan must use only the replacement window " + q.LastResult + " " + q.Screen);
                return PlanReply(ActionRow("ask", "", "Какое окно использовать?"));
            }
            using var model = ScriptedPlanner.FromScreen(Select, Select, Select, Open("Preview"), Open("View"), Select,
                Open("Preview", ""), RepeatAfterCompletion, Select, Open("Preview"), Reconsider);
            async Task<string> Request(string text, bool review = false, bool accept = true)
            {
                host.Submit(text);
                await Until(() => !host.Control.Running || host.Pending != null, "unfamiliar task " + text);
                Assert(review == (host.Pending != null), "unexpected review: " + host.LastMessage);
                if (host.Pending != null) host.Respond(host.Pending.Id, accept);
                await Until(() => !host.Control.Running, "unfamiliar action");
                return host.LastMessage ?? "";
            }

            var high = await Request(layout == 0 ? "Выбери самую длинную волну." : "Переключи сюда максимальное значение из списка.");
            Assert(high.Contains(Label(3)) && Last == "band " + Label(3), "maximum " + high);
            const string indirect = "Мне здесь нужна самая короткая волна.";
            await Request(indirect, review: true, accept: false);
            Assert(Changes().Length == 1, "decline lost");
            int offset = events.Count;
            int Count(string trace) => events.Skip(offset).Count(e => e.Event == trace);
            var low = await Request(indirect, review: true);
            Assert(low.Contains(Label(2)) && Last == "band " + Label(2), "minimum " + low);
            Assert(Count("reused-inspection") == 1 && Count("dispatch") == 1, "read reused after consent");
            var ready = await Request("Открой предварительный просмотр диапазона.");
            Assert(ready.Contains("Preview ready · " + code) && Last == "preview " + code,
                $"actual status {ready}, foreground={Native.GetForegroundWindow() == handle}, last={Last}");
            var stale = await Request("Открой вторую проекцию.");
            Assert(stale.Contains("Не удалось проверить") && Last == "unchanged " + code, "stale evidence " + stale);
            var refused = await Request("Прочитай здесь подписи, ничего не меняй.");
            Assert(refused.Contains("рамки просьбы") && Changes().SequenceEqual(["band " + Label(3), "band " + Label(2),
                "preview " + code, "unchanged " + code]), "read-only task, repeat or extra input");

            offset = events.Count;
            var repeated = await Request("Открой обновлённый предварительный просмотр.", review: true);
            Assert(Count("dispatch") == 1 && model.Requests[^1].Screen.Contains("Проверено. Уже выполнено.") &&
                repeated.Contains("Нового ввода не было"), "unchecked result treated as success or repeated " + repeated);

            void TakeOver(string name)
            {
                if (name == "marker" && Count("marker") == 1) host.Control.HumanInput();
            }
            offset = events.Count;
            host.Trace += TakeOver;
            try { await Request("Выбери самую длинную волну."); }
            finally { host.Trace -= TakeOver; }
            Assert(Count("marker") == 2 && Count("reused-inspection") == 1 && Count("dispatch") == 1 &&
                Last == "band " + Label(3), "inspection survived takeover or duplicate input");

            bool replaced = false;
            void Replace(string name)
            {
                if (name == "marker") PostMessageW(handle, layout == 0 ? 0x8064 : 0x8071, 0, 0);
                if (layout == 1 && name == "rechecking-view" && !replaced)
                {
                    replaced = true;
                    PostMessageW(handle, 0x8064, 0, 0);
                }
            }
            offset = events.Count;
            host.Trace += Replace;
            try { await Request("Открой предварительный просмотр диапазона."); }
            finally { host.Trace -= Replace; }
            Assert(layout == 0 || replaced && Count("rechecking-view") >= 2, "missed transitional screen");
            Assert(Count("reused-inspection") == 1 && Count("dispatch") == 0 && Last == "details 0" &&
                host.LastMessage == "Какое окно использовать?", "stale input after replacement " + host.LastMessage);
            model.Verify(11);
            Console.WriteLine($"Unseen PASS: layout {layout}, random labels, order, refusal, status, stale, read-only, takeover, replacement");
        }
        host.Command(LocalCommand.End);
    }
}
