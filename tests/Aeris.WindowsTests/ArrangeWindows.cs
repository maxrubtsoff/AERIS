using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Reply ArrangePlan(string value, string target = "active", string reference = "",
        int? pixels = null, bool confirm = false, bool complete = true, int? percent = null)
    {
        var row = new Dictionary<string, object>
        {
            ["action"] = "window", ["target"] = target, ["value"] = value, ["risk"] = "low",
            ["confirm"] = confirm, ["reversible"] = true, ["others"] = false,
            ["reason"] = "Обратимое размещение", ["complete"] = complete
        };
        if (reference != "") row.Add("reference", reference);
        if (pixels != null) row.Add("pixels", pixels.Value);
        if (percent != null) row.Add("percent", percent.Value);
        return PlanReply(row);
    }

    static Reply RequestWindows(PromptSnapshot q)
    {
        Assert(q.Screen == "", "window content before routing " + q.Screen);
        Assert(q.Available.Split(' ').Contains("windows"), "missing inventory " + q.Available);
        return PlanReply(ActionRow("windows", ""));
    }

    static string WindowNumber(PromptSnapshot q, string app)
    {
        Assert(q.Available is "ask answer window" or "ask answer window switch" && !q.Screen.Contains("Фрегат") &&
            !q.Screen.Contains("DO_NOT_DISCLOSE") && !q.Screen.Contains("Альфа"), "unexpected content " + q.Screen);
        var matches = Regex.Matches(q.Screen, @"(?m)^(w\d+) " + Regex.Escape(app) + " ");
        Assert(matches.Count == 1, $"expected one {app} in {q.Screen}");
        return matches.Single().Groups[1].Value;
    }

    static Box VisibleWindow(nint h)
    {
        Assert(Native.ExtendedFrame(h, out var box), "cannot measure DWM frame");
        return box;
    }

    static async Task<string> PlaceRequest(string goal, Func<PromptSnapshot, Reply> action, bool list = false,
        bool? accept = null, Action? intervene = null)
    {
        using var provider = new ScriptedPlanner(list ? [RequestWindows, action] : [action]);
        int mark = events.Count;
        double start = timer.Elapsed.TotalMilliseconds;
        host.Submit(goal);
        await Until(() => !host.Control.Running || host.Pending != null, "placement " + goal);
        Assert(accept.HasValue == (host.Pending != null), $"consent mismatch {host.LastMessage}");
        if (host.Pending != null)
        {
            intervene?.Invoke();
            if (host.Pending != null) host.Respond(host.Pending.Id, accept == true);
        }
        await Until(() => !host.Control.Running, "placement result");
        provider.Verify(list ? 2 : 1);
        string result = host.LastMessage ?? "";
        var trace = events.Skip(mark).Select(e => e.Event).ToList();
        Assert(trace.IndexOf("inspect-controls") < 0 || trace.IndexOf("plan") < trace.IndexOf("inspect-controls"),
            "placement read controls before the model selected access");
        var count = events.Skip(mark).Count(e => e.Event == "placement");
        Console.WriteLine($"placement result (+{timer.Elapsed.TotalMilliseconds - start:F2} ms) {count} · {result}");
        Assert(count <= 2 && events.Skip(mark).Count(e => e.Event == "placed") == count, "unchecked dispatch");
        return result;
    }

    static async Task AdaptiveLayout(Box work, nint back, Func<Task> reset)
    {
        Reply Layout(PromptSnapshot q, string kind, int? percent = null) =>
            ArrangePlan(kind, WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes"), percent: percent);

        await reset();
        var original = VisibleWindow(handle);
        var other = VisibleWindow(back);
        var pointer = Native.Cursor();
        var result = await PlaceRequest("Дай мне видеть черновик целиком, не меняя размеры окон",
            q => Layout(q, "uncover"), true);
        var moved = VisibleWindow(handle);
        Assert(result.Contains("больше не перекрываются") && original.Overlaps(other) && !moved.Overlaps(other) &&
            other == VisibleWindow(back) && moved.Width == original.Width && moved.Height == original.Height &&
            work.Covers(moved) && Native.Cursor() == pointer && Native.GetForegroundWindow() == handle,
            "uncover " + moved + " " + result);
        int distance = moved.Top - original.Top + moved.Left - original.Left;
        int expected = other.Bottom + original.Height <= work.Bottom ? other.Bottom - original.Top : other.Right - original.Left;
        Assert(distance == expected, "unnecessary displacement " + moved);
        int mark = events.Count;
        result = await PlaceRequest("Хочу видеть документ без помех", q => Layout(q, "uncover"), true);
        Assert(result.Contains("уже не перекрываются") && VisibleWindow(handle) == moved &&
            !events.Skip(mark).Any(e => e.Event == "placement"), "repeated move " + result);

        await reset();
        const string goal = "Пусть сверху счета займут сорок процентов, остальное под заметки";
        Reply Stack(PromptSnapshot q) => Layout(q, "stacked", 40);
        int split = work.Top + work.Height * 40 / 100;
        var top = work with { Bottom = split };
        var bottom = work with { Top = split };
        void ReviewStack()
        {
            var proposal = host.Pending!.Items.Single().Payload;
            Assert(proposal.Contains("40% и 60%") && proposal.Contains($"{top.Width}×{top.Height}") &&
                proposal.Contains($"{bottom.Width}×{bottom.Height}"), "incomplete proposal " + proposal);
        }
        await PlaceRequest(goal, Stack, true, false, ReviewStack);
        Assert(VisibleWindow(handle) == original && VisibleWindow(back) == other, "refused layout applied");
        result = await PlaceRequest(goal, Stack, true, true, ReviewStack);
        Assert(result.Contains("друг над другом") && result.Contains("сверху (40%)") &&
            result.Contains("снизу (60%)") && VisibleWindow(handle) == top && VisibleWindow(back) == bottom,
            "stacked " + result + " " + VisibleWindow(handle) + " " + VisibleWindow(back));
        result = await PlaceRequest("Две трети слева отдай счетам, остаток черновику",
            q => Layout(q, "sideBySide", 67), true, true);
        int edge = work.Left + work.Width * 67 / 100;
        Assert(result.Contains("Перекрытия нет") && result.Contains("слева (67%)") &&
            result.Contains("справа (33%)") && VisibleWindow(handle) == (work with { Right = edge }) &&
            VisibleWindow(back) == (work with { Left = edge }), "side by side " + result);

        await reset();
        bool stopped = false;
        void StopAfterFirst(string stage)
        {
            if (stage != "placed" || stopped) return;
            stopped = true;
            host.Command(LocalCommand.Stop);
        }
        host.Trace += StopAfterFirst;
        try { await PlaceRequest(goal, Stack, true, true); }
        finally { host.Trace -= StopAfterFirst; }
        await Task.Delay(170);
        Assert(stopped && VisibleWindow(handle) == top && VisibleWindow(back) == other, "late second movement");
        // A manual change of the second window invalidates the consent for the pair.
        // Do not move it after approval or report an unverified arrangement.
        await reset();
        void NarrowOther()
        {
            Assert(Native.Pid(back) == Environment.ProcessId, "unexpected second window");
            Assert(Native.SetWindowPos(back, 0, 0, 0, 780, 430, 0x16), "manual resize");
            Assert(VisibleWindow(back) != other, "second window did not change");
        }
        result = await PlaceRequest(goal, Stack, true, true, NarrowOther);
        Assert(!result.Contains("Перекрытия нет") && VisibleWindow(handle) == original &&
            VisibleWindow(back) != bottom, "stale second frame accepted");
        await reset();
        int placed = 0;
        void AfterFirst(string stage)
        {
            if (stage == "placed" && ++placed == 1) NarrowOther();
        }
        host.Trace += AfterFirst;
        try { result = await PlaceRequest(goal, Stack, true, true); }
        finally { host.Trace -= AfterFirst; }
        Assert(placed == 1 && VisibleWindow(handle) == top && VisibleWindow(back) != bottom &&
            result.Contains("Первое окно проверено") && !result.Contains("Перекрытия нет"), "partial result " + result);
        Console.WriteLine("Uncover, proportions, stale pair, partial change and Stop between windows PASS");
    }

    static async Task ForegroundPair(Box work, nint back, Func<Task> reset)
    {
        var options = host.Options;
        host.Configure(options with { Transfer = new(Transfer.Explicit, 180, 130) });
        try
        {
            foreach (bool stop in new[] { true, false })
            {
                await reset();
                var behind = VisibleWindow(back);
                var front = VisibleWindow(handle);
                using var provider = new ScriptedPlanner(RequestWindows, q => ArrangePlan("sideBySide",
                    WindowNumber(q, "aerisnotes"), WindowNumber(q, "invoices")));
                host.Submit("Пусть слева будет документ, рядом счета");
                await Until(() => host.Pending != null || !host.Control.Running, "approval for both");
                Assert(host.Pending != null && behind == VisibleWindow(back) && front == VisibleWindow(handle),
                    "movement before pair approval");
                host.Respond(host.Pending!.Id, true);
                await Until(() => host.Control.State().State == WaitReason.NeedPermission, "need foreground");
                await Task.Delay(380);
                Assert(VisibleWindow(handle) == (work with { Left = work.Center.X }) &&
                    VisibleWindow(back) == behind && Native.GetForegroundWindow() == handle,
                    "accessible window pending or second window taken too soon");
                provider.Verify(2);
                long activity = host.InputEpoch;
                host.Command(stop ? LocalCommand.Stop : LocalCommand.Grant);
                if (!stop)
                {
                    await Until(() => !host.Control.Running || host.Control.State().State == WaitReason.NeedPermission,
                        "focus or activity during handoff");
                    if (host.Control.Running)
                    {
                        Assert(host.InputEpoch != activity && VisibleWindow(back) == behind &&
                            VisibleWindow(handle) == (work with { Left = work.Center.X }),
                            "unexplained second grant or movement during handoff");
                        await Task.Delay(180);
                        Assert(host.Control.State().State == WaitReason.NeedPermission && VisibleWindow(back) == behind,
                            "placement before fresh explicit grant");
                        host.Command(LocalCommand.Grant);
                        Console.WriteLine("Re-granted after untagged activity during activation");
                    }
                }
                await Until(() => !host.Control.Running, "finish after transfer");
                await Task.Delay(130);
                Assert(VisibleWindow(back) == (stop ? behind : work with { Right = work.Center.X }) &&
                    VisibleWindow(handle) == (work with { Left = work.Center.X }) &&
                    (stop ? host.LastMessage!.StartsWith("Остановлено") : host.LastMessage!.Contains("Перекрытия нет")),
                    "wrong result after handoff " + host.LastMessage);
            }
        }
        finally { host.Configure(options); }
        Console.WriteLine("Explicit handoff and Stop while waiting PASS");
    }

    // Characterize activity while an accessibility provider activates a window.
    // Count only non-AERIS events. Do not collect codes, coordinates or content.
    static async Task ActivationActivity()
    {
        host.Switch(Display.All()[0]);
        host.Activate();
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "focus target");
        var draft = host.Drafts.Single();
        var target = draft.Hwnd();
        Assert(Native.Pid(target) == Environment.ProcessId, "wrong process");
        bool Owned() => Native.GetForegroundWindow() == handle && Native.Pid(handle) == fixture.Id &&
            Native.Pid(target) == Environment.ProcessId;
        try
        {
            for (int i = 0; i < 12; i++)
            {
                await FocusFixture();
                await Task.Delay(150);
                long before = host.InputEpoch;
                bool direct = i % 2 == 0;
                Assert(Owned(), "unexpected foreground before focus");
                bool accepted = direct ? Native.SetForegroundWindow(target) :
                    await Task.Run(() => Accessible.RequestFocus(target, Owned));
                bool immediate = Native.GetForegroundWindow() == target;
                long onReturn = host.InputEpoch;
                await Task.Delay(150);
                bool active = Native.GetForegroundWindow() == target;
                Assert(Owned() || active, "unexpected foreground after focus");
                Console.WriteLine($"Activation {i} {(direct ? "direct" : "automation")} accepted {accepted} " +
                    $"immediate {immediate} active {active} activity {onReturn - before} late {host.InputEpoch - onReturn}");
            }
        }
        finally
        {
            draft.Discard = true;
            draft.Close();
            host.Command(LocalCommand.End);
        }
    }

    static async Task ArrangeWindows()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 140, 0) });
        host.Activate();
        host.Submit("Создай черновик");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "window behind");
        var draft = host.Drafts[0];
        var back = draft.Hwnd();
        draft.Editor.Text = "DO_NOT_DISCLOSE";
        foreach (var display in Display.All())
        {
            host.Switch(display);
            var work = display.Work;
            void Move(nint h, int x, int y, int width, int height)
            {
                Assert(Native.Pid(h) == (h == handle ? fixture.Id : Environment.ProcessId), "window owner");
                Assert(Native.SetWindowPos(h, 0, work.Left + x, work.Top + y, width, height, 0x14), "fixture move");
            }
            async Task Reset()
            {
                Move(back, 320, 70, 940, 470);
                Move(handle, 420, 230, 930, 520);
                await FocusFixture();
                await Task.Delay(280);
                Assert(display.Bounds.Covers(VisibleWindow(handle)) && display.Bounds.Covers(VisibleWindow(back)),
                    "wrong monitor " + VisibleWindow(handle) + " " + VisibleWindow(back));
            }
            // Exercise explicit transfer before any automatic switch has already
            // activated this process and changed the foreground conditions.
            await ForegroundPair(work, back, Reset);
            await Reset();
            Console.WriteLine($"Window setup {display.Scale} {VisibleWindow(handle)} {VisibleWindow(back)}");
            var before = VisibleWindow(handle);
            var other = VisibleWindow(back);
            var pointer = Native.Cursor();
            Reply Down(PromptSnapshot q) => ArrangePlan("down", WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes"));
            var result = await PlaceRequest("Сделай окно со счетами немного пониже, оно заслоняет документ", Down, true);
            int shift = (int)Math.Round(64 * display.Scale);
            var expected = before with { Top = before.Top + shift, Bottom = before.Bottom + shift };
            Assert(result.Contains("Перекрытие уменьшилось") && VisibleWindow(handle) == expected &&
                VisibleWindow(handle).Clip(other).Area < before.Clip(other).Area && VisibleWindow(back) == other &&
                Native.Cursor() == pointer && Native.GetForegroundWindow() == handle, "overlap " + result + " " + VisibleWindow(handle));

            result = await PlaceRequest("Мне бы ещё полоску сверху освободить", q =>
            {
                Assert(q.Screen == "" && q.Available.Split(' ').Contains("window"), "unexpected initial contents");
                return ArrangePlan("down", pixels: 29);
            });
            Assert(result.Contains("29 пикс") && VisibleWindow(handle) == (expected with { Top = expected.Top + 29,
                Bottom = expected.Bottom + 29 }), "physical " + result);
            before = VisibleWindow(handle);
            result = await PlaceRequest("Мне не хватает места в ширину", _ => ArrangePlan("wider", pixels: 75));
            Assert(result.StartsWith("Проверено") && result.Contains("75 пикселей") &&
                VisibleWindow(handle) == (before with { Right = before.Right + 75 }), "wider " + result);

            before = VisibleWindow(handle);
            result = await PlaceRequest("Перетащи всё окно на 31 пиксель вправо", q =>
            {
                Assert(q.Screen == "" && q.Available.Split(' ').Contains("window"), "window command swallowed by drag");
                return ArrangePlan("right", pixels: 31);
            });
            Assert(result.Contains("31 пиксель.") && VisibleWindow(handle) == (before with
                { Left = before.Left + 31, Right = before.Right + 31 }) && Native.Cursor() == pointer, "window drag " + result);

            before = VisibleWindow(handle);
            result = await PlaceRequest("Хочу видеть справа и слева одинаковые поля", _ => ArrangePlan("center"));
            Assert(result.StartsWith("Проверено") && Math.Abs(VisibleWindow(handle).Center.X - work.Center.X) <= 1 &&
                Math.Abs(VisibleWindow(handle).Center.Y - work.Center.Y) <= 1 && VisibleWindow(handle).Width == before.Width, "center " + result);
            before = VisibleWindow(handle);
            result = await PlaceRequest("Прочитай, что мне советуют", _ => ArrangePlan("minimize"));
            Assert(VisibleWindow(handle) == before && !Native.IsIconic(handle) && result.Contains("рамки"), "read escalated");
            result = await PlaceRequest("Пусть будут на одном уровне", _ => ArrangePlan("right", confirm: true), accept: false);
            Assert(result.Contains("отменено") && VisibleWindow(handle) == before, "declined relocation " + result);
            result = await PlaceRequest("Выровняй по краю", _ => ArrangePlan("rightHalf", confirm: true), accept: true,
                intervene: () => Move(handle, 420, 230, 930, 520));
            Assert(!result.StartsWith("Проверено") && VisibleWindow(handle).Left < work.Center.X - 100, "stale placement " + result);

            await Reset();
            before = VisibleWindow(handle);
            other = VisibleWindow(back);
            result = await PlaceRequest("Убери со страницы помеху", q =>
                ArrangePlan("up", WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes")), true);
            Assert(result.Contains("не освободит") && VisibleWindow(handle) == before && VisibleWindow(back) == other, "worse overlap " + result);
            result = await PlaceRequest("Смести на 3000 точек", _ => ArrangePlan("up", pixels: 3000));
            Assert(result.Contains("не хватает места") && VisibleWindow(handle) == before, "crossed the display");

            result = await PlaceRequest("Дай максимум места", _ => ArrangePlan("maximize"));
            Assert(result.StartsWith("Проверено") && Native.IsZoomed(handle), "maximize " + result);
            result = await PlaceRequest("Верни первоначальный вид", _ => ArrangePlan("restore"));
            Assert(result.StartsWith("Проверено") && !Native.IsZoomed(handle) && VisibleWindow(handle) == before, "restore " + result);

            result = await PlaceRequest("Убери пока в панель", _ => ArrangePlan("minimize"));
            Assert(result.StartsWith("Проверено") && Native.IsIconic(handle), "minimize " + result);
            await FocusOwned(back, Environment.ProcessId);
            result = await PlaceRequest("Покажи снова счета", q => ArrangePlan("restore", WindowNumber(q, "invoices")), true);
            Assert(result.StartsWith("Проверено") && VisibleWindow(handle) == before, "unminimize " + result);

            await Reset();
            result = await PlaceRequest("Нужно сравнить оба рядом", q =>
                ArrangePlan("sideBySide", WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes")), true, true);
            Assert(result.Contains("Перекрытия нет") && VisibleWindow(handle) == (work with { Right = work.Center.X }) &&
                VisibleWindow(back) == (work with { Left = work.Center.X }), "pair " + result + " " + VisibleWindow(handle) + " " + VisibleWindow(back));

            await AdaptiveLayout(work, back, Reset);
            foreach (var (value, region, left, top, right, bottom) in new[]
            {
                ("leftHalf", "левую половину", 0, 0, 1, 2), ("rightHalf", "правую половину", 1, 0, 2, 2),
                ("topHalf", "верхнюю половину", 0, 0, 2, 1), ("bottomHalf", "нижнюю половину", 0, 1, 2, 2),
                ("topLeft", "верхнюю левую четверть", 0, 0, 1, 1), ("topRight", "верхнюю правую четверть", 1, 0, 2, 1),
                ("bottomLeft", "нижнюю левую четверть", 0, 1, 1, 2), ("bottomRight", "нижнюю правую четверть", 1, 1, 2, 2)
            })
            {
                await Reset();
                var area = new Box(work.Left + left * work.Width / 2, work.Top + top * work.Height / 2,
                    work.Left + right * work.Width / 2, work.Top + bottom * work.Height / 2);
                for (int repeat = 0; repeat < 2; repeat++)
                {
                    int mark = events.Count;
                    result = await PlaceRequest($"Займи этим окном {region} рабочей области.", _ => ArrangePlan(value));
                    Assert(VisibleWindow(handle) == area && result.Contains(region) &&
                        events.Skip(mark).Count(e => e.Event == "placement") == 1 - repeat, value + " " + result);
                }
            }
            await Reset();
            before = VisibleWindow(handle);
            other = VisibleWindow(back);
            result = await PlaceRequest("Наведи порядок", _ => ArrangePlan("center", confirm: true), accept: true,
                intervene: () => host.Command(LocalCommand.Stop));
            Assert(VisibleWindow(handle) == before && !host.Control.Running, "late change after Stop");
            await FocusFixture();
            result = await PlaceRequest("Мне бы побольше пространства", q =>
            {
                Move(handle, 420, 345, 930, 520);
                return ArrangePlan("leftHalf", WindowNumber(q, "invoices"));
            }, true);
            Assert(!result.StartsWith("Проверено") && VisibleWindow(handle).Top == work.Top + 345, "late decision after manual change");
            await Reset();
            var settings = host.Options;
            host.Configure(settings with { Background = new() { ["aerisnotes"] = Access.Background } });
            result = await PlaceRequest("Пусть рукопись пока постоит у левого края", q =>
                ArrangePlan("leftHalf", WindowNumber(q, "aerisnotes")), true);
            Assert(result.StartsWith("Проверено") && Native.GetForegroundWindow() == handle && VisibleWindow(handle) == before &&
                VisibleWindow(back) == (work with { Right = work.Center.X }), "background " + result);
            host.Configure(settings with { Exclusions = [new(ExclusionType.Application, "aerisnotes")] });
            result = await PlaceRequest("Нужны заметки", q =>
            {
                Assert(!q.Screen.Contains("aerisnotes") && !q.Screen.Contains("DO_NOT_DISCLOSE"), "excluded window");
                return ArrangePlan("down", "w2");
            }, true);
            Assert(result.Contains("однозначно") && VisibleWindow(handle) == before, "invalid target resolved");
            host.Configure(settings with { Tools = [Tool.Automation] });
            result = await PlaceRequest("Пристрой над остальными", q =>
            {
                Assert(!q.Available.Split(' ').Contains("window"), "disabled tool offered");
                return ArrangePlan("topHalf");
            });
            Assert(result == Desktop.NoTools && VisibleWindow(handle) == before, "disabled tool executed");
            host.Configure(settings);
            if (display.Primary)
            {
                host.Submit("Создай черновик");
                await Until(() => !host.Control.Running && host.Drafts.Count == 2, "second draft");
                var twin = host.Drafts[1];
                await FocusFixture();
                await Task.Delay(250);
                result = await PlaceRequest("Дай мне место для пометок", q =>
                {
                    var candidates = Regex.Matches(q.Screen, @"(?m)^(w\d+) aerisnotes ");
                    Assert(candidates.Count == 2 && !q.Screen.Contains("Новый документ"), "hidden background titles " + q.Screen);
                    return ArrangePlan("rightHalf", candidates[0].Groups[1].Value);
                }, true);
                Assert(result.Contains("однозначно") && VisibleWindow(back) == (work with { Right = work.Center.X }), "duplicate accepted");
                twin.Close();
            }
            Console.WriteLine($"Window layout PASS: DPI {display.Scale}, nudge {shift}, physical, bounds, stale, show, pair");
        }
        draft.Discard = true;
        draft.Close();
        host.Command(LocalCommand.End);
    }
}
