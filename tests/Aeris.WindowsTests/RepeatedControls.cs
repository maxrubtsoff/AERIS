using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task RepeatSatisfied(bool scale)
    {
        // Use the WPF tab group with a readable selected item. The native
        // tab group can omit the active item and is checked in WidgetTests.
        if (scale) await Scene(0x806b, 3, "instruments 3");
        else await Scene(0x806b, 0, "instruments 0");
        var code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        string target = (scale ? "Marker " : "Studio ") + code;
        int offset = JournalLines().Length, trace = events.Count;
        Reply Choose(PromptSnapshot question)
        {
            Assert(question.Screen.Contains(target), "missing initial state");
            return scale ? PlanReply(new
            {
                action = "control", target, value = "set", amount = -10, complete = false,
                risk = "low", confirm = false, reversible = true, others = false, reason = "Настройка значения"
            }) : PlanReply(ActionRow("select", target));
        }
        using var provider = new ScriptedPlanner(Choose, Choose);
        host.Submit(scale ? "В этом окне установи шкалу на минус десять и проверь результат." :
            "В этом окне выбери первую вкладку и проверь результат.");
        await Until(() => !host.Control.Running || host.Pending != null, "already satisfied step");
        Assert(provider.Requests.Count == 2, $"expected two decisions for {target}, got {provider.Requests.Count}. {host.LastMessage}");
        provider.Verify(2);
        Assert(host.Pending == null && JournalLines().Length == offset &&
            !events.Skip(trace).Any(e => e.Event is "dispatch" or "final-inspection" or "task-verified"),
            "repeated a satisfied step");
        Assert(host.LastMessage is { } result && result.Contains(target) && result.Contains("Как продолжить?"),
            "unclear next step " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Already satisfied {(scale ? "scale" : "tab")} PASS");
    }

    // A second control changes the version of the window. It does not undo
    // the first operation. A new adjustment or a user edit really can.
    static async Task RepeatedControl(string mode)
    {
        await Scene(0x806b, 0, "instruments 0");
        var code = JournalLines().Last(l => l.StartsWith("code "))[5..];
        string scale = "Offset " + code, tab = "Stage " + code;
        bool relative = mode is "relative" or "spaced" or "role";
        int first = JournalLines().Length, trace = events.Count;
        Reply AdjustScale(int amount, bool complete = false) => PlanReply(new
        {
            action = "control", target = mode == "spaced" && complete ? scale.ToUpperInvariant().Replace(" ", "   ") : scale,
            value = relative ? "increase" : "set", amount, complete,
            risk = "low", confirm = false, reversible = true, others = false, reason = "Настройка значения"
        });
        var steps = new List<Func<PromptSnapshot, Reply>>
        {
            _ => AdjustScale(relative ? 5 : 20),
            q =>
            {
                Assert(q.Verified is [{ Target: var name }] && name == scale, "missing scale before tab");
                return PlanReply(ActionRow("select", tab));
            },
            q =>
            {
                Assert(q.Verified.Any(v => v.Target == tab), "tab not selected");
                Assert(q.Verified.Any(v => v.Target == scale) != (mode == "manual"), "stale scale proof");
                return AdjustScale(relative ? 5 : mode == "other" ? 10 : 20, relative || mode is "other" or "manual");
            }
        };
        bool repeated = mode is not ("other" or "manual");
        if (repeated)
            steps.Add(q =>
            {
                Assert(q.Available == "check ask" && !q.HasMedia && q.History.Length == 0, "input available after duplicate");
                return mode switch
                {
                    "reverse" => SingleControl("select", "Studio " + code, ""),
                    "role" => PlanReply(ActionRow("check", "Slider " + scale)),
                    _ => SingleControl("check", tab, "")
                };
            });
        using var provider = new ScriptedPlanner([.. steps]);
        int reviews = 0;
        Guid? last = null;
        void Interfere(string key)
        {
            if (mode == "manual" && key == "verified" && provider.Requests.Count == 2)
                PostMessageW(handle, 0x806c, 0, 0);
        }
        host.Trace += Interfere;
        try
        {
            host.Submit(relative
                ? "В этом окне подними шкалу на пять и переключись на сцену."
                : "В этом окне установи шкалу на двадцать и переключись на сцену." +
                    (mode == "other" ? " Затем выстави десять." : ""));
            while (host.Control.Running)
            {
                await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != last,
                    "adjustment and tab");
                if (host.Pending is not { } review) break;
                last = review.Id;
                Assert(++reviews <= (repeated ? 2 : 3), "unnecessary action after both results were reached");
                host.Respond(last.Value, true);
            }
        }
        finally { host.Trace -= Interfere; }
        provider.Verify(steps.Count);
        string[] initial = [relative ? "scale -5" : "scale 20", "tab 1"];
        string[] expected = mode switch
        {
            "manual" => [.. initial, "scale -8", "scale 20"],
            "other" => [.. initial, "scale 10"],
            _ => initial
        };
        Assert(JournalLines().Skip(first).SequenceEqual(expected), "duplicate input or lost change");
        if (mode is "absolute" or "relative" or "spaced" or "role")
            Assert(host.LastMessage!.Contains(scale) && host.LastMessage.Contains(tab), "incomplete confirmation");
        Assert(events.Skip(trace).Any(e => e.Event == "task-verified") == (mode != "reverse"),
            "wrong outcome after duplicate " + host.LastMessage);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Proof after unrelated change {mode} PASS");
    }
}
