using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    static string WidgetResult(string label, WidgetState target, WidgetAction action) => action switch
    {
        WidgetAction.Focus => $"Фокус на «{label}».",
        WidgetAction.Expand => $"Элемент «{label}» раскрыт.",
        WidgetAction.Collapse => $"Элемент «{label}» свёрнут.",
        _ => $"«{label}» — {target.Scale!.Value.Current}."
    };

    static Operation WidgetProposal(AppWindow window, Inspection state, Fact fact, Step step,
        WidgetState before, WidgetState after)
    {
        string change = before.Scale is { } scale
            ? $"Шкала от {scale.Minimum} до {scale.Maximum}. Было {scale.Current}, станет {after.Scale!.Value.Current}."
            : step.Widget!.Action switch
            {
                WidgetAction.Focus => "Перевести фокус ввода.",
                WidgetAction.Expand => "Раскрыть элемент.",
                _ => "Свернуть элемент."
            };
        var effect = before.Scale != null ? Effect.Write : Effect.Open;
        return new(window.Surface, effect, fact.Id, $"{state.Version}.{fact.Rect}.{before}",
            $"{state.Caption} — {fact.Label}", change, fact.Help, step.Impact);
    }

    async Task<Report> AdjustWidget(Job job, Step step, View view)
    {
        if (view.Window is not { } window || view.Controls is not { } state || step.Widget is not { } change)
            return new(NoTools, true);
        if (state.Unique(step.Target) is not { } fact)
        {
            var key = Commands.Normalize(step.Target);
            if (state.Elements.All(f => Commands.Normalize(f.Label) != key)) return Report.Missing(step.Target);
            return new("Не вижу одного доступного элемента с такой подписью.", true);
        }

        bool Valid() => Matches(view) && Workspace.Allows(window, true) && Workspace.At(window, fact.Rect);
        bool NativeAllowed() => Workspace.Allows(window, true, Tool.Integration);
        var ct = job.Cancellation;
        bool attempted = false;
        try
        {
            if (!Valid()) return new(Excluded, true);
            var before = await Read(job, () => WidgetState.Read(window, fact, change.Action, NativeAllowed));
            if (!Valid()) return new(Changed, true);
            if (before == null)
            {
                if (change.Numeric && fact.Kind == "Slider")
                    return new("Диапазон этой шкалы недоступен. Проверьте способ управления.", true);
                return Report.NotStarted("Элемент не поддерживает предложенную операцию в текущем состоянии.");
            }
            if (change.Numeric && fact.Scale != before.Scale) return new(Changed, true);
            if (before.Desired(change) is not { } after)
                return new("Не удалось определить допустимое значение шкалы. Уточните величину.", true);
            string result = WidgetResult(fact.Label, after, change.Action);
            if (before == after) return Report.Already("Уже выполнено. " + result);

            var proposal = WidgetProposal(window, state, fact, step, before, after);
            var risk = RiskPolicy.Review(proposal);
            if (risk.Clarify) return new(risk.Reason, true);
            Review? agreement = null;
            if (risk.RequiresConsent)
            {
                agreement = Review.Groups(job, [proposal]).Single();
                if (!await Ask(job, agreement, $"Изменить «{fact.Label}»? {risk.Reason}", fact.Rect))
                    return Report.Cancelled;
            }

            while (true)
            {
                var permit = await Control.WaitAsync(job, waiting: Waiting);
                if (!Valid()) return new(Changed, true);
                Mark(Inspection.AsTarget(window.Handle, fact), "", true);
                var live = await Read(job, () => Inspection.Read(window, view.Screen, ct));
                if (!Control.Valid(permit)) continue;
                if (!Valid() || live.Unique(fact.Label) is not { } fresh ||
                    fresh.Id != fact.Id || fresh.Kind != fact.Kind || fresh.Rect != fact.Rect) return new(Changed, true);
                var current = await Read(job, () => WidgetState.Read(window, fresh, change.Action, NativeAllowed));
                if (!Control.Valid(permit)) continue;
                if (!Valid()) return new(Changed, true);
                if (current == after) return Report.Already("Уже выполнено. " + result);
                if (current != before || proposal != WidgetProposal(window, live, fresh, step, current, after) ||
                    agreement?.Consume(job, proposal) == false) return new(Changed, true);
                bool Allowed() => Control.Valid(permit) && Valid();
                if (Control.StartAttempt(permit, window.Surface, fresh.Label) is not { } attempt)
                {
                    if (!Control.Valid(permit)) continue;
                    return Report.Unknown;
                }
                VoiceTrace.Dispatch(job);
                Trace?.Invoke("dispatch");
                attempted = true;
                var sent = await Read(job, () => current.Apply(window, fresh, change.Action, after, Allowed, NativeAllowed));
                if (!sent) return new(Changed, true);
                Trace?.Invoke("invoked");
                var outcome = await VerifyWidget(job, view, window, fact, change.Action, after, result);
                if (outcome.Verified) job.Work.Settle(attempt, confirmed: true);
                return outcome;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or
            COMException or TimeoutException or ElementNotEnabledException)
        {
            Trace?.Invoke("widget-" + ex.GetType().Name);
            return attempted ? Report.Unknown : new(Changed, true);
        }
        finally { ClearMark(); }
    }

    async Task<Report> VerifyWidget(Job job, View view, AppWindow window, Fact fact, WidgetAction action,
        WidgetState after, string result)
    {
        bool NativeAllowed() => Workspace.Allows(window, tool: Tool.Integration);
        var ct = job.Cancellation;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            await Control.WaitAsync(job, waiting: Waiting);
            if (!Matches(view) || !Workspace.Allows(window))
            {
                if (Screen != view.Screen || view.Rules != Protection.Revision ||
                    Workspace.Identify(window.Handle) != window || !Workspace.Visible(window)) return Report.Unknown;
                Trace?.Invoke("widget-wait-focus");
                await Task.Delay(50, ct);
                continue;
            }
            var live = await Read(job, () => Inspection.Read(window, view.Screen, ct));
            if (live.Unique(fact.Label) is { } fresh && fresh.Id == fact.Id && fresh.Kind == fact.Kind &&
                await Read(job, () => WidgetState.Read(window, fresh, action, NativeAllowed)) == after &&
                Matches(view) && Workspace.Allows(window))
            {
                Trace?.Invoke("verified");
                return Report.Confirmed("Проверено. " + result);
            }
            await Task.Delay(50, ct);
        }
        return Report.Unknown;
    }
}
