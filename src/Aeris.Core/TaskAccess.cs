namespace Aeris.Core;

// Grants come from the user's turn, before any window contents are available.
// A screen observation cannot expand them. A tool name is never an utterance.
[Flags]
public enum TaskAccess
{
    None = 0, View = 1, Control = 2, Selection = 4, Edit = 8, Clipboard = 16,
    Tools = 32, Sources = 64, History = 128, Manage = 256
}

public static class AccessPlan
{
    public static List<PlanTool> InitialTools(bool redisplay, bool allowAside = false)
    {
        List<PlanTool> tools = [ActionKind.Ask, PlanTool.ReadAccess, ActionKind.Answer, ActionKind.Clock,
            ActionKind.Cost, ActionKind.Privacy, ActionKind.Monitor, ActionKind.Annotate];
        if (redisplay) tools.Add(ActionKind.Redisplay);
        if (allowAside) tools.Add(ActionKind.Aside);
        return tools;
    }

    // The dispatcher separately checks that the operation was offered on the current snapshot.
    public static bool Permits(TaskAccess grants, Step step, bool unrestricted = false)
    {
        if (unrestricted)
            return step.Action != ActionKind.Key || KeyChord.Parse(step.Target, unrestricted: true) != null;
        if (step.Independent || step.Target.Any(char.IsControl)) return false;
        if (step.Action == ActionKind.Aside)
            return grants == TaskAccess.None && step.Impact.LowRiskEstimate && !step.Value.Contains(Privacy.Hidden);
        if (step.Action == ActionKind.Read) return grants == TaskAccess.None;
        if (step.Action is ActionKind.Privacy or ActionKind.Monitor) return step.Impact.LowRiskEstimate;
        if (step.Passive) return step.Impact.LowRiskEstimate && step.Action switch
        {
            ActionKind.Device or ActionKind.Files or ActionKind.Status or ActionKind.Recall => grants.HasFlag(TaskAccess.Tools),
            ActionKind.Clipboard => grants.HasFlag(TaskAccess.Clipboard),
            ActionKind.Fragment => (grants & (TaskAccess.View | TaskAccess.Selection | TaskAccess.Clipboard)) != 0,
            ActionKind.Sources or ActionKind.Source or ActionKind.Calculate => grants.HasFlag(TaskAccess.Sources),
            ActionKind.Point or ActionKind.Highlight or ActionKind.Gesture or ActionKind.Teach or ActionKind.Watch
                or ActionKind.Windows or ActionKind.Programs or ActionKind.Layout or ActionKind.Document => grants.HasFlag(TaskAccess.View),
            _ => true
        };
        bool permitted = step.Action switch
        {
            ActionKind.Device or ActionKind.Files or ActionKind.Transform => grants.HasFlag(TaskAccess.Manage),
            ActionKind.Clipboard => grants.HasFlag(TaskAccess.Clipboard),
            ActionKind.Range or ActionKind.Revise => (grants & (TaskAccess.Edit | TaskAccess.Control)) != 0,
            _ => grants.HasFlag(TaskAccess.Control)
        };
        if (!permitted) return false;
        // The local reader separately binds a direct high-impact action to the actual recipient and data.
        if (step.Action is ActionKind.Click or ActionKind.Transform || step.Files is { Copies: true }) return true;
        if (step.Action == ActionKind.Key)
            return KeyChord.Parse(step.Target) != null && step.Impact.Risk != Risk.High && !step.Impact.OthersAffected;
        if (step.Action == ActionKind.Search)
            return step.Impact.Risk != Risk.High && step.Impact.Reversible;
        if (step.Impact.OthersAffected || !step.Impact.Reversible || step.Impact.Risk == Risk.High) return false;
        if (step.Action is ActionKind.Open or ActionKind.Switch or ActionKind.Tap or ActionKind.Stroke or ActionKind.Drag)
            return step.Impact.LowRiskEstimate;
        if (step.Action == ActionKind.Write)
            return !Scope.FileField(step.Target) && !Scope.ContainsPath(step.Value) &&
                !step.Value.Contains(Privacy.Hidden);
        if (step.Action == ActionKind.Mouse && (step.Mouse == null || RiskPolicy.MayChangeData(step.Target) ||
            Scope.Sending(step.Target))) return false;
        return true;
    }

    // Publish one canonical spelling per grant set. The same parser still
    // validates every proposal, including providers without schema support.
    internal static readonly string[] Targets = ["history", "sources", "send", "remove", "pay",
        .. from window in new[] { "", "act", "view", "selection", "edit" }
           from tools in new[] { "", "tools", "manage" }
           from clipboard in new[] { "", "clipboard" }
           let target = string.Join('+', new[] { window, tools, clipboard }.Where(x => x.Length != 0))
           where Parse(target) != TaskAccess.None
           select target];

    public static TaskAccess Parse(string target)
    {
        if (target is "send" or "pay" or "remove") return TaskAccess.View | TaskAccess.Control;
        if (target == "history") return TaskAccess.History;
        if (target == "sources") return TaskAccess.Sources;
        TaskAccess result = 0;
        foreach (var name in target.Split('+'))
        {
            var grant = name switch
            {
                "view" => TaskAccess.View,
                "act" => TaskAccess.View | TaskAccess.Control,
                "tools" => TaskAccess.Tools,
                "manage" => TaskAccess.Tools | TaskAccess.Manage,
                "selection" => TaskAccess.Selection,
                "edit" => TaskAccess.Selection | TaskAccess.Edit,
                "clipboard" => TaskAccess.Clipboard,
                _ => TaskAccess.None
            };
            if (grant == 0 || (grant & result) != 0) return TaskAccess.None;
            result |= grant;
        }
        // Selection-only access must never implicitly disclose the whole window.
        if (result.HasFlag(TaskAccess.View) && result.HasFlag(TaskAccess.Selection)) return TaskAccess.None;
        return result;
    }
}
