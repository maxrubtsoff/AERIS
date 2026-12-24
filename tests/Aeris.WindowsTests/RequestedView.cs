using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task RequestedView()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration],
            Cloud = new(), Transfer = new(Transfer.Warn, 150, 100), Exclusions = [] });
        host.Activate();
        const string goal = "Какой диапазон самый короткий?";
        const string select = "Мне подойдёт самая короткая волна.";
        static Reply Look(PromptSnapshot q)
        {
            Assert(q.Screen.Length == 0 && q.Choices.Length == 0 && q.Available.Contains("look"), "screen leaked before consent");
            return PlanReply(ActionRow("look", ""));
        }
        static string Shortest(PromptSnapshot q)
        {
            var labels = Regex.Matches(q.Screen, @"Band [A-Z]\d+ \| (\d+) nm");
            Assert(labels.Count == 3, "missing chart " + q.Screen);
            return labels.MinBy(item => int.Parse(item.Groups[1].Value))!.Value;
        }
        static Reply Choose(PromptSnapshot q) => Execute("select", Shortest(q))(q);
        static Task Done() => Until(() => !host.Control.Running, "end of requested view");
        static async Task<Guid> Ask(string request)
        {
            host.Submit(request);
            await Until(() => host.Pending != null || !host.Control.Running, "consent for requested view");
            Assert(host.Pending is { Risk: Risk.Significant } && host.LastMessage!.Contains("посмотреть активное окно") &&
                host.LastMessage.Contains(request), "missing read approval " + host.LastMessage);
            return host.Pending!.Id;
        }
        await Scene(0x8069, 0, "laboratory 0");
        var expected = JournalLines()[^2].Split(' ');
        string label = $"Band {expected[1]} | {expected[2]} nm";
        int start = JournalLines().Length;

        // A later tool absent from this turn must invalidate the entire proposal
        // before any selection, focus change or partial side effect.
        using (var plan = new ScriptedPlanner(q =>
        {
            Assert(q.Screen.Contains(label) && !q.Available.Contains("attachment"), "wrong tool scope");
            return PlanReply(ActionRow("select", label),
                new { action = "attachment", target = "Файл", value = "Текст", fileName = "Лист.txt",
                    risk = "high", confirm = true, reversible = false, others = true, reason = "Передача" });
        }))
        {
            host.Submit("В этом окне выбери самую короткую волну.");
            await Done();
            plan.Verify(1);
            Assert(JournalLines().Length == start && host.LastMessage == Desktop.NoTools,
                "executed a partial plan before checking tools " + host.LastMessage);
        }
        using (var plan = new ScriptedPlanner(q =>
        {
            Assert(q.Available.Contains("write"), "test needs an available write tool");
            return PlanReply(ActionRow("select", label), ActionRow("write", "Файл", "Подмена"));
        }))
        {
            host.Submit("В этом окне выбери самую короткую волну.");
            await Done();
            plan.Verify(1);
            Assert(JournalLines().Length == start && host.LastMessage!.Contains("рамки просьбы"),
                "executed a partial plan before checking scope " + host.LastMessage);
        }
        using (var plan = new ScriptedPlanner(_ => PlanReply(ActionRow("select", label),
            new { action = "on", target = "Подписи", amount = 40, risk = "low", confirm = false,
                reversible = true, others = false, reason = "Отображение" })))
        {
            host.Submit("В этом окне выбери самую короткую волну.");
            await Done();
            plan.Verify(1);
            Assert(JournalLines().Length == start && host.LastMessage!.Contains("проверить план"),
                "executed a selection before parsing all arguments " + host.LastMessage);
        }
        using (var plan = new ScriptedPlanner(Look))
        {
            host.Submit("Какой диапазон самый короткий? Не смотри на экран.");
            await Done();
            plan.Verify(1);
        }
        foreach (var mode in new[] { "decline", "stop", "exclude" })
        {
            using var plan = new ScriptedPlanner(Look);
            var id = await Ask(goal);
            if (mode == "stop") host.Command(LocalCommand.Stop);
            if (mode == "exclude") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
            host.Respond(id, mode != "decline");
            await Done();
            host.Respond(id, true);
            host.Protection.End();
            plan.Verify(1);
        }
        using (var plan = new ScriptedPlanner(Look, q => Answer(Shortest(q))))
        {
            host.Respond(await Ask(goal), true);
            await Done();
            Assert(host.LastMessage == label && host.Panel.ReplyOrigin.Text.Contains("в запросе одно окно"),
                "wrong reading " + host.LastMessage);
            plan.Verify(2);
        }
        using (var plan = new ScriptedPlanner(Look, Choose))
        {
            host.Respond(await Ask(goal), true);
            await Done();
            Assert(host.LastMessage!.Contains("рамки просьбы"), "read allowed selection");
            plan.Verify(2);
        }
        using (var plan = new ScriptedPlanner(Look, q =>
        {
            Assert(!q.Available.Contains("window"), "read grant exposed tools outside the window");
            return ArrangePlan("minimize");
        }))
        {
            host.Respond(await Ask(select), true);
            await Done();
            Assert(!Native.IsIconic(handle) && host.LastMessage!.Contains("Согласие на просмотр"), "read grant allowed relocation");
            plan.Verify(2);
        }
        foreach (bool allow in new[] { false, true })
        {
            using var plan = new ScriptedPlanner(Look, Choose);
            var original = await Ask(select);
            host.Respond(original, true);
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != original, "selection consent");
            Assert(host.Pending != null && host.LastMessage!.Contains(label) && JournalLines().Length == start,
                "selection without fresh approval " + host.LastMessage);
            host.Respond(host.Pending!.Id, allow);
            await Done();
            plan.Verify(2);
        }
        Assert(JournalLines().Skip(start).SequenceEqual(["band " + label]), "unapproved or wrong selection");
        using (var plan = new ScriptedPlanner(Look))
        {
            var id = await Ask(goal);
            await Scene(0x8069, 1, "laboratory 1");
            host.Respond(id, true);
            await Done();
            plan.Verify(1);
        }
        host.Command(LocalCommand.End);
        Console.WriteLine("Requested view PASS: new phrasing, separate consent, right target, decline, stop, exclusion, no-screen request, changed title");
        await DeferredInspection();
    }

    static async Task DeferredInspection()
    {
        host.Activate();
        foreach (var mode in new[] { "title", "move", "exclude", "stop", "unchanged" })
        {
            await Scene(0x8069, 0, "laboratory 0");
            var oracle = JournalLines()[^2].Split(' ');
            string label = $"Band {oracle[1]} | {oracle[2]} nm";
            var decision = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            var received = new TaskCompletionSource<PromptSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0, mark = events.Count, previous = JournalLines().Length;
            host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
            {
                Interlocked.Increment(ref calls);
                received.TrySetResult(PromptSnapshot.Read(request));
                return decision.Task;
            });
            host.SimulatedOnline = () => true;
            host.Submit("Выбери " + label);
            var prompt = await received.Task.WaitAsync(TimeSpan.FromSeconds(4));
            int Count(string name) => events.Skip(mark).Count(e => e.Event == name);
            Assert(Count("inspect-controls") == 0 && prompt.Screen.Length == 0, "early screen " + mode);
            if (mode == "title")
            {
                PostMessageW(handle, 0x806a, 0, 0);
                await Until(() => Last == "new caption", "new caption");
            }
            if (mode == "move")
            {
                Assert(Native.GetWindowRect(handle, out var area) &&
                    Native.SetWindowPos(handle, 0, area.Left, area.Top + 35, 0, 0, 0x15), "move test window");
            }
            if (mode == "exclude") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
            if (mode == "stop") host.Command(LocalCommand.Stop);
            decision.SetResult(NamedControl(prompt, "select", label));
            await Until(() => !host.Control.Running, "deferred result " + mode);
            if (mode == "stop") await Task.Delay(150);
            int expected = mode == "unchanged" ? 1 : 0;
            var entries = JournalLines().Skip(previous).Where(line => line.StartsWith("band ")).ToArray();
            Assert(calls == 1 && Count("inspect-controls") == expected && Count("dispatch") == expected &&
                entries.Length == expected && (expected == 0 || entries.Single() == "band " + label),
                $"deferred {mode} actions {entries.Length} calls {calls} · {host.LastMessage}");
            host.SimulatedProvider = null;
            host.SimulatedOnline = null;
            host.Protection.End();
        }
        host.Command(LocalCommand.End);
        Console.WriteLine("Deferred inspection PASS: no contents before decision, title, bounds, exclusion, Stop, one named selection");
    }
}
