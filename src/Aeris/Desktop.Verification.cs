using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // Only a new indicator which keeps moving can renew local observation.
    // Motion never proves completion or authorizes another dispatch.
    sealed class ResultProgress(Inspection initial)
    {
        ProgressReading? previous;
        internal bool Enabled { get; private set; } = !initial.HasProgress;
        internal bool Pending => Enabled && previous != null;

        // Poll less frequently while the same bar is visible. A slow operation
        // can take longer between two advances than a normal UI transition.
        internal int Delay(int attempt) => Pending ? Math.Clamp(160 + attempt * 75, 160, 500) : 40;

        internal bool Advanced(Inspection current, Workspace workspace, AppWindow window)
        {
            if (!Enabled || previous == null && !current.HasProgress) return false;
            if (current.Progress is not { } next || current.Caption != initial.Caption ||
                !workspace.At(window, next.Bounds) || previous != null &&
                (next.Id != previous.Id || next.Value < previous.Value))
            {
                Enabled = false;
                return false;
            }
            bool advanced = previous != null && next.Value > previous.Value;
            previous = next;
            return advanced;
        }
    }

    // The local check and the planner can use the same read. This handoff is
    // valid for one observation only and cannot authorize a subsequent action.
    sealed record StepReading(ViewPermission Subject, Permit Permit, long Monitor, long Activity, long At, Inspection State)
    {
        internal Inspection? Take(Desktop desk, AppWindow? window) =>
            window != null && window == Subject.Window && Subject.Display == desk.Screen &&
            Subject.Revision == desk.Protection.Revision && Monitor == desk.screenRevision &&
            Activity == desk.InputEpoch && desk.Control.Valid(Permit) &&
            Environment.TickCount64 - At <= 50 && desk.Workspace.Allows(window) &&
            State.Caption == Privacy.Clean(Native.Title(window.Handle)) ? State : null;
    }

    async Task<Report> VerifyAction(Job job, AppWindow window, Target check, Inspection before, bool? desired, Effect effect, PlannedControl? planned,
        Display display)
    {
        if (Unrestricted && planned?.AgentPermit != null)
        {
            await Task.Delay(60, job.Cancellation);
            Trace?.Invoke("verified");
            return Report.Confirmed($"Нажал «{check.Name}».");
        }
        var expected = planned?.Step.Expect;
        bool Unchanged() => Screen == display && Workspace.Identify(window.Handle) == window && Workspace.Visible(window);
        bool MayRead() => Unchanged() && (Workspace.Allows(window) ||
            planned != null && planned.Origin.Anchor != 0 && Workspace.Directed(window, planned.Origin.Anchor));
        bool rechecked = false, announced = false;
        var progress = new ResultProgress(before);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var permit = await Control.WaitAsync(job, independent: planned is { Origin.Anchor: not 0 }, waiting: Waiting);
            // The owner cannot report an effect while a related dialog
            // has the focus. Let the planner verify the window transition.
            if (planned?.DialogPermit != null && !Native.IsWindowEnabled(window.Handle) &&
                Native.WindowOwner(Native.GetForegroundWindow()) == window.Handle) return Report.Unknown;
            if (!Unchanged()) return Report.Unknown;
            if (!MayRead())
            {
                // A window can briefly lose focus after UIA invocation. Retry only
                // the postcondition within the existing observation budget.
                if (attempt == 0) Trace?.Invoke("waiting-for-result-focus");
                await Task.Delay(60, job.Cancellation);
                continue;
            }
            if (desired != null)
            {
                Target? result;
                try
                {
                    result = await Read(job, () => MayRead() ? Accessible.Read(window.Handle, display, check.Element) : null);
                }
                catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    return Unrestricted ? Report.Confirmed($"Нажал «{check.Name}».") : Report.Unknown;
                }
                if (!MayRead() || !Control.Valid(permit)) continue;
                if (result?.Key == check.Key && result.Checked == desired)
                {
                    Trace?.Invoke("verified");
                    return Report.Confirmed($"Проверено. «{check.Name}» {(desired.Value ? "включён" : "выключен")}.");
                }
            }
            else
            {
                Inspection? now;
                try
                {
                    now = await Read(job, () => MayRead() ?
                        Inspection.Read(window, display, job.Cancellation, measureProgress: progress.Enabled) : null);
                }
                catch (Exception ex) when (ex is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    // The invoked button/overlay/dialog can disappear right after acting on it.
                    return Unrestricted ? Report.Confirmed($"Нажал «{check.Name}».") : Report.Unknown;
                }
                if (now == null || !MayRead() || !Control.Valid(permit)) continue;
                if (progress.Advanced(now, Workspace, window))
                {
                    attempt = -1;
                    Trace?.Invoke("result-progress");
                    if (!announced)
                    {
                        announced = true;
                        ClearMark();
                        Message("Операция выполняется. Дожидаюсь результата в окне.");
                    }
                }
                void ProvideReading()
                {
                    if (planned?.Step.Action == ActionKind.Click && !window.Surface.Browser &&
                        !now.HasProgress && !now.Elements.Any(f => f.Protected || f.Kind is "Edit" or "Document" or "ComboBox"))
                        planned.Result = new(new(window, display, Protection.Revision), permit, screenRevision,
                            InputEpoch, Environment.TickCount64, now);
                }
                if (effect is Effect.Send or Effect.Message)
                {
                    if (Receipt(before, now) is { } receipt)
                    {
                        Trace?.Invoke("receipt");
                        return Report.Confirmed($"Проверено. Приложение показало «{HideLocalPaths(receipt)}».");
                    }
                    if (!rechecked && !Connected)
                    {
                        // Only read the application's receipt after the outage. Sending is never retried here.
                        ClearMark();
                        await Reconnect(job, true, receipt: true);
                        await WaitForScreen(job, display);
                        if (!MayRead()) return Report.Unknown;
                        rechecked = true;
                        attempt = -1;
                        continue;
                    }
                }
                else if (effect == Effect.Select)
                {
                    if (now.Elements.Any(f => f.Id == check.Key && f.Label == check.Name && f.Selectable && !f.Protected && f.Selected == true))
                    {
                        // Some UI frameworks (e.g. WinUI/XAML split buttons and toolbars) flip
                        // UIA IsSelected without invoking the control's primary pointer handler.
                        // If no other element in the window changed after UIA Select, fall back
                        // once to a physical click on the primary area of the foreground control.
                        bool otherChanged = OtherElementsChanged(before, now, check.Key);
                        if (!otherChanged && !rechecked && planned?.Origin.Anchor is null or 0 &&
                            check.Element.Current.ControlType == System.Windows.Automation.ControlType.RadioButton &&
                            Workspace.Allows(window, true, Tool.Input) && Workspace.At(window, check.Rect))
                        {
                            rechecked = true;
                            var pt = check.Rect.Height > check.Rect.Width
                                ? new Pixel(check.Rect.Center.X, check.Rect.Top + Math.Clamp(check.Rect.Height / 4, 6, 18))
                                : check.Rect.Center;
                            if (Input.Click(permit, window.Handle, pt, () =>
                                Control.Valid(permit) && Workspace.Allows(window, true, Tool.Input) && Workspace.At(window, check.Rect)) == Dispatch.Submitted)
                            {
                                Trace?.Invoke("select-click-fallback");
                                await Task.Delay(120, job.Cancellation);
                                continue;
                            }
                        }
                        Trace?.Invoke("verified");
                        return Report.Confirmed($"Проверено. Выбран «{check.Name}».");
                    }
                    // Selecting an item in a transient menu, combo dropdown, or navigation drawer
                    // closes that container and updates the window contents.
                    if (!now.Elements.Any(f => f.Id == check.Key) && OtherElementsChanged(before, now, check.Key))
                    {
                        Trace?.Invoke("verified");
                        return Report.Confirmed($"Проверено. После выбора «{check.Name}» содержимое окна обновилось.");
                    }
                }
                else if (effect == Effect.Open && planned?.Step.Action == ActionKind.Click &&
                    string.IsNullOrEmpty(expected) && before.LinkIdentity(check.Name, check.Key) != null &&
                    !progress.Pending && attempt < 3 && now.Version != before.Version && now.Caption == before.Caption)
                {
                    // Title and document updates often arrive in separate accessibility events.
                    await Task.Delay(65, job.Cancellation);
                    continue;
                }
                else if (effect == Effect.Open && planned?.Step.Action == ActionKind.Click &&
                    string.IsNullOrEmpty(expected) && before.LinkIdentity(check.Name, check.Key) != null &&
                    !progress.Pending && now.DocumentVersion != before.DocumentVersion &&
                    now.Caption.Length > 0 && now.Caption != before.Caption && now.Caption == Privacy.Clean(Native.Title(window.Handle)) &&
                    !now.Elements.Any(f => f.Id == check.Key || f.Kind == "Hyperlink" && f.Label == check.Name) &&
                    now.Elements.Any(f => !f.Protected && (f.Kind is "Text" or "Document" or "Hyperlink") &&
                        !string.IsNullOrWhiteSpace(f.Label) && !before.Elements.Any(old => old.Label == f.Label)))
                {
                    Trace?.Invoke("verified-navigation");
                    return Report.Confirmed($"Перешёл по ссылке «{check.Name}».");
                }
                else if (planned?.AgentPermit != null && !progress.Pending && attempt >= 1 &&
                    effect == Effect.Press && planned.Step.Impact.LowRiskEstimate &&
                    (expected == "visual" || expected is { Length: > 0 and < 3 }))
                    return Report.Changed("Проверяю изменение в окне.");
                else if (!string.IsNullOrEmpty(expected) && expected != "visual")
                {
                    if (StatusEvidence.Confirm(expected, before.Elements.Select(f => f.Label),
                        now.Elements.Where(f => f.Kind is "Text" or "StatusBar" or "Document").Select(f => f.Label)) is { } status)
                    {
                        ProvideReading();
                        Trace?.Invoke("verified");
                        return Report.Confirmed($"В окне появилось «{HideLocalPaths(status)}».", status);
                    }
                }
                else if (!progress.Pending && effect == Effect.Press &&
                    now.Elements.Any(f => f.Id == check.Key && f.Focused && f.Kind is "Edit" or "Document" or "ComboBox"))
                {
                    ProvideReading();
                    Trace?.Invoke("verified");
                    return Report.Confirmed($"Элемент «{check.Name}» в фокусе.");
                }
                else if (!progress.Pending && now.Version != before.Version)
                {
                    ProvideReading();
                    if (effect is Effect.Unknown or Effect.Filter &&
                        DescribeChanges(before.Elements.Select(e => e.Label),
                            now.Elements.Where(e => e.Kind is "Text" or "StatusBar").Select(e => e.Label)) is { } change)
                    {
                        Trace?.Invoke("changed");
                        return Report.Changed(change);
                    }
                    Trace?.Invoke("changed");
                    return Report.Changed($"Нажал «{check.Name}». Окно изменилось. Конечный результат требует проверки.");
                }
            }
            await Task.Delay(progress.Delay(attempt), job.Cancellation);
        }
        return Report.Unknown;
    }

    static bool OtherElementsChanged(Inspection before, Inspection after, string excludeId)
    {
        var oldOthers = before.Elements.Where(f => f.Id != excludeId)
            .Select(f => (f.Id, f.Label, f.Value, f.Selected, f.Checked, f.Enabled));
        var newOthers = after.Elements.Where(f => f.Id != excludeId)
            .Select(f => (f.Id, f.Label, f.Value, f.Selected, f.Checked, f.Enabled));
        return !oldOthers.SequenceEqual(newOthers);
    }

    string? DescribeChanges(IEnumerable<string> before, IEnumerable<string> after)
    {
        var status = StatusEvidence.Changes(before, after);
        if (status.Length == 0) return null;
        return "После нажатия в окне появилось «" + Short(HideLocalPaths(string.Join(" · ", status)), 500) + "».";
    }
}
