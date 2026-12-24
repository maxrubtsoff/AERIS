using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ReversibleCycle(string mode)
    {
        await Scene(0x806b, 0, "instruments 0", 1619);
        string code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        string first = "Stage " + code, home = "Studio " + code, slider = "Offset " + code;
        int offset = JournalLines().Length, start = events.Count;
        bool returning = mode == "return";
        bool adjust = mode is "changed" or "changed-by-hand";
        var script = new List<Func<PromptSnapshot, Reply>>();
        if (mode == "batch") script.Add(_ => PlanReply(ActionRow("select", first), ActionRow("select", home),
            ActionRow("select", "Quick " + code)));
        else
        {
            script.Add(_ => PlanReply(ActionRow("select", first)));
            if (adjust) script.Add(_ => PlanReply(new
            {
                action = "control", target = slider, value = "set", amount = 8, complete = false, risk = "low",
                confirm = false, reversible = true, others = false, reason = "Настроить значение"
            }));
            script.Add(_ => returning ? SingleControl("select", home, "") : PlanReply(ActionRow("select", home)));
            if (adjust || mode == "human") script.Add(_ => SingleControl("check", home, ""));
        }
        using var provider = new ScriptedPlanner([.. script]);
        void Intervene(string key)
        {
            if (key != "verified") return;
            if (mode == "human" && provider.Requests.Count == 1) host.Control.HumanInput();
            if (mode == "changed-by-hand" && provider.Requests.Count == 3) PostMessageW(handle, 0x806c, 0, 0);
        }
        host.Trace += Intervene;
        try
        {
            host.Submit(mode switch
            {
                "return" or "human" => "Здесь перейди на сцену и вернись в студию.",
                "changed" or "changed-by-hand" => "Здесь перейди на сцену, выставь восемь и вернись в студию.",
                _ => "В этом окне открой альбом и выбери южную часть."
            });
            Guid? consent = null;
            while (host.Control.Running)
            {
                await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != consent, "cycle check");
                if (host.Pending is not { } review) continue;
                consent = review.Id;
                Assert(review.Items.All(op => op.Target.EndsWith(slider)), "unexpected consent for a loop");
                host.Respond(review.Id, true);
            }
        }
        finally { host.Trace -= Intervene; }
        provider.Verify(script.Count);
        string[] expected = mode switch
        {
            "changed-by-hand" => ["tab 1", "scale 8", "tab 0", "scale -8"],
            "changed" => ["tab 1", "scale 8", "tab 0"],
            _ => ["tab 1", "tab 0"]
        };
        Assert(JournalLines().Skip(offset).SequenceEqual(expected), "extra input after reversible cycle: " + host.LastMessage);
        bool stuck = mode is "loop" or "batch";
        Assert(events.Skip(start).Any(e => e.Event == "cycle") == stuck, "cycle detection " + mode);
        bool success = !stuck && mode != "changed-by-hand";
        Assert(events.Skip(start).Any(e => e.Event == "task-verified") == success, "cycle result " + mode);
        host.Command(LocalCommand.End);
        Console.WriteLine("Reversible cycle " + mode + " PASS");
    }
}
