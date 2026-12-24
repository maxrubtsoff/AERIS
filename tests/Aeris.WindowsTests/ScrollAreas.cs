using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    readonly record struct Offset(int Top, int Count, int Left, int Right, int Selected);

    static async Task<(Offset South, Offset North)> Offsets(int change = 0)
    {
        int start = JournalLines().Length;
        PostMessageW(handle, 0x807b, change, 0);
        await Until(() => JournalLines().Skip(start).Any(l => l.StartsWith("panels ")), "independent scroll position");
        var line = JournalLines().Skip(start).Single(l => l.StartsWith("panels "));
        Assert(!line.Contains("no-bar"), "missing test scrollbar");
        var values = line.Split(' ').Skip(1).Select(int.Parse).ToArray();
        Offset Read(int i) => new(values[i], values[i + 1], values[i + 2], values[i + 3], values[i + 4]);
        return (Read(0), Read(5));
    }

    static async Task ScrollAreas()
    {
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            foreach (bool native in new[] { false, true })
            {
                host.Configure(host.Options with { Tools = native ? [Tool.Integration, Tool.Automation] : [Tool.Automation],
                    Transfer = new(Transfer.Automatic, 110, 0), Cloud = new(), Exclusions = [] });
                await ScrollPair(screen, native);
            }
        }
        foreach (string test in new[] { "ambiguous", "duplicate", "missing", "stop", "human", "reassigned", "excluded", "no-uia" })
            await ScrollGuard(test);
    }

    const string North = "Северный зал";
    static Reply ScrollPlan(string target, string reference, bool find = false) => PlanReply(new
    {
        action = find ? "find" : "scroll", target, reference, complete = true, risk = "low",
        confirm = false, reversible = true, others = false, reason = "Прокрутка без изменения выбора"
    });

    static async Task ScrollPair(Display screen, bool native)
    {
        int layout = native ? 1 : 0;
        await Scene(0x807a, layout, "panels shown " + layout);
        var first = await Offsets();
        Assert(first.North.Left == 0 && first.North.Right > 0 && first.North.Top == 0, "initial " + first);
        async Task<Offset> Run(string goal, string target, string reference = North, bool find = false)
        {
            int trace = events.Count;
            using var provider = new ScriptedPlanner(q =>
            {
                Assert(q.Screen.Contains(reference) && q.Available.Contains(find ? "find" : "scroll"),
                    "missing reference " + reference + " in " + q.Screen);
                return ScrollPlan(target, reference, find);
            });
            host.Submit("В этом окне " + goal);
            await Until(() => !host.Control.Running || host.Pending != null, "scroll " + target, 12000);
            provider.Verify(1);
            var pair = await Offsets();
            var sent = events.Skip(trace).Where(e => e.Event.StartsWith("scroll-")).Select(e => e.Event).ToArray();
            Console.WriteLine($"Scroll area {screen.Scale} native={native} {target} {pair.North} via {string.Join(',', sent)} · {host.LastMessage}");
            Assert(host.Pending == null && events.Skip(trace).Any(e => e.Event == "task-verified"), "unverified " + target);
            Assert(pair.South == first.South && pair.North.Selected == first.North.Selected, "other list or selection changed");
            if (target is "left" or "right" or "leftEdge" or "rightEdge" || !native)
                Assert(sent.All(m => m == "scroll-Automation"), "unsupported method");
            else Assert(sent.All(m => m == "scroll-Integration"), "missed native control");
            return pair.North;
        }

        var next = await Run("пролистай северную часть вниз.", "down", "Топаз 003");
        Assert(next.Top > 0 && next.Left == 0, "down");
        var last = await Run("покажи конец северного списка.", "bottom");
        Assert(last.Top + last.Count >= 80 && last.Left == 0, "bottom");
        Assert(await Run("пролистай Северный зал до конца.", "bottom") == last, "past edge");
        var top = await Run("верни северную область к началу.", "top");
        Assert(top.Top == 0 && top.Left == 0, "top");
        var right = await Run("сдвинь северную область вправо.", "right");
        Assert(right.Top == 0 && right.Left > 0 && right.Left < right.Right, "right");
        var far = await Run("дойди до правого края в северном зале.", "rightEdge");
        Assert(far.Top == 0 && far.Left == far.Right, "right edge");
        var back = await Run("отступи на экран влево в северном разделе.", "left");
        Assert(back.Top == 0 && back.Left < far.Left && back.Left > 0, "left");
        var origin = await Run("перейди к левому краю в северном зале.", "leftEdge");
        Assert(origin.Top == 0 && origin.Left == 0, "left edge");
        var found = await Run("найди Топаз 068 в северном разделе.", "Топаз 068", "Топаз 003", true);
        Assert(found.Top <= 68 && found.Top + found.Count > 68 && host.Marker.IsVisible, "scoped search");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Scroll pair {screen.Scale} native={native} PASS");
    }

    static async Task ScrollGuard(string test)
    {
        bool human = test is "human" or "reassigned", retry = test is "ambiguous" or "duplicate" or "missing";
        host.Configure(host.Options with { Tools = test == "no-uia" ? [Tool.Integration] : [Tool.Automation],
            Transfer = new(human ? Transfer.Explicit : Transfer.Automatic, 110, 0), Cloud = new(), Exclusions = [] });
        await Scene(0x807a, 0, "panels shown 0");
        var first = await Offsets();
        var reference = test switch { "ambiguous" => "", "missing" => "Топаз 117", "duplicate" => "Общая строка", _ => North };
        Reply Initial(PromptSnapshot q) => ScrollPlan("down", reference);
        Reply Revise(PromptSnapshot q)
        {
            Assert(q.LastResult.Contains("Ввода не было"), "ambiguous target reported an action");
            return test == "ambiguous" ? ScrollPlan("down", North)
                : PlanReply(ActionRow("ask", "", "Уточните область просмотра."));
        }
        using var provider = retry ? new ScriptedPlanner(Initial, Revise) : new ScriptedPlanner(Initial);
        int trace = events.Count, interruptions = 0;
        void Observe(string message)
        {
            if (message != "scroll-Automation" || ++interruptions != 1) return;
            if (human) host.Control.HumanInput();
            if (test == "stop") host.Command(LocalCommand.Stop);
            if (test == "excluded") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
        }
        host.Trace += Observe;
        try
        {
            host.Submit("В этом окне прокрути северную область вниз.");
            if (human)
            {
                await Until(() => interruptions > 0 || !host.Control.Running, "handoff");
                Assert(host.Control.Running && await Offsets() == first, "premature scroll");
                if (test == "human") Assert((await Offsets(1)).North.Top == 42, "manual scroll");
                else Assert(await Offsets(2) == first, "label change moved a list");
                host.Command(LocalCommand.Grant);
            }
            await Until(() => !host.Control.Running || host.Pending != null, "guard " + test);
            var pair = await Offsets();
            Console.WriteLine($"Scroll guard {test} {pair.North} · {host.LastMessage}");
            provider.Verify(retry ? 2 : 1);
            Assert(host.Pending == null && pair.South == first.South, "unrelated list");
            Assert(test switch
            {
                "human" => interruptions == 1 && pair.North.Top == 42,
                "ambiguous" => interruptions == 1 && pair.North.Top > 0,
                "stop" or "excluded" or "reassigned" => interruptions == 1 && pair.North == first.North,
                _ => interruptions == 0 && pair.North == first.North
            }, "unexpected movement " + test);
            Assert(events.Skip(trace).Any(e => e.Event == "task-verified") == (test is "human" or "ambiguous"), "false success");
            Console.WriteLine($"Scroll guard {test} PASS");
        }
        finally
        {
            host.Trace -= Observe;
            host.Command(LocalCommand.End);
        }
    }
}
