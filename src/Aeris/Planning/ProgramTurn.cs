using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    IEnumerable<RegisteredApp> PermittedPrograms() =>
        Options.Programs.Where(app => Protection.Allows(LaunchSurface(app)));

    RegisteredApp[] DescribedPrograms() =>
        PermittedPrograms().Where(app => !string.IsNullOrWhiteSpace(app.Purpose)).ToArray();

    sealed partial class AgentRun
    {
        async Task<Report?> ChooseProgram(Step request, View view)
        {
            if (!desk.Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
            if (!progress.TryStart(request, view.State)) return new("Уточните, какая программа нужна.", true);
            var programs = desk.DescribedPrograms();
            if (programs.Length == 0) return new(NoTools, true);
            var foreground = Native.GetForegroundWindow();
            bool Current() => desk.Matches(view) && !desk.moving && desk.screenRevision == location &&
                foreground == Native.GetForegroundWindow() && desk.Options.Tools.Contains(Tool.Integration) &&
                desk.DescribedPrograms().SequenceEqual(programs);
            if (!Current()) return new(Changed, true);

            var choices = programs.Select((app, index) => (Id: $"p{index + 1}", App: app)).ToArray();
            string catalog = string.Join("\n", choices.Select(p => $"{p.Id} {p.App.Description}"));
            if (catalog.Length > 10000) return new("Слишком много описаний. Назовите программу.", true);
            List<PlanTool> allowed = [ActionKind.Answer, ActionKind.Ask];
            if (CanAct) allowed.Add(ActionKind.Open);
            var prompt = Plan.ToolResult(goal, allowed, PlanTopic.Programs, desk.HideLocalPaths(catalog));
            var plan = await Decide(prompt, allowed, Current);
            await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            if (!Current()) return new(Changed, true);
            if (plan?.Steps is not [var action] || !allowed.Any(t => t.Action == action.Action))
                return new("Разрешён только выбор из описаний программ. Какую использовать?", true);
            if (action.Action is ActionKind.Answer or ActionKind.Ask)
                return action.Target.Length == 0 ? Report.Narrate(action) : new(NoTools, true);

            var app = choices.FirstOrDefault(p => p.Id == action.Target).App;
            if (app == null || !Permitted(action) ||
                programs.Count(p => Commands.Normalize(p.Purpose) == Commands.Normalize(app.Purpose)) != 1)
                return new("Не удалось однозначно определить программу по назначению. Назовите её.", true);
            var result = await desk.OpenRegistered(job, app, action.Impact, confirmChoice: true);
            return FinishTool(action, result);
        }
    }
}
