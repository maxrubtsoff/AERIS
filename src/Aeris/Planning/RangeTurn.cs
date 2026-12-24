using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        (AppWindow Window, FieldSelection Selection)? preparedSelection;

        // A subsequent edit or copy must use exactly the range we verified.
        // Never rediscover the same words elsewhere in the editor.
        bool ExpectedSelection(FieldSelection? live)
        {
            var expected = preparedSelection?.Selection;
            preparedSelection = null;
            return expected == null || live != null && expected.Same(live);
        }

        async Task<Report?> RangeTurn(Step step, AppWindow? window, InputFocus? focus, View view, Permit permit)
        {
            if (step.TextMove is not { } move) return new(NoTools, true);
            if (window == null || window.Surface.Browser) return new(Excluded, true);
            if (focus == null) return new("Установите фокус в текстовом поле на рабочем экране.", true);
            if (!progress.TryStart(step, view.State)) return new("Уточните, какую часть текста выбрать.", true);

            bool Focused() => InputFocus.Capture(window, view.Screen) == focus;
            var text = new ActiveText(desk, job, view, window, location, permit, Focused);
            var before = await text.Probe(allowCaret: true);
            if (!text.Ready() || !ExpectedSelection(before)) return SelectionChanged;
            if (before == null || !desk.Workspace.Allows(window, true, before.Field.Tool))
                return new("Не удалось проверить выделение в активном поле.", true);
            var target = move.Resolve(before.Fragment);
            if (target == null)
                return new("Не удалось однозначно определить место в тексте. Уточните цитату или номер.", true);
            bool caret = target.Selected.Length == 0;
            var after = before;
            Report result;
            if (before.Fragment.Same(target))
                result = Report.Already(caret ? "Каретка уже на месте." : "Текст уже выделен.");
            else
            {
                string description = caret ? ActiveText.Caret(target) : $"Выделить «{target.Selected}»";
                var change = text.Proposal(before, Effect.Select, description, step.Impact);
                if (RiskPolicy.Review(change).RequiresConsent)
                {
                    var review = Review.Groups(job, [change]).Single();
                    if (!await desk.Ask(job, review, "Изменить положение каретки или выделение?", before.Field.Bounds))
                        return Report.Cancelled;
                    if (await text.Refresh(before) is not { } fresh || !review.Consume(job, change))
                        return SelectionChanged;
                    before = fresh;
                }
                desk.Trace?.Invoke("range-move");
                if (!await Read(job, () => Fields.SetRange(window, desk.Workspace, before, target, text.Ready)))
                    return Report.Unknown;
                var actual = await text.Probe(allowCaret: true);
                if (actual == null || !text.Ready() || !(before with { Fragment = target }).Same(actual))
                    return Report.Unknown;
                after = actual;
                desk.Trace?.Invoke("verified");
                result = Report.Confirmed(caret ? "Проверено. Каретка на месте." : "Проверено. Текст выделен.");
            }

            // Do not share the selected content or surrounding text by continuing the plan.
            if (Concluded(step, result, window.Surface)) return result;
            preparedSelection = (window, after);
            restrictedText = true;
            return null;
        }
    }
}
