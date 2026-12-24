using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task CompareChoices()
    {
        foreach (var mode in new[] { "lowest", "highest", "direct", "corrected", "again", "reverse",
            "bypass", "omitted", "stale", "stop", "list", "list-wrong" }) await CompareChoice(mode);
    }

    static async Task CompareChoice(string mode)
    {
        bool list = mode is "list" or "list-wrong";
        if (list) await Scene(0x8069, 0, "laboratory 0", 243);
        else await Scene(0x8071, 142, "itinerary 142");
        int start = events.Count, offset = JournalLines().Length;
        string order = mode is "highest" or "list" or "list-wrong" ? "maximum" : mode == "direct" ? "direct" : "minimum";
        bool retry = mode is "corrected" or "again" or "reverse" or "bypass" or "omitted" or "list-wrong";
        string action = list ? "select" : "click";
        string expected = list ? "" : "Участок 2 из 4";
        string? target = null;
        static int Value(string label) => int.Parse(label.Split(' ')[^2]);
        Reply Choose(PromptSnapshot q, bool second)
        {
            var choices = q.Choices.Where(c => c.Action == action).OrderBy(c => Value(c.Target)).ToArray();
            Assert(choices.Length == (list ? 2 : 3), "missing numeric choices");
            Assert(choices[0].Rank == "minimum" && choices[^1].Rank == "maximum", "wrong numeric bounds");
            if (second) Assert(q.LastResult.Contains("числовому условию"), "no feedback after arithmetic error");
            string criterion = second ? mode switch
            {
                "reverse" => "maximum", "bypass" => "direct", _ => order
            } : order;
            int index = criterion switch { "maximum" => choices.Length - 1, "direct" => 1, _ => 0 };
            if (retry && (!second || mode is "again" or "list-wrong")) index = list ? 0 : 1;
            target = choices[index].Target;
            if (second && mode == "omitted") return SingleControl(action, target, expected);
            return PlanReply(new { action, target, order = criterion, expect = expected, complete = true, risk = "low",
                confirm = mode is "stale" or "stop", reversible = true, others = false, reason = "Просмотр" });
        }
        using var provider = retry ? new ScriptedPlanner(q => Choose(q, false), q => Choose(q, true))
            : new ScriptedPlanner(q => Choose(q, false));
        host.Submit(list ? "В этом окне выбери запись с наибольшей длиной волны." : mode switch
        {
            "direct" => "В этом окне открой второй по длительности вариант.",
            "highest" => "Здесь открой самый долгий вариант.",
            _ => "В этом окне открой вариант с минимальным временем."
        });
        await Until(() => !host.Control.Running || host.Pending != null, "numerical decision");
        if (mode is "stale" or "stop")
        {
            var pending = host.Pending ?? throw new Exception("missing consent " + host.LastMessage);
            if (mode == "stop") host.Command(LocalCommand.Stop);
            else
            {
                PostMessageW(handle, 0x8072, 0, 0);
                await Until(() => Last == "timetable changed", "changed options");
            }
            host.Respond(pending.Id, true);
        }
        await Until(() => !host.Control.Running, "choice " + mode);
        provider.Verify(retry ? 2 : 1);
        var log = JournalLines().Skip(offset).Where(l => l != "timetable changed").ToArray();
        bool success = mode is "lowest" or "highest" or "direct" or "corrected" or "list";
        Assert(log.Length == (success ? 1 : 0) && events.Skip(start).Count(e => e.Event == "dispatch") == log.Length &&
            events.Skip(start).Any(e => e.Event == "task-verified") == success, mode + ": " + host.LastMessage);
        if (success)
        {
            if (list) Assert(log[0] == "band " + target, "wrong list selection");
            else
            {
                var parts = log[0].Split(' ');
                Assert(parts[0] == "route" && int.Parse(parts[2]) == Value(target!), "wrong operation");
                Assert(order switch
                {
                    "maximum" => parts[2] == parts[4],
                    "minimum" => parts[2] == parts[3],
                    _ => parts[2] != parts[4] && parts[2] != parts[3]
                }, "journal disagrees with criterion");
            }
        }
        host.Command(LocalCommand.End);
        Console.WriteLine("Numerical choice " + mode + " PASS");
    }
}
