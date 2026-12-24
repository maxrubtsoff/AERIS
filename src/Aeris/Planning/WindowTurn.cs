using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        // Only a request from the planner can expand an active-window operation
        // into an inventory. It discloses no controls, document text or pixels.
        async Task<Report?> WindowTurn(Permit permit)
        {
            if (!desk.Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
            var layout = WindowLayout.Read(desk.Workspace, desk.Screen, desk.Protection.Revision);
            if (layout.Entries.Length == 0) return new("На рабочем экране нет доступных окон.", true);
            if (!desk.Control.Valid(permit)) return null;
            string snapshot = desk.HideLocalPaths(layout.Describe());
            if (snapshot.Length > 10_000) return new("Слишком много окон. Перейдите к нужному и уточните действие.", true);
            int count = layout.Entries.Length;
            List<PlanTool> tools = [ActionKind.Ask, ActionKind.Answer];
            if (CanAct) tools.AddRange([PlanTool.Window(count), PlanTool.SwitchWindow(count)]);
            var prompt = Plan.ToolResult(goal, tools, PlanTopic.Windows, snapshot, desk.HideLocalPaths(last));
            var plan = await Decide(prompt, tools, () => desk.Current(layout));
            await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            if (!desk.Current(layout)) return new(Changed, true);
            if (plan?.Steps is not [var step] || !tools.Any(t => t.Action == step.Action) || !Permitted(step)) return new("Не удалось проверить план размещения.", true);
            if (step.Action is ActionKind.Ask or ActionKind.Answer) return Report.Narrate(step);
            if (step.Action == ActionKind.Switch)
                return CanAct && step.Impact.LowRiskEstimate ? await SwitchWindow(layout, step) :
                    new("Уточните, какое окно можно активировать.", true);
            return await Place(layout, step);
        }

        async Task<Report?> SwitchWindow(WindowLayout layout, Step step)
        {
            var item = layout.Find(step.Target);
            if (item == null || layout.Ambiguous(item)) return new(WindowUnclear, true);
            if (item.Frame.State == FrameState.Minimized)
                return Report.NotStarted("Окно свёрнуто. Сначала восстановите его.");
            var key = step with { Target = item.App.Surface.Window };
            if (!progress.TryStart(key, "switch")) return new("Уже проверял это окно. Как продолжить?", true);

            desk.Trace?.Invoke("window-switch");
            if (!desk.Current(layout) || await desk.Foreground(job, item.App, () => desk.Current(layout)) == null)
                return new(Changed, true);
            if (Native.GetForegroundWindow() != item.App.Handle || !layout.Matches(desk.Workspace, item, item.Frame) ||
                !desk.Workspace.Allows(item.App, tool: Tool.Integration)) return Report.Unknown;

            var label = desk.HideLocalPaths(item.Label);
            var result = item.Active ? Report.Already($"Окно «{label}» уже активно.") :
                Report.Confirmed($"Проверено. Активно окно «{label}».");
            return FinishTool(step, result with { Destination = item.App });
        }

        async Task<Report?> Place(WindowLayout layout, Step step)
        {
            if (step.Window is not { } change)
                return new("Предложенное изменение окон выходит за рамки просьбы. Как разместить окно?", true);
            bool active = step.Target == "active";
            var window = active ? layout.Entries.FirstOrDefault(e => e.Active) : layout.Find(step.Target);
            var reference = layout.Find(change.Reference);
            if (window == null || !active && layout.Ambiguous(window) || change.Reference != null &&
                (reference == null || reference == window || layout.Ambiguous(reference)))
                return new("Не могу однозначно выбрать окно. Какое именно использовать?", true);
            var key = step with { Target = window.App.Surface.Window, Value = change.Kind.ToString() };
            if (!progress.TryStart(key, "placement")) return new(last + " Нужно ещё раз переместить окно?", true);
            var result = await desk.Arrange(job, layout, window, reference, change, step.Impact);
            return FinishTool(step, result);
        }
    }

    ListedWindow? ActiveFrame()
    {
        if (!Options.Tools.Contains(Tool.Integration)) return null;
        var app = Workspace.Identify(Native.GetForegroundWindow());
        if (app == null || !Workspace.Allows(app, tool: Tool.Integration) ||
            WindowFrame.Read(app.Handle, Screen) is not { } frame) return null;
        return new("active", app, frame, WindowLayout.Caption(Workspace, app), true);
    }

    bool Current(WindowLayout layout) => !closed && Active && !moving && Screen == layout.Display &&
        Protection.Revision == layout.Revision && Options.Tools.Contains(Tool.Integration) &&
        WindowLayout.Read(Workspace, Screen, layout.Revision).Entries.SequenceEqual(layout.Entries);
}
