using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        async Task<Report?> FragmentTurn(Step step, AppWindow? window, View view, Permit permit)
        {
            if (window == null || window.Surface.Browser) return new(Excluded, true);
            if (!progress.TryStart(step, view.State)) return new("Уточните, какой фрагмент использовать.", true);
            var text = new ActiveText(desk, job, view, window, location, permit);
            var selected = await text.Probe();
            if (!text.Ready() || !ExpectedSelection(selected)) return SelectionChanged;
            if (selected == null || LooksLikeSharePath(selected.Fragment.Selected))
                return new("Выделите один фрагмент обычного текста в доступном поле с фокусом.", true);

            var field = selected.Field;
            var fragment = selected.Fragment;
            if (!step.Complete || !step.Impact.LowRiskEstimate)
            {
                var transfer = text.Proposal(selected, Effect.Observe, $"Выделено «{fragment.Selected}»", step.Impact with { Confirm = true });
                var consent = Review.Groups(job, [transfer]).Single();
                var question = step.Complete ? "Прочитать выделение вслух на этом компьютере?" :
                    "Передать разрешённой модели только выделенный текст и поручение?";
                if (!await desk.Ask(job, consent, question, field.Bounds)) return Report.Cancelled;
                if (await text.Refresh(selected) == null || !consent.Consume(job, transfer)) return SelectionChanged;
            }
            if (step.Complete) return new(fragment.Selected, true) { LocalOnly = true };

            // No clipboard, screenshot, history, surrounding text, offsets or control metadata.
            List<PlanTool> available = [ActionKind.Answer, ActionKind.Ask];
            if (!field.ReadOnly && CanEdit && desk.Workspace.Allows(window, true, field.Tool))
                available.Add(ActionKind.Revise);
            var prompt = Plan.ToolResult(goal, available, PlanTopic.Fragment, fragment.Selected);
            Plan? plan;
            try { plan = await Decide(prompt, available, text.Ready); }
            catch (StaleView) { return SelectionChanged; }
            if (await text.Refresh(selected) == null) return SelectionChanged;
            if (plan?.Steps is not [var action] || !available.Any(t => t.Action == action.Action) ||
                !Permitted(action))
                return new("Для выделения такой шаг не разрешён. Текст сохранён без изменений.", true);
            if (action.Action is ActionKind.Answer or ActionKind.Ask)
                return action.Target.Length == 0 ? Report.Narrate(action) : new(NoTools, true);

            var outcome = await text.Replace(selected, action.Value, action.Impact);
            if (outcome.Status != StepStatus.Applied) return outcome;
            return Concluded(action, outcome, window.Surface) ? outcome : null;
        }
    }
}
