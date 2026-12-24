using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed record PointedControl(Pointer Point, string Key, Box Rect, string Version, long Revision, long Rules);

    bool Matches(PointedControl point, AppWindow window, Target? target, Inspection inspection) =>
        point.Revision == screenRevision && point.Rules == Protection.Revision && AtRecordedPoint(point.Point, window) &&
        target?.Key == point.Key && target.Rect == point.Rect && inspection.Version == point.Version &&
        At(inspection, new(point.Point.X, point.Point.Y))?.Id == point.Key;

    bool AtRecordedPoint(Pointer point, AppWindow window)
    {
        var xy = new Pixel(point.X, point.Y);
        return Screen.Handle == point.Display && Screen.Bounds.Contains(xy) && point.Source == window.Surface &&
            Native.GetWindowRect(window.Handle, out var rect) && rect.Left == point.Left && rect.Top == point.Top &&
            window.PageBounds?.Contains(xy) != false && Native.TopAt(xy) == window.Handle &&
            Workspace.Identify(window.Handle) == window && Workspace.Visible(window);
    }

    static Fact? At(Inspection state, Pixel point)
    {
        var hits = state.Elements.Where(e => e.Rect.Contains(point))
            .OrderBy(e => (long)e.Rect.Width * e.Rect.Height).Take(2).ToArray();
        if (hits.Length == 0 || hits[0].Protected || hits.Length == 2 && !hits[1].Rect.Covers(hits[0].Rect))
            return null;
        return hits.Length == 2 && hits[0].Rect == hits[1].Rect ? null : hits[0];
    }

    async Task<Report> Gesture(Job job, Pointing gesture, string body, SpokenWord[] words, Consequence? forecast = null)
    {
        const string retry = "Повторите голосом и задержите указатель на каждом объекте во время слова.";
        bool drag = gesture.Action == PointerAction.Drag;
        var display = Screen;
        var memory = Observer.Memory;
        var match = gesture.Bind(body, words, memory, display.Handle);
        if (match == null) return new(retry, true);
        var source = match.From.Position;
        var end = match.To?.Position ?? source;
        var earlier = memory.ObjectAt(source, match.From.Time);
        var from = new Pixel(source.X, source.Y);
        var to = new Pixel(end.X, end.Y);
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        var window = Workspace.Identify(Native.TopAt(from));
        if (gesture.Action == PointerAction.Identify && earlier != null && source.Source is { } seen &&
            Protection.Allows(seen) && (window == null || !AtRecordedPoint(source, window)))
            return new("В момент реплики под указателем было «" + Short(earlier.Text, 240) + "».", true);
        if (window == null || !AtRecordedPoint(source, window) || !AtRecordedPoint(end, window) ||
            window.Handle != Native.GetForegroundWindow())
            return new("Указанные точки должны оставаться в одном доступном окне рабочего экрана.", true);
        if (!Options.Tools.Contains(Tool.Automation)) return new("Для проверки объектов включите UI Automation.", true);
        if (!Workspace.Allows(window)) return new(Excluded);
        var before = await Read(job, () => Inspection.Read(window, display, job.Cancellation));
        if (!Control.Valid(permit) || !Workspace.Allows(window) ||
            !AtRecordedPoint(source, window) || !AtRecordedPoint(end, window)) return new(Changed, true);
        var a = At(before, from);
        var b = At(before, to);
        if (a == null || b == null || !a.Enabled || !b.Enabled || string.IsNullOrWhiteSpace(a.Label + a.Value))
            return new("Не удалось однозначно определить объект под курсором.", true);
        var label = Short($"{a.Label} {a.Value}".Trim(), 160);
        static bool Conflicts(ScreenLine? prior, Fact current)
        {
            if (prior == null) return false;
            string seen = Commands.Normalize(prior.Text);
            return seen != Commands.Normalize(current.Label) &&
                seen != Commands.Normalize($"{current.Label} {current.Value}");
        }
        if (Conflicts(earlier, a) || match.To is { } dest && Conflicts(memory.ObjectAt(end, dest.Time), b))
            return new("Объект под указателем изменился. Укажите его ещё раз.", true);
        if (!drag)
        {
            if (gesture.Action == PointerAction.Press)
            {
                if (a.Label.Length == 0 || before.Elements.Count(x => x.Label == a.Label) != 1) return new(retry, true);
                if (Scope.Sending(a.Label) || RiskPolicy.MayChangeData($"{a.Label} {a.Help}"))
                    return new("Назовите действие явно и уточните, что можно изменить.", true);
                return await Act(job, new(Intent.Click, a.Label), forecast,
                    pointed: new(source, a.Id, a.Rect, before.Version, screenRevision, Protection.Revision));
            }
            Illustrate(a.Rect, a.Label, false);
            return new(label, true);
        }
        if (!Options.Tools.Contains(Tool.Input)) return new(NoTools, true);
        if (from == to || a == b) return new("Укажите другой объект назначения.", true);
        if (string.IsNullOrWhiteSpace(b.Label + b.Value)) return new(retry, true);
        string destination = Short($"{b.Label} {b.Value}".Trim(), 140);
        var step = new Operation(window.Surface, Effect.Drag, $"{a.Id}/{b.Id}",
            $"{before.Version}/{from}/{to}", before.Caption, $"{label} → {destination}",
            $"{a.Kind} {b.Kind} {label} {destination} {a.Help} {b.Help}", forecast);
        var review = Review.Groups(job, [step]).Single();
        if (!await Ask(job, review, "Перетащить объект между указанными точками?")) return Report.Cancelled;
        permit = await Control.WaitAsync(job, waiting: Waiting);
        bool InsideWindow(Pixel p) => Screen == display && Workspace.Allows(window, true, Tool.Input) &&
            display.Bounds.Contains(p) && window.PageBounds?.Contains(p) != false && Native.TopAt(p) == window.Handle;
        if (!AtRecordedPoint(source, window) || !AtRecordedPoint(end, window) ||
            !Workspace.Allows(window) || !InsideWindow(from) || !InsideWindow(to))
            return new(Changed, true);
        var current = await Read(job, () => Inspection.Read(window, display, job.Cancellation));
        if (!Control.Valid(permit) || current.Version != before.Version || At(current, from) != a || At(current, to) != b ||
            !review.Consume(job, step)) return new(Changed, true);
        Trace?.Invoke("drag");
        bool sent = await Input.Drag(permit, window.Handle, from, to, InsideWindow);
        if (!sent) return new("Перетаскивание прервано. Проверьте положение объекта.", true);
        await Task.Delay(140, job.Cancellation);
        if (!Workspace.Allows(window)) return Report.Unknown;
        var after = await Read(job, () => Inspection.Read(window, display, job.Cancellation));
        // A copy, a neighbouring item with the same label, or a rebuilt control
        // without its original identity cannot prove a move.
        if (Workspace.Allows(window) && At(after, to) is { } placed && placed.Id == a.Id &&
            placed.Label == a.Label && placed.Value == a.Value && !placed.Rect.Contains(from) &&
            after.Elements.Count(e => e.Id == a.Id) == 1)
        {
            Trace?.Invoke("verified");
            return Report.Confirmed($"Проверено. «{label}» в указанном месте.");
        }
        return new("Перенос не подтверждён. Проверьте положение объекта.", true);
    }
}
