using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Func<PromptSnapshot, Reply> MouseReply(string operation, string prefix = "Cobalt", string expected = "") => q =>
    {
        Assert(q.Available.Split(' ').Contains("mouse"), "mouse not offered " + q.Available);
        return PlanReply(new { action = "mouse", target = WidgetLabel(q, prefix), value = operation, expect = expected,
            complete = true, risk = "low", confirm = false, reversible = true, others = false, reason = "Работа с элементом окна" });
    };

    static async Task<string> MouseScene(int mode)
    {
        await Scene(0x806d, mode, "pointer " + mode);
        return JournalLines().Last(l => l.StartsWith("code "))[5..];
    }

    static async Task DismissPopup()
    {
        int n = JournalLines().Length;
        PostMessageW(handle, 0x806e, 0, 0);
        await Until(() => JournalLines().Skip(n).Contains("dismiss"), "dismiss own popup");
        await FocusFixture();
    }

    static string[] MouseEvents(int n, string result)
    {
        var lines = JournalLines().Skip(n).ToArray();
        Console.WriteLine($"Mouse result {result} [{string.Join(", ", lines)}]");
        Assert(!host.Input.Held && Input.Free() && lines.All(l => !l.StartsWith("unexpected")), "unexpected input");
        return lines;
    }

    const string MouseGoal = "В этом окне открой образец двойным щелчком.";
    static async Task CheckMouseDenials()
    {
        await MouseScene(0);
        int n = JournalLines().Length;
        var declined = await WidgetRequest(MouseGoal, MouseReply("double", expected: "Opened"), false);
        var events = MouseEvents(n, declined);
        Assert(!events.Any(e => e.StartsWith("down ")) && declined == Report.Cancelled.Text, "clicked after refusal");

        var stale = await WidgetRequest(MouseGoal, MouseReply("double", expected: "Opened"), true, async () =>
        {
            PostMessageW(handle, 0x806e, 1, 0);
            await Until(() => Last == "moved list", "motion after review");
        });
        Assert(!MouseEvents(n, stale).Any(e => e.StartsWith("down ")) && stale == Desktop.Changed, "old position used");
        foreach (var (mode, prefix) in new[] { (2, "Cobalt"), (0, "Action"), (11, "Cobalt") })
        {
            await MouseScene(mode);
            n = JournalLines().Length;
            var denied = await WidgetRequest(MouseGoal, MouseReply("double", prefix));
            Assert(!MouseEvents(n, denied).Any(e => e.StartsWith("down ")) &&
                (denied.Contains("одиночным") || denied.Contains("однозначной")), "unsafe target");
        }

        await MouseScene(0);
        n = JournalLines().Length;
        var forbidden = await WidgetRequest("Здесь объясни, что произойдёт при двойном щелчке.", MouseReply("double"));
        Assert(!MouseEvents(n, forbidden).Any(e => e.StartsWith("down ")) && forbidden.Contains("рамки просьбы"),
            "question authorized input");
        var options = host.Options;
        foreach (var only in new[] { Tool.Automation, Tool.Input })
        {
            host.Configure(options with { Tools = [only] });
            var limited = await WidgetRequest(MouseGoal, q =>
            {
                Assert(!q.Available.Split(' ').Contains("mouse"), "mouse offered without both permissions");
                return PlanReply(ActionRow("mouse", "item", "hover"));
            });
            Assert(limited == Desktop.NoTools, "missing permissions");
        }
        host.Configure(options);
        Console.WriteLine("Mouse refusals PASS");
    }

    static async Task CheckMouseChanges()
    {
        foreach (int mode in new[] { 3, 4, 5, 6, 8, 9 })
        {
            string code = await MouseScene(mode);
            int n = JournalLines().Length;
            var answer = mode == 6 ? await WidgetRequest("Здесь открой меню для синего образца.", MouseReply("context"), true)
                : await WidgetRequest(MouseGoal, MouseReply("double", expected: "Opened"), true);
            await Task.Delay(110);
            var events = MouseEvents(n, answer);
            Assert(answer == (mode == 9 ? Desktop.Changed : Report.Unknown.Text), "unverified success " + mode);
            string button = mode == 6 ? "Right" : "Left";
            int clicks = mode is 5 or 8 ? 2 : mode == 9 ? 0 : 1;
            Assert(events.Count(l => l.StartsWith("down ")) == clicks &&
                events.Count(l => l == $"down {button} Cobalt {code}") == clicks &&
                events.Count(l => l.StartsWith("double ")) == clicks / 2, "unexpected event count " + mode);
            if (mode == 4) await DismissPopup();
        }
        Console.WriteLine("Mouse target changes and missing evidence PASS");
    }

    static async Task CheckMouseTakeover()
    {
        foreach (string interruption in new[] { "stop", "human", "exclude" })
        {
            string code = await MouseScene(0);
            int n = JournalLines().Length;
            bool intercepted = false;
            void AtFirst(string name)
            {
                if (name != "mouse-first") return;
                intercepted = true;
                switch (interruption)
                {
                    case "stop": host.Command(LocalCommand.Stop); break;
                    case "human": host.Control.HumanInput(); break;
                    default: host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName)); break;
                }
            }

            host.Trace += AtFirst;
            string result;
            try { result = await WidgetRequest(MouseGoal, MouseReply("double", expected: "Opened"), true); }
            finally { host.Trace -= AtFirst; host.Protection.End(); }
            await Task.Delay(300);
            var events = MouseEvents(n, result);
            Assert(intercepted && events.Where(e => e.StartsWith("down ")).SequenceEqual(["down Left Cobalt " + code]) &&
                !events.Any(e => e.StartsWith("double ")), "second click after " + interruption);
        }
        Console.WriteLine("Mouse stop, takeover and exclusion between clicks PASS");
    }

    static async Task CheckMouseAccess()
    {
        string code = await MouseScene(0);
        const string goal = "Нужны варианты для кобальтовой полоски.";
        Assert(!AccessPlan.InitialTools(false).Any(t => t.Action == ActionKind.Mouse), "mouse before grant");
        using var model = new ScriptedPlanner(q =>
        {
            Assert(q.Screen.Length == 0 && q.CanRead && !q.Available.Split(' ').Contains("mouse"),
                "unapproved screen access");
            return PlanReply(ActionRow("read", "act"));
        }, MouseReply("context"));
        int n = JournalLines().Length;
        host.Submit(goal);
        await Until(() => host.Pending != null || !host.Control.Running, "mouse view grant");
        Assert(host.LastMessage!.Contains("посмотреть активное окно"), "no view review " + host.LastMessage);
        Guid first = host.Pending!.Id;
        host.Respond(first, true);
        await Until(() => host.Pending != null && host.Pending.Id != first || !host.Control.Running, "distinct click grant");
        Assert(host.Pending is { Risk: >= Risk.Significant } && host.LastMessage!.Contains("Cobalt " + code) &&
            host.LastMessage.Contains("правую кнопку"), "missing mouse approval");
        host.Respond(first, true);
        await Task.Delay(180);
        Assert(!JournalLines().Skip(n).Any(l => l.StartsWith("down ")), "view grant acted as a click");
        host.Respond(host.Pending!.Id, true);
        await Until(() => !host.Control.Running, "context menu after approvals");
        model.Verify(2);
        Assert(MouseEvents(n, host.LastMessage!).Contains("opened menu " + code) && host.LastMessage!.Contains("открылось меню"),
            "menu after indirect goal");
        await DismissPopup();
        Console.WriteLine("Mouse access PASS: unseen request, separate window and input grants");
    }

    static Pixel FreePoint()
    {
        Assert(Native.GetWindowRect(handle, out var r), "test dimensions");
        var point = new Pixel(r.Left + 115, r.Bottom - 48);
        Assert(Native.Pid(handle) == fixture.Id && Native.TopAt(point) == handle, "point outside fixture");
        return point;
    }

    static async Task MoveAwayWhileHovering()
    {
        await MouseScene(0);
        var other = FreePoint();
        int n = JournalLines().Length;
        Task? change = null;
        async Task Intervene()
        {
            await Task.Delay(70);
            Assert(Native.TopAt(other) == handle && Native.Pid(handle) == fixture.Id &&
                SetCursorPos(other.X, other.Y), "simulated handoff target");
        }
        void OnMove(string name)
        {
            if (name == "mouse-move") change = Intervene();
        }
        host.Trace += OnMove;
        string result;
        try { result = await WidgetRequest("Здесь задержи указатель над синей строкой.", MouseReply("hover")); }
        finally { host.Trace -= OnMove; }
        Assert(change != null, "did not receive pointer movement");
        await change!;
        await Task.Delay(380);
        Assert(!MouseEvents(n, result).Any(e => e.StartsWith("down ")) && Native.Cursor() == other &&
            result == Report.Unknown.Text, "pointer moved back after human input " + result);
        Console.WriteLine("Physical pointer handoff PASS");
    }

    static async Task VerifyHover(string code, int layout)
    {
        var outside = FreePoint();
        Assert(SetCursorPos(outside.X, outside.Y), "park test pointer");
        await Until(() => Native.Cursor() == outside, "outside list");
        foreach (var prefix in new[] { "Cobalt", "Violet" })
        {
            string label = $"{prefix} {code}";
            string goal = prefix == "Violet" ? "Теперь здесь наведи указатель на фиолетовую строку." :
                layout == 0 ? "Здесь задержи мышь над кобальтовым образцом." :
                "В этом окне указатель нужен на синей строке.";
            int start = JournalLines().Length;
            string result = await WidgetRequest(goal, MouseReply("hover", prefix));
            PostMessageW(handle, 0x806e, 2, 0);
            await Until(() => JournalLines().Skip(start).Any(s => s.StartsWith("dwell ")), "row dwell");
            var log = MouseEvents(start, result);
            string sample = log.Single(s => s.StartsWith("dwell "));
            Assert(result.Contains(label) && sample.StartsWith($"dwell {label} ") &&
                long.Parse(sample.Split(' ')[^1]) >= Native.HoverTime() && !log.Any(l => l.StartsWith("down ")),
                "pointer dwell " + label + " " + sample);
            if (prefix == "Cobalt")
                Assert(log.Contains("hover " + label), "no hover after entering the list");
        }
    }

    static async Task MouseTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Input], Cloud = new(),
            Transfer = new(Transfer.Warn, 150, 100), Exclusions = [] });
        host.Activate();
        for (int layout = 0; layout < 2; layout++)
        {
            host.Switch(Display.All()[layout % Display.All().Length]);
            string code = await MouseScene(layout);
            string label = "Cobalt " + code;
            await VerifyHover(code, layout);

            int n = JournalLines().Length;
            string menu = await WidgetRequest(layout == 0 ? "Вызови контекстное меню у синего образца в этом окне." :
                "Здесь вызови действия для кобальтовой строки правой кнопкой.", MouseReply("context"), true);
            var events = MouseEvents(n, menu);
            Assert(menu.Contains("открылось меню") && menu.Contains(label) && events.Contains("opened menu " + code) &&
                events.Where(l => l.StartsWith("down ")).SequenceEqual(["down Right " + label]), "wrong context");
            await DismissPopup();

            n = JournalLines().Length;
            string activated = await WidgetRequest(layout == 0 ? "В этом окне двойным щелчком открой строку с кобальтом." :
                "Здесь запусти действие по умолчанию для синего образца.", MouseReply("double", expected: "Opened"), true);
            events = MouseEvents(n, activated);
            Assert(activated.Contains("Opened · " + label) && events.Count(l => l == "double " + label) == 1 &&
                events.Count(l => l == "down Left " + label) == 2, "wrong double click");
            n = JournalLines().Length;
            var branch = await WidgetRequest("В этом окне раскрой полку двойным нажатием.", MouseReply("double", "Shelf"), true);
            Assert(MouseEvents(n, branch).Contains("opened tree Shelf " + code) && branch.Contains("Ветка"), "tree double");
            Console.WriteLine($"Mouse layout {layout} PASS");
        }
        await CheckMouseAccess();
        await MoveAwayWhileHovering();
        await CheckMouseDenials();
        await CheckMouseChanges();
        await CheckMouseTakeover();
        host.Command(LocalCommand.End);
    }
}
