using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    Task<Report> Arrange(Job job, WindowLayout layout, ListedWindow window, ListedWindow? reference,
        WindowChange change, Consequence impact) =>
        new Arrangement(this, job, layout, window, reference, change).Apply(impact);

    sealed class Arrangement(Desktop desk, Job job, WindowLayout layout, ListedWindow window,
        ListedWindow? reference, WindowChange change)
    {
        const string Stale = "Расположение или доступ изменились. Перемещение отменено.";
        readonly Display display = layout.Display;

        bool Current(ListedWindow item, WindowFrame frame) =>
            !desk.closed && desk.Active && !desk.moving && desk.Screen == display &&
            desk.Protection.Revision == layout.Revision && desk.Options.Tools.Contains(Tool.Integration) &&
            layout.Matches(desk.Workspace, item, frame);

        bool InFront()
        {
            if (reference == null || change.Pair) return true;
            var order = desk.Workspace.Applications().Select(a => a.Handle).ToList();
            int first = order.IndexOf(window.App.Handle);
            return first >= 0 && order.IndexOf(reference.App.Handle) > first;
        }

        string Distance(Box box)
        {
            var initial = window.Frame.Visible;
            int value = change.Resize
                ? Math.Abs(box.Width - initial.Width) + Math.Abs(box.Height - initial.Height)
                : Math.Abs(box.Left - initial.Left) + Math.Abs(box.Top - initial.Top);
            string unit = (value % 100) is >= 11 and <= 14 ? "пикселей" :
                (value % 10) switch { 1 => "пиксель", 2 or 3 or 4 => "пикселя", _ => "пикселей" };
            return $"{value} {unit}";
        }

        string Describe(Box? target, Box? second)
        {
            string action = change.Describe;
            if (target is not { } box) return action;
            if (change.Nudge) return $"{action} на {Distance(box)}";
            if (second is { } partner)
            {
                int share = change.Percent ?? 50;
                return $"{action} · {share}% и {100 - share}% · " +
                    $"{box.Width}×{box.Height} и {partner.Width}×{partner.Height}";
            }
            if (change.Resize || change.Tile) return $"{action} · {box.Width}×{box.Height}";
            return action;
        }

        internal async Task<Report> Apply(Consequence impact)
        {
            if (!window.Frame.Supports(change) || change.Pair && reference?.Frame.Supports(change) != true)
                return new("Для такого размещения нужно обычное окно с изменяемым размером. Восстановить окно?", true);
            if (reference?.Frame.State == FrameState.Minimized || !InFront())
                return new("Не вижу, что выбранное окно закрывает второе. Как расположить окна?", true);
            var split = change.Partition(display.Work);
            var first = change.Pair ? split?.First :
                change.Destination(window.Frame.Visible, display.Work, display.Scale, reference?.Frame.Visible);
            var second = split?.Second;
            if (!change.Show && first == null || change.Pair && second == null)
                return new(reference == null || change.Pair ? "Для такого изменения не хватает места в рабочей области." :
                    "Этот сдвиг не освободит больше места в пределах экрана. Расположить окна рядом?", true);
            if (window.Frame.Satisfies(change, first) && (!change.Pair || reference!.Frame.Satisfies(change, second)))
            {
                string satisfied = change.Pair ? "Уже выполнено. " + PairResult() :
                    change.Kind == Placement.Uncover ? "Окна уже не перекрываются." :
                    $"Уже выполнено. Окно «{window.Label}» {change.Outcome}.";
                return Report.Already(satisfied) with
                {
                    Recheck = _ => Task.FromResult(Current(window, window.Frame) && OtherUnchanged())
                };
            }

            string target = window.Label + (reference == null ? "" : $" · {reference.Label}");
            string details = Describe(first, second);
            var operation = new Operation(window.App.Surface, Effect.Arrange, window.App.Surface.Window,
                $"{window.Frame}/{reference?.App.Surface.Window}/{reference?.Frame}", target, details, "", impact);
            var risk = RiskPolicy.Review(operation);
            if (risk.Clarify) return new("Не могу проверить выбранное окно.", true);
            if (change.Pair || risk.RequiresConsent)
            {
                var approval = Review.Groups(job, [operation]).Single();
                if (!await desk.Ask(job, approval, "Изменить размещение окон?")) return Report.Cancelled;
                if (!approval.Consume(job, operation)) return new(Stale, true);
            }

            if (split is { } pair && reference != null) return await PlaceTogether(reference, pair);

            bool OtherUnchanged() => reference == null || Current(reference, reference.Frame) && InFront();
            var moved = await Place(window, first, OtherUnchanged);
            if (moved.Error != null) return moved.Error;
            string distance = change.Nudge || change.Resize ? " на " + Distance(moved.Frame.Visible) : "";
            string message = $"Проверено. Окно «{window.Label}» {change.Outcome}{distance}.";
            if (reference != null) message += moved.Frame.Visible.Overlaps(reference.Frame.Visible)
                ? " Перекрытие уменьшилось, часть второго окна ещё закрыта." : " Окна больше не перекрываются.";
            return Report.Confirmed(message) with
            {
                Recheck = _ => Task.FromResult(Current(window, moved.Frame) && OtherUnchanged())
            };
        }

        string PairResult()
        {
            bool vertical = change.Kind == Placement.Stacked;
            int share = change.Percent ?? 50;
            string order = vertical ? "друг над другом" : "рядом";
            return $"Окна расположены {order}. Первое {(vertical ? "сверху" : "слева")} ({share}%), " +
                $"второе {(vertical ? "снизу" : "справа")} ({100 - share}%). Перекрытия нет.";
        }

        async Task<Report> PlaceTogether(ListedWindow other, (Box First, Box Second) areas)
        {
            // Finish the active window before handing off. This preserves the
            // agreed positions while avoiding a second focus transition.
            var start = (Item: window, Box: areas.First);
            var finish = (Item: other, Box: areas.Second);
            bool reversed = Native.GetForegroundWindow() == other.App.Handle &&
                !desk.Workspace.Allows(window.App, true, Tool.Integration);
            if (reversed) (start, finish) = (finish, start);

            var moved = await Place(start.Item, start.Box, () => Current(finish.Item, finish.Item.Frame));
            if (moved.Error != null) return moved.Error;
            job.Cancellation.ThrowIfCancellationRequested();
            var result = await Place(finish.Item, finish.Box, () => Current(start.Item, moved.Frame));
            if (result.Error != null)
            {
                string partial = reversed ? "Второе окно проверено. Первое проверить не удалось." :
                    "Первое окно проверено. Второе проверить не удалось.";
                return new(partial + " " + result.Error.Text, true);
            }
            if (!Current(start.Item, moved.Frame) || !Current(finish.Item, result.Frame) ||
                moved.Frame.Visible.Overlaps(result.Frame.Visible)) return Report.Unknown;
            return Report.Confirmed(PairResult()) with
            {
                Recheck = _ => Task.FromResult(Current(start.Item, moved.Frame) && Current(finish.Item, result.Frame))
            };
        }

        async Task<Permit?> Acquire(ListedWindow item)
        {
            var app = item.App;
            if (item.Frame.State == FrameState.Minimized)
            {
                // A minimized window has no foreground surface. Restoring it
                // activates it, so the usual foreground handoff is required.
                desk.Control.NeedForeground(job);
                return await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            }
            if (Native.GetForegroundWindow() != app.Handle && (change.Kind is Placement.Maximize or Placement.Restore ||
                !desk.Workspace.Allows(app, true, Tool.Integration)))
                return await desk.Foreground(job, app);
            return await desk.Control.WaitAsync(job, waiting: desk.Waiting);
        }

        async Task<(WindowFrame Frame, Report? Error)> Place(ListedWindow item,
            Box? destination, Func<bool> otherUnchanged)
        {
            var original = item.Frame;
            var app = item.App;
            if (!Current(item, original) || !otherUnchanged()) return (original, new(Stale, true));
            if (original.Satisfies(change, destination)) return (original, null);
            var ready = await Acquire(item);
            if (ready is not { } permit || !Current(item, original) || !otherUnchanged() ||
                original.State != FrameState.Minimized && !desk.Workspace.Allows(app, true, Tool.Integration))
                return (original, new(Stale, true));

            nint foreground = Native.GetForegroundWindow();
            desk.Trace?.Invoke("placement");
            if (!desk.Control.Valid(permit) || Native.AppPid(app.Handle) != app.Pid ||
                !original.Apply(app.Handle, change, destination)) return (original, Report.Unknown);

            // The async call may have only enqueued a message. Never dispatch a
            // second command to test its effect, even if the app rejected the size.
            long deadline = Environment.TickCount64 + 1100;
            while (Environment.TickCount64 < deadline)
            {
                await Task.Delay(20, job.Cancellation);
                if (!desk.Control.Valid(permit) || desk.Screen != display || desk.Protection.Revision != layout.Revision ||
                    !change.Show && Native.GetForegroundWindow() != foreground || !otherUnchanged())
                    return (original, Report.Unknown);
                if (WindowFrame.Read(app.Handle, display) is not { } live || !Current(item, live)) continue;
                if (live.Satisfies(change, destination) || original.State == FrameState.Minimized &&
                    change.Kind == Placement.Restore && live.State == FrameState.Maximized)
                {
                    desk.Trace?.Invoke("placed");
                    return (live, null);
                }
            }
            return (original, Report.Unknown);
        }
    }
}
