using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal IKeyboardLanguages? SimulatedLanguages { get; set; }
    readonly KeyboardLanguages keyboardLanguages = new();
    IKeyboardLanguages? Languages => !Options.Tools.Contains(Tool.Integration) ? null :
        isolated ? SimulatedLanguages : keyboardLanguages;

    sealed partial class AgentRun
    {
        async Task<Report?> LanguageTurn(Step step, AppWindow? window, InputFocus? focus, View view, Permit permit)
        {
            if (desk.Languages is not { } port || step.Language is not { } request ||
                request.Passive && !step.Impact.LowRiskEstimate) return new(NoTools, true);
            if (window == null || window.Surface.Browser) return new(Excluded, true);
            if (focus == null) return new("Установите фокус в нужном окне на рабочем экране.", true);
            if (!progress.TryStart(step, "language")) return new(last + " Какую раскладку выбрать?", true);

            var permission = new ViewPermission(window, view.Screen, view.Rules);
            string? caption = null;
            bool Current() => desk.Control.Valid(permit) && desk.Languages == port && !desk.moving &&
                location == desk.screenRevision && desk.Matches(view) && permission.Current(desk) &&
                desk.Workspace.Allows(window, !request.Passive, Tool.Integration) &&
                (caption == null || caption == Privacy.Clean(Native.Title(window.Handle))) &&
                InputFocus.Capture(window, view.Screen) == focus;
            if (!Current()) return new(Changed, true);
            var result = await InputLanguageStep();
            if (!result.Verified) return result;
            return Concluded(step, result, window.Surface) ? result : null;

            async Task<Report> InputLanguageStep()
            {
                var before = port.Read(focus.Thread);
                if (before == null || !Current()) return new("Не удалось определить язык ввода этого окна.", true);
                if (request.Passive)
                {
                    string answer = "Язык ввода — " + before.Active.Title + ".";
                    if (request.Choice == InputChoice.Available)
                        answer += "\nЗагруженные раскладки — " + string.Join(", ", before.Installed.Select(k => k.Title)) + ".";
                    return Report.Confirmed(answer) with { Speak = step.Complete };
                }
                var target = before.Resolve(request);
                if (target == null || before.Installed.Count(i => i.Tag == target.Tag) != 1)
                    return new("Такой раскладки нет или подходят несколько. Уточните язык и регион.", true);
                if (before.Active.Id == target.Id) return Report.Already("Уже выбрана раскладка " + target.Title + ".");
                caption = Privacy.Clean(Native.Title(window.Handle));
                string destination = caption.Length == 0 ? "Язык ввода" : "Язык ввода — " + desk.HideLocalPaths(caption);
                var change = new Operation(window.Surface, Effect.Device, $"focus-{focus.Handle}",
                    $"{focus.Thread}/{before.Active.Id}/{target.Id}", destination, $"{before.Active.Title} → {target.Title}",
                    "", step.Impact with { Confirm = true });
                var review = Review.Groups(job, [change]).Single();
                const string question = "Сменить раскладку в окне с фокусом? В зависимости от настроек Windows она может измениться и в других окнах.";
                if (!await desk.Ask(job, review, question)) return Report.Cancelled;
                permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                desk.Trace?.Invoke("language-check");
                if (!Current() || port.Read(focus.Thread) is not { } live || !before.Same(live) ||
                    !Current() || !review.Consume(job, change)) return new(Changed, true);
                bool posted = false;
                if (!desk.Control.Commit(permit, () => posted = port.Request(focus.Handle, target.Id)) || !posted)
                    return new("Не удалось запросить смену раскладки.", true);
                long end = Environment.TickCount64 + 950;
                do
                {
                    await Task.Delay(35, job.Cancellation);
                    if (!Current() || port.Read(focus.Thread) is not { } after ||
                        !after.Installed.ToHashSet().SetEquals(before.Installed)) break;
                    if (after.Active == target && Current()) return Report.Confirmed("Проверено. Язык ввода — " + target.Title + ".");
                    if (after.Active != before.Active) break;
                }
                while (Environment.TickCount64 < end);
                return Report.Unknown;
            }
        }
    }
}
