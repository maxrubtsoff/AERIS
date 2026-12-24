using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    bool MouseAvailable => Options.Tools.Contains(Tool.Automation) && Options.Tools.Contains(Tool.Input);

    static bool MatchesMouseTarget(Inspection s, Fact target, Pixel point)
    {
        if (At(s, point) is { } hit)
            return hit.Id == target.Id ||
                target.Kind is "ListItem" or "DataItem" or "TreeItem" &&
                target.Rect.Covers(hit.Rect) && !hit.Protected;
        if (target.Kind is not ("ListItem" or "DataItem" or "TreeItem")) return false;
        var hits = s.Elements.Where(e => e.Rect.Contains(point)).ToArray();
        return hits.Any(e => e.Id == target.Id) &&
            hits.All(e => !e.Protected && (e.Id == target.Id || target.Rect.Covers(e.Rect) || e.Rect.Covers(target.Rect)));
    }

    Task<Report> UseMouse(Job job, Step step, View view)
    {
        if (!MouseAvailable || view.Controls is not { } state || step.Mouse is not { } operation)
            return Task.FromResult(new Report(NoTools, true));
        if (Unrestricted && state.Choice(step.Target) is { } directItem)
            return UseMouseDirect(job, directItem, operation);
        if (view.Window == null) return Task.FromResult(new Report(NoTools, true));
        if (state.Choice(step.Target) is not { } item || !MatchesMouseTarget(state, item, item.Rect.Center) ||
            item.Help.Contains(Privacy.Hidden) || RiskPolicy.MayChangeData(item.Help) ||
            MouseSite.Locate(view.Window, item) is not { } site)
            return Task.FromResult(new Report("Не нашёл однозначной безопасной цели для мыши.", true));
        if (operation != MouseOperation.Hover && Native.ButtonsSwapped)
            return Task.FromResult(new Report("Кнопки мыши поменяны местами. Оставил нажатие вам.", true));
        return new MouseTurn(this, job, view, step, operation, site, state, item).Run();
    }

    async Task<Report> UseMouseDirect(Job job, Fact item, MouseOperation operation)
    {
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        var sent = Input.ClickDirect(permit, item.Rect.Center, operation);
        if (sent == Dispatch.Blocked) return Report.NotStarted("Ввод мышью не был выполнен.");
        Trace?.Invoke("mouse-direct");
        await Task.Delay(120, job.Cancellation);
        return Report.Confirmed(operation switch
        {
            MouseOperation.Hover => $"Указатель на «{item.Label}».",
            MouseOperation.Context => $"Открыл контекстное меню для «{item.Label}».",
            _ => $"Дважды нажал «{item.Label}»."
        });
    }

    sealed class MouseTurn(Desktop desk, Job job, View view, Step step, MouseOperation operation,
        MouseSite site, Inspection initial, Fact item)
    {
        readonly long revision = desk.screenRevision;
        bool pressed;
        AppWindow Window => site.Window;

        bool Allowed() => desk.Workspace.Allows(Window) && desk.Workspace.Allows(Window, true, Tool.Input);
        bool Current() => desk.screenRevision == revision && desk.Matches(view) && Allowed() &&
            Window.PageBounds?.Covers(item.Rect) != false;
        bool Bound(Permit permit) => desk.Control.Valid(permit) && Current() && site.UnderPointer();

        async Task<Inspection?> Snapshot() => await Read(job, () => Allowed()
            ? Inspection.Read(Window, view.Screen, job.Cancellation) : null);

        bool SameTarget(Inspection state) => state.Caption == initial.Caption &&
            state.Elements.SingleOrDefault(f => f.Id == item.Id && !f.Protected) is { } current &&
            current.Kind == item.Kind && current.Label == item.Label &&
            current.Help == item.Help && current.Rect == item.Rect &&
            MatchesMouseTarget(state, current, site.Point) &&
            MouseSite.Locate(Window, current) == site;

        Operation Proposal() => new(Window.Surface, operation == MouseOperation.Hover ? Effect.Highlight : Effect.Press,
            item.Id, $"{initial.Version}/{item.Rect}/{site.Child}", $"{initial.Caption} — {item.Label}",
            operation switch
            {
                MouseOperation.Hover => "Навести мышь без нажатия.",
                MouseOperation.Context => "Нажать правую кнопку. Может открыться меню.",
                _ => "Дважды нажать левую кнопку. Программа может открыть объект или выполнить действие по умолчанию."
            }, item.Help, step.Impact);

        internal async Task<Report> Run()
        {
            try
            {
                if (!Current()) return new(Excluded, true);
                if (operation == MouseOperation.Double &&
                    !await Read(job, () => Allowed() && MouseSite.SingleItem(initial, item, Window.Handle)))
                    return new("Для двойного щелчка нужна отдельная строка или узел с одиночным выбором.", true);
                if (!Current()) return new(Changed, true);
                var proposal = Proposal();
                var risk = RiskPolicy.Review(proposal);
                Review? approval = null;
                if (risk.RequiresConsent)
                {
                    approval = Review.Groups(job, [proposal]).Single();
                    if (!await desk.Ask(job, approval, $"Переместить мышь к «{item.Label}»? {risk.Reason}", item.Rect))
                        return Report.Cancelled;
                }

                var permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                if (!Current()) return new(Changed, true);
                desk.Mark(Inspection.AsTarget(Window.Handle, item), "", true);
                if (await Snapshot() is not { } before || !Current() || before.Version != initial.Version ||
                    !SameTarget(before) || approval?.Consume(job, proposal) == false) return new(Changed, true);
                desk.Trace?.Invoke("mouse-move");
                if (!desk.Input.Point(permit, Window.Handle, site.Child, site.Point, MouseOperation.Hover))
                    return new(Changed, true);
                var result = operation == MouseOperation.Hover ? await Hover(permit) : await Press(permit);
                if (result.Verified) desk.Trace?.Invoke("verified");
                return result;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or
                COMException or TimeoutException or ElementNotEnabledException)
            {
                desk.Trace?.Invoke("mouse-" + ex.GetType().Name);
                return pressed ? Report.Unknown : new(Changed, true);
            }
            finally { desk.ClearMark(); }
        }

        async Task<Report> Hover(Permit permit)
        {
            long until = Environment.TickCount64 + Math.Max(100u, Native.HoverTime()) + 40;
            do
            {
                await Task.Delay(35, job.Cancellation);
                if (!Bound(permit)) return Report.Unknown;
            } while (Environment.TickCount64 < until);
            if (await Snapshot() is not { } live || !Bound(permit) || !SameTarget(live)) return Report.Unknown;
            return Report.Confirmed($"Указатель на «{item.Label}». Кнопки не нажимал.");
        }

        async Task<Report> Press(Permit permit)
        {
            // Moving onto an element can reveal a different control under the pointer.
            await Task.Delay(30, job.Cancellation);
            if (!Bound(permit) || await Snapshot() is not { } live || live.Version != initial.Version ||
                !SameTarget(live) || !Bound(permit)) return new(Changed, true);
            bool menu = operation == MouseOperation.Context;
            var popups = menu ? site.Popups() : null;
            desk.Trace?.Invoke("mouse-down");
            long deadline = Environment.TickCount64 + Native.GetDoubleClickTime();
            pressed = true;
            if (!Bound(permit) || !desk.Input.Point(permit, Window.Handle, site.Child, site.Point, operation))
                return Report.Unknown;
            if (menu) return await Menu(permit, popups!);

            desk.Trace?.Invoke("mouse-first");
            await Task.Delay(25, job.Cancellation);
            if (!Bound(permit) || await Snapshot() is not { } between || !SameTarget(between) ||
                between.Elements.SingleOrDefault(f => f.Id == item.Id)?.Selected != true || !OnlySelectionChanged(live, between) ||
                !Bound(permit) || !desk.Input.Point(permit, Window.Handle, site.Child, site.Point, operation, deadline))
                return Report.Unknown;
            desk.Trace?.Invoke("mouse-second");
            return await DefaultResult(permit, between);
        }

        async Task<Report> Menu(Permit permit, HashSet<nint> before)
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(50, job.Cancellation);
                if (!Current() || !desk.Control.Valid(permit)) return Report.Unknown;
                if (await Read(job, () => site.OpenedMenu(before, desk.Workspace, view.Screen)) &&
                    Current() && desk.Control.Valid(permit))
                    return Report.Confirmed($"У «{item.Label}» открылось меню. Пункт не выбирал.") with { Speak = true };
            }
            return Report.Unknown;
        }

        static bool OnlySelectionChanged(Inspection before, Inspection after)
        {
            if (before.Elements.Length != after.Elements.Length) return false;
            foreach (var (a, b) in before.Elements.Zip(after.Elements))
            {
                if (a.Id != b.Id || a.Kind != b.Kind || a.Label != b.Label || a.Rect != b.Rect ||
                    a.Help != b.Help || a.Enabled != b.Enabled || a.Protected != b.Protected || a.Expanded != b.Expanded) return false;
                if (a.Value != b.Value && (a.Selected == null || b.Selected == null || a.Selected == b.Selected))
                    return false;
            }
            return true;
        }

        async Task<Report> DefaultResult(Permit permit, Inspection before)
        {
            var old = before.Elements.Select(f => f.Label).ToArray();
            for (int attempt = 0; attempt < 8; attempt++)
            {
                await Task.Delay(65, job.Cancellation);
                if (!Current() || !desk.Control.Valid(permit) || await Snapshot() is not { } after ||
                    !Current() || !desk.Control.Valid(permit)) return Report.Unknown;
                var status = after.Elements.Where(f => f.Kind is "Text" or "StatusBar" && !f.Protected)
                    .Select(f => f.Label).ToArray();
                if (step.Expect.Length > 0 && StatusEvidence.Confirm(step.Expect, old, status) is { } line &&
                    ScreenQuote.Contains(line, item.Label))
                    return Report.Confirmed($"В окне появилось «{desk.HideLocalPaths(line)}».", line);
                if (step.Expect.Length == 0 && item.Kind == "TreeItem" &&
                    after.Elements.SingleOrDefault(f => f.Id == item.Id) is { } fresh &&
                    before.Elements.SingleOrDefault(f => f.Id == item.Id)?.Expanded is { } prior && fresh.Expanded is { } expanded && prior != expanded)
                    return Report.Confirmed($"Ветка «{item.Label}» {(expanded ? "раскрыта" : "свёрнута")}.");
                if (step.Expect.Length == 0 && (after.Caption != before.Caption ||
                    !after.Elements.Any(f => f.Id == item.Id) && after.Version != before.Version && !OnlySelectionChanged(before, after)))
                    return Report.Confirmed($"После двойного щелчка по «{item.Label}» окно обновилось.");
            }
            return Report.Unknown;
        }
    }
}
