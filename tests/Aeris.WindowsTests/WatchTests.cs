using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task WatchTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Cloud = new(), Transfer = new(Transfer.Explicit, 150, 0) });
        var screens = Display.All();
        foreach (int layout in new[] { 0, 1 })
        {
            host.Switch(screens[layout % screens.Length]);
            foreach (string mode in new[] { "visible", "enabled", "selected", "checked", "unchecked" })
                await WatchCase(layout, mode);
        }
        foreach (string mode in new[] { "before", "continue", "pause", "human", "offline", "stop", "end", "excluded",
            "rename", "move", "duplicate", "absent", "transient", "wrong-property", "unrequested", "private" })
            await WatchCase(0, mode);
        await WatchWindowChange();
    }

    static async Task WatchWindowChange()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration] });
        host.Activate();
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "other watch window");
        var draft = host.Drafts.Single();
        draft.Editor.Text = "PRIVATEELM";
        draft.Editor.Select(0, 0);
        await Scene(0x8073, 0, "notice ready");
        int trace = events.Count;
        using var provider = new ScriptedPlanner(_ => PlanReply(ActionRow("watch", "Сводка 48", "visible")));
        try
        {
            host.Submit("Здесь дождись надписи «Сводка 48», затем проверь содержимое.");
            await Until(() => events.Skip(trace).Any(e => e.Event == "watch-read"), "empty first observation");
            await NoticeChange(1);
            await Until(() => events.Skip(trace).Any(e => e.Event == "watch-match"), "first match");
            // Stall the process that owns the control while the second UIA
            // read is outstanding. Focus changes are checked against Windows.
            int first = events.Count;
            PostMessageW(handle, 0x8065, 0, 0);
            await Until(() => Last == "window stalled" && events.Skip(first).Any(e => e.Event == "watch-reading"),
                "pending confirming read");
            await FocusOwned(draft.Hwnd(), Environment.ProcessId);
            await Until(() => !host.Control.Running, "alternate focus while reading");
            provider.Verify(1);
            Assert(Native.GetForegroundWindow() == draft.Hwnd() &&
                !events.Skip(trace).Any(e => e.Event is "verified" or "dispatch" or "task-verified") &&
                host.LastMessage!.Contains("прекращено") && !host.LastMessage.Contains("PRIVATEELM") &&
                !provider.Requests[0].Screen.Contains("PRIVATEELM"), "foreign read during observation " + host.LastMessage);
            Console.WriteLine("Watch focus switch during confirming read PASS");
        }
        finally
        {
            host.Command(LocalCommand.End);
            draft.Discard = true;
            draft.Close();
        }
    }

    static async Task NoticeChange(int state)
    {
        int start = JournalLines().Length;
        PostMessageW(handle, 0x8074, state, 0);
        await Until(() => JournalLines().Skip(start).Any(l => l.StartsWith($"notice change {state} ")), "notice " + state);
    }

    static async Task WatchCase(int layout, string mode)
    {
        await Scene(0x8073, layout, "notice ready");
        if (mode == "unchecked") await NoticeChange(3);
        int trace = events.Count, offset = JournalLines().Length;
        int Seen(string name) => events.Skip(trace).Count(e => e.Event == name);
        var (label, state, change) = mode switch
        {
            "enabled" => ("Открыть подробности", "enabled", 2),
            "checked" => ("Сверка", "checked", 3),
            "unchecked" => ("Сверка", "unchecked", 4),
            "selected" => ("Расписание", "selected", 5),
            "duplicate" => ("Сводка 48", "visible", 6),
            "wrong-property" => ("Сводка 480", "checked", 0),
            "absent" => ("Сводка 48", "visible", 7),
            _ => ("Сводка 48", "visible", 1)
        };
        bool denied = mode is "private" or "unrequested";
        using var release = new ManualResetEventSlim();
        Reply ObserveNotice(PromptSnapshot q)
        {
            Assert(q.Available.Split(' ').Contains("watch") == (mode != "private"), "wrong watch access " + q.Available);
            if (mode == "private") Assert(q.Screen.Length == 0, "protected observation");
            if (mode == "before") Assert(release.Wait(5000), "model delay");
            return PlanReply(new { action = "watch", target = label, value = state, complete = mode != "continue",
                risk = "low", confirm = false, reversible = true, others = false, reason = "Наблюдение" });
        }
        using var provider = mode == "continue" ? new ScriptedPlanner(ObserveNotice, q =>
        {
            Assert(q.LastResult.Contains(label) && q.Screen.Contains(label) && !q.Screen.Contains("Сводка 480"),
                "no fresh evidence after waiting");
            return SingleControl("check", label, "");
        }) : new ScriptedPlanner(ObserveNotice);
        host.Submit(mode switch
        {
            "private" => $"Без просмотра экрана объясни «{label}».",
            "unrequested" => "Скажи, какая здесь надпись.",
            "continue" => $"Дождись в этом окне надписи «{label}», затем проверь её.",
            _ => $"В этом окне сообщи, когда выполнится условие для «{label}»."
        });
        if (mode == "before")
        {
            await Until(() => provider.Requests.Count == 1, "watch decision");
            await NoticeChange(change);
            release.Set();
        }
        await Until(() => Seen("watch-read") > 0 || !host.Control.Running, "watch start");
        Assert((Seen("watch-start") == 0) == denied && host.Pending == null, "unexpected access " + host.LastMessage);

        if (!denied && change > 0 && mode != "before")
        {
            Assert(host.Control.Running, "premature completion " + host.LastMessage);
            switch (mode)
            {
                case "pause": host.Command(LocalCommand.Pause); break;
                case "human": host.Control.HumanInput(); break;
                case "offline": host.SimulatedOnline = () => false; break;
                case "stop": host.Command(LocalCommand.Stop); break;
                case "end": host.Command(LocalCommand.End); break;
                case "excluded": host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName)); break;
                case "rename": PostMessageW(handle, 0x806a, 0, 0); await Until(() => Last == "new caption", "new caption"); break;
                case "move": host.Switch(Display.All()[0]); break;
            }
            await NoticeChange(change);
            if (mode == "transient")
            {
                await Until(() => Seen("watch-match") == 1, "first observation");
                await NoticeChange(7);
            }
            if (mode is "pause" or "absent" or "transient")
            {
                int reads = Seen("watch-read");
                await Task.Delay(1300);
                Assert(host.Control.Running && Seen("verified") == 0, "partial or paused condition");
                if (mode == "pause")
                {
                    Assert(Seen("watch-read") == reads, "still reading on pause");
                    host.Command(LocalCommand.Resume);
                }
                else host.Command(LocalCommand.Stop);
            }
        }
        await Until(() => !host.Control.Running, "finish watch " + mode, 4200);
        if (mode is "stop" or "end" or "absent") await Task.Delay(180);
        provider.Verify(mode == "continue" ? 2 : 1);
        bool success = mode is "visible" or "selected" or "enabled" or "checked" or "unchecked" or "before" or "continue"
            or "pause" or "human" or "offline";
        Assert((Seen("task-verified") == 1) == success && (!success || host.LastMessage!.Contains(label)),
            "wrong observation " + mode + " " + host.LastMessage);
        Assert(Seen("dispatch") == 0 && Seen("consent") == 0 && Seen("transfer-wait") == 0, "interference with user");
        var log = JournalLines().Skip(offset).ToArray();
        Assert(!log.Contains("notice pressed") && log.Count(l => l.StartsWith("notice flag ")) == (change is 3 or 4 ? 1 : 0)
            && log.Count(l => l.StartsWith("notice select ")) == (change == 5 ? 1 : 0), "input during observation");
        if (success)
        {
            long tick = long.Parse(log.Single(l => l.StartsWith("notice change ")).Split(' ')[3]);
            Console.WriteLine($"Watch elapsed {layout} {mode} {Stopwatch.GetElapsedTime(tick).TotalMilliseconds:F2} ms");
        }
        host.Command(LocalCommand.End);
        Console.WriteLine($"Watch {layout} {mode} reads {Seen("watch-read")} PASS");
    }
}
