using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ChooseWindow()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0), Background = new() { ["aerisnotes"] = Access.Background } });
        host.Activate();
        for (int i = 0; i < 2; i++)
        {
            host.Submit("Создай черновик");
            await Until(() => !host.Control.Running && host.Drafts.Count == i + 1, "two drafts");
            var document = host.Drafts[i];
            document.Discard = true;
            document.Title = i == 0 ? "Экспедиция" : "Маяки";
            document.Editor.Text = "DO_NOT_DISCLOSE_" + i;
        }
        var a = host.Drafts[0];
        var b = host.Drafts[1];
        await FocusOwned(b.Hwnd(), Environment.ProcessId);
        foreach (var request in new[] { "Перейди в приложение aerisnotes", "В приложении aerisnotes прочитай документ",
            "В приложении aerisnotes добавь абзац с текстом Переправа" })
        {
            int mark = events.Count;
            host.Submit(request);
            await Until(() => !host.Control.Running || host.Pending != null, "ambiguous process");
            Assert(!host.Control.Running && host.Pending == null && !host.LastMessage!.Contains("DO_NOT_DISCLOSE") &&
                !events.Skip(mark).Any(e => e.Event == "task-verified"), "ambiguous request accepted " + request);
            Assert(Native.GetForegroundWindow() == b.Hwnd() && a.Editor.Text == "DO_NOT_DISCLOSE_0" &&
                b.Editor.Text == "DO_NOT_DISCLOSE_1", "ambiguous process changed a document");
        }
        foreach (var display in Display.All())
        {
            host.Switch(display);
            for (int i = 0; i < 2; i++)
            {
                var h = host.Drafts[i].Hwnd();
                Assert(Native.Pid(h) == Environment.ProcessId && Native.SetWindowPos(h, 0,
                    display.Work.Left + 180 + i * 120, display.Work.Top + 85 + i * 65, 890, 560, 0x14), "draft placement");
            }
            await Task.Delay(210);
            foreach (var trial in new[] { "other", "active", "resolve", "unknown", "process", "same", "hidden", "renamed",
                "restricted", "risk", "stop", "excluded", "handoff", "reassigned", "observe", "declined", "interrupted" })
                await SwitchTrial(trial, a, b);
            Console.WriteLine($"Window choice {display.Scale} PASS");
        }
        host.Command(LocalCommand.End);
        a.Close();
        b.Close();
    }

    static async Task SwitchTrial(string trial, Draft next, Draft prior)
    {
        bool reading = trial is "observe" or "declined" or "interrupted";
        bool manual = trial is "handoff" or "reassigned";
        bool restricted = trial == "restricted";
        var access = trial == "hidden" ? Access.ForegroundOnly : Access.Background;
        host.Configure(host.Options with { Background = new() { ["aerisnotes"] = access },
            Transfer = new(manual ? Transfer.Explicit : Transfer.Automatic, 110, 0) });
        next.Title = trial == "same" ? prior.Title : "Экспедиция";
        await FocusOwned(prior.Hwnd(), Environment.ProcessId);
        int start = events.Count;
        Reply Choose(PromptSnapshot q)
        {
            Assert(q.Available.Contains("switch") != restricted && !q.HasMedia &&
                !q.Screen.Contains("DO_NOT_DISCLOSE") && !q.History.Contains("DO_NOT_DISCLOSE"),
                "unexpected data or permissions in layout " + q.Available);
            var windows = q.Screen.Split('\n').Where(l => l.Contains(" aerisnotes ")).ToArray();
            Assert(windows.Length == 2, "wrong window count " + q.Screen);
            var line = windows.Single(l => l.Contains(" active ") == (trial == "active"));
            Assert(trial switch
            {
                "hidden" => !q.Screen.Contains("Экспедиция"),
                "active" or "same" => line.EndsWith("Маяки"),
                _ => line.EndsWith("Экспедиция")
            }, "wrong title " + q.Screen);
            string id = trial switch { "unknown" => "w9999", "process" => "aerisnotes", _ => line.Split(' ')[0] };
            if (trial == "renamed") next.Dispatcher.Invoke(() => next.Title = "Побережье");
            return PlanReply(new { action = "switch", target = id, complete = !reading,
                risk = trial == "risk" ? "high" : "low", confirm = trial == "risk", reversible = true, others = false,
                reason = "Смена активного окна" });
        }
        Reply Read(PromptSnapshot q)
        {
            Assert(q.CanRead && !q.HasMedia && q.Screen.Length == 0 && q.LastResult.Contains("Экспедиция") &&
                !q.Available.Contains("click"), "contents shared before consent");
            return PlanReply(ActionRow("read", "view"));
        }
        Reply Inspect(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Экспедиция") && !q.Screen.Contains("DO_NOT_DISCLOSE_1"),
                "incorrect document shared " + q.Screen);
            return Answer("Выбран документ «Экспедиция».");
        }
        var answers = new List<Func<PromptSnapshot, Reply>>();
        if (trial == "resolve") answers.Add(q =>
        {
            Assert(q.Available.Contains("switch") && q.Screen.Length == 0, "missing app route");
            return PlanReply(ActionRow("switch", "aerisnotes"));
        });
        answers.Add(q =>
        {
            if (trial == "resolve") Assert(q.LastResult.Contains("Ввода не было"), "ambiguous process reported success");
            return RequestWindows(q);
        });
        answers.Add(Choose);
        if (reading) answers.Add(Read);
        if (trial == "observe") answers.Add(Inspect);
        using var provider = new ScriptedPlanner([.. answers]);
        void Interrupt(string evt)
        {
            if (evt != "window-switch") return;
            if (trial == "stop") host.Command(LocalCommand.Stop);
            if (trial == "excluded") host.Protection.Ignore(new(ExclusionType.Application, "aerisnotes"));
        }
        host.Trace += Interrupt;
        try
        {
            string request = restricted ? "Объясни, как переключить окна." :
                trial == "active" ? "Покажи документ Маяки." : "Покажи документ Экспедиция.";
            host.Submit(trial == "resolve" ? "Покажи документ Экспедиция в aerisnotes." : request);
            if (manual)
            {
                await Until(() => host.Control.State().State == WaitReason.NeedPermission || !host.Control.Running, trial);
                Assert(host.Control.Running && Native.GetForegroundWindow() == prior.Hwnd(), "focus before handoff");
                if (trial == "reassigned") next.Title = "Маяки";
                host.Command(LocalCommand.Grant);
            }
            await Until(() => !host.Control.Running || host.Pending != null, "window choice " + trial);
            if (reading)
            {
                Assert(host.Pending != null && Native.GetForegroundWindow() == next.Hwnd(), "missing approval " + host.LastMessage);
                var consent = host.Pending!.Id;
                if (trial == "interrupted") await FocusOwned(prior.Hwnd(), Environment.ProcessId);
                host.Respond(consent, trial != "declined");
                await Until(() => !host.Control.Running, "read after switch");
            }
            provider.Verify(answers.Count);
            bool activated = trial is "other" or "resolve" or "handoff" or "observe" or "declined";
            var actual = Native.GetForegroundWindow();
            bool verified = events.Skip(start).Any(e => e.Event == "task-verified");
            Console.WriteLine($"Window choice {trial} · next={actual == next.Hwnd()} verified={verified} · {host.LastMessage}");
            Assert(host.Pending == null && actual == (activated ? next : prior).Hwnd(), "wrong foreground " + trial);
            if (!reading) Assert(verified == (activated || trial == "active"), "false result " + trial);
            if (trial == "observe") Assert(host.LastMessage!.Contains("Экспедиция"), "missing observation");
            Assert(next.Editor.Text == "DO_NOT_DISCLOSE_0" && prior.Editor.Text == "DO_NOT_DISCLOSE_1", "unexpected edit");
        }
        finally
        {
            host.Trace -= Interrupt;
            host.Protection.End();
        }
    }
}
