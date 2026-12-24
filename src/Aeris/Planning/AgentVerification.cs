using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        sealed record PendingRead(string[] Previous, Step Step, long Attempt);
        PendingRead? pending;
        string? confirmedValue;
        (string Id, Box Bounds, bool BySelection)? confirmedIcon;
        (ScreenPath Path, string Stamp)? confirmedTrace;

        // A button label is never its own readback. Short values, punctuation
        // and signs on displays matter, including a one-character result.
        static string[] Indicators(Snapshot view)
        {
            if (view.State is not { } state) return [];
            var values = new List<string>();
            foreach (var f in state.Elements)
            {
                if (f.Protected || !view.Area.Covers(f.Rect) || view.Pixels?.Visible(f.Rect.Center) == false) continue;
                // A selected option can expose the current value in its label.
                // Keep both states in the comparison so the mere presence of
                // the clicked option never counts as a changed indication.
                if (f.Kind == "RadioButton" && f.Selected == true && f.Label.Length != 0)
                    values.Add(f.Label.Trim());
                if (f.Kind is not ("Text" or "Document" or "StatusBar" or "Edit" or "Custom")) continue;
                if (f.Kind is "Text" or "Custom" && state.Elements.Any(parent =>
                    Interactive(parent) && parent.Rect.Covers(f.Rect))) continue;
                if (f.Value.Length > 0) values.Add(f.Value.Trim());
                if (f.Label.Length > 0 && f.Kind != "Edit") values.Add(f.Label.Trim());
            }
            if (view.Pixels != null)
                foreach (var line in view.Pixels.Lines)
                    if (!state.Elements.Any(f => Interactive(f) && f.Rect.Overlaps(line.Bounds)))
                        values.Add(line.Text.Trim());
            return [.. values.Where(v => v.Length is > 0 and <= 250 && !v.Contains(Privacy.Hidden) &&
                !Privacy.SensitiveField(v) && !LooksLikeSharePath(v)).Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        static string? Match(string[] old, string[] current, string expected)
        {
            if (expected is "" or "visual" || expected.Contains(Privacy.Hidden)) return null;
            bool IsValue(string text)
            {
                if (text.Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
                // Some accessible indicators prefix a value with a spoken
                // description. Only allow a separate, complete numeric suffix.
                if (!expected.All(char.IsAsciiDigit) || !text.EndsWith(" " + expected, StringComparison.Ordinal)) return false;
                var prefix = text[..^(expected.Length + 1)];
                return prefix.Any(char.IsLetter) && prefix.All(c => char.IsLetter(c) || c is ' ' or ':' or '=');
            }
            if (old.Any(IsValue)) return null;
            return current.FirstOrDefault(IsValue);
        }

        // An intentional second press is possible only after a concrete
        // readback. A changed clock or a different proposed label is not enough.
        bool IsNewIncrement(Snapshot live, Step step, Fact control)
        {
            if (sensitive || uncertain || dialog != null || precedingIndicator == null || !step.Impact.LowRiskEstimate ||
                step.Compared || step.Expect is "" or "selected" or "visual" || control.Checked != null ||
                control.Selectable || control.Kind != "Button" || job.Work.Summary.Unresolved != 0 ||
                RiskPolicy.Button(control.Label, false) != Effect.Press ||
                RiskPolicy.MayChangeData(control.Label + " " + control.Help)) return false;
            var visible = Indicators(live);
            return visible.Contains(precedingIndicator, StringComparer.OrdinalIgnoreCase) &&
                Match([], visible, step.Expect) == null && StatusEvidence.DifferentReading(precedingIndicator, step.Expect);
        }

        async Task<Report> Verify(Snapshot before, Step step, long attempt, Fact? control = null)
        {
            var previous = Indicators(before);
            if (control is { Kind: "RadioButton" }) previous = [.. previous, control.Label];
            pending = new(previous, step, attempt);
            confirmedValue = null;
            desk.Observer.Boost(2000);
            // A successful action (e.g. Ctrl+S clearing '*' or navigating a tab/folder) legitimately
            // updates the same window's caption. Still require the same window, permit, rules and focus.
            bool SameWindowPermit(Snapshot sample) => Current() && desk.Control.Valid(sample.Permit) &&
                sample.View.Window == window && (window == null || desk.Workspace.Allows(window));
            for (int count = 0; count < 3; count++)
            {
                if (!SameWindowPermit(before)) return Report.Unknown;
                int ceiling = count == 0 ? 45 : count == 1 ? 120 : 260;
                await WaitForReaction(ceiling);
                var after = await Observe(false, before.Pixels != null);
                bool transferred = false;
                try
                {
                if (!SameWindowPermit(before) || !Current(after)) return Report.Unknown;
                if (step.Action == ActionKind.Key && step.Target == "ctrl+a" && !before.View.HasSelection && after.View.HasSelection)
                {
                    if (!job.Work.Settle(attempt, confirmed: true, after.View.State)) return Report.Unknown;
                    pending = null;
                    CarrySnapshot(after);
                    transferred = true;
                    return Report.Confirmed("Проверил появление выделения.");
                }
                if (after.State == null) return Report.Unknown;
                string? outcome = null;
                if (step.Action == ActionKind.Drag && step.Path is { } dragPath)
                {
                    if (after.State.Version != before.State?.Version)
                        outcome = "Перетаскивание изменило состояние окна.";
                    else if (before.Pixels != null && after.Pixels != null)
                    {
                        var pts = dragPath.Map(before.Pixels.Area);
                        var pad = 24;
                        var region = new Box(pts.Min(p => p.X) - pad, pts.Min(p => p.Y) - pad,
                            pts.Max(p => p.X) + pad, pts.Max(p => p.Y) + pad).Clip(after.Pixels.Area);
                        if (region.Area > 0 && before.Pixels.ChangedAt(after.Pixels, region) ||
                            before.Pixels.ChangedVisible(after.Pixels))
                            outcome = "Перетаскивание изменило видимую область.";
                    }
                }
                else if (step.Action == ActionKind.Stroke && step.Path is { } path)
                {
                    if (before.Pixels != null && after.Pixels != null &&
                        await Task.Run(() => before.Pixels.Painted(after.Pixels, path), job.Cancellation) &&
                        after.Pixels.TraceStamp(path) is { } stamp)
                    {
                        confirmedTrace = (path, stamp);
                        outcome = path.Color == null ? "Проверил линию в документе." :
                            $"На траектории появились штрихи цвета {step.Target}.";
                    }
                }
                else if (step is { Action: ActionKind.Tap, Expect: "selected" } &&
                    step.Target.StartsWith("icon ", StringComparison.Ordinal))
                {
                    if (control != null && after.State.Elements.SingleOrDefault(f => f.Id == control.Id) is { } selected &&
                        !selected.Protected && selected.Rect == control.Rect && selected.Kind == control.Kind &&
                        after.Pixels?.Visible(selected.Rect.Center) == true &&
                        (control.Selected == false && selected.Selected == true ||
                         control.Checked == false && selected.Checked == true))
                    {
                        confirmedIcon = (selected.Id, selected.Rect, selected.Selected == true);
                        outcome = "Windows подтвердила выбор значка.";
                    }
                }
                else if (step.Action == ActionKind.Click && step.Expect == "selected" && control != null &&
                    after.State.Choice(control.Reference) is { } active && active.Id == control.Id &&
                    (control.Selected == false && active.Selected == true || control.Checked == false && active.Checked == true))
                {
                    confirmedIcon = (active.Id, active.Rect, active.Selected == true);
                    outcome = "Windows подтвердила выбор элемента.";
                }
                else if (step.Expect != "visual" && Match(previous, Indicators(after), step.Expect) is { } text)
                {
                    confirmedValue = text;
                    outcome = $"В окне появилось «{text}».";
                }
                else if (step.Expect is "" or "visual" ||
                    step is { Action: ActionKind.Click, Expect: "selected" } &&
                    control is { Selected: null, Checked: null })
                {
                    if (control != null && after.State.Choice(control.Reference) is { } now && control.Id == now.Id &&
                        (control.Selected == false && now.Selected == true ||
                         control.Checked.HasValue && now.Checked == !control.Checked ||
                         now.Focused && (!control.Focused || control.Kind is "Edit" or "Document" or "ComboBox")))
                        outcome = $"Изменилось состояние «{control.Label}».";
                    else if (step.Action == ActionKind.Click && before.State != null && after.State.Version != before.State.Version)
                    {
                        var diff = StatusEvidence.Changes(previous, Indicators(after));
                        outcome = diff.Length > 0
                            ? $"В окне появилось «{Short(desk.HideLocalPaths(string.Join(" · ", diff)), 200)}»."
                            : "Состояние окна изменилось после нажатия.";
                    }
                    else if (step.Action is ActionKind.Key or ActionKind.Type && after.State.Version != before.State?.Version)
                        outcome = "Состояние окна изменилось после ввода с клавиатуры.";
                    else if (step.Action is ActionKind.Key or ActionKind.Type && before.Pixels is { } oldPx && after.Pixels is { } newPx &&
                        oldPx.ChangedVisible(newPx))
                        outcome = "Изображение окна изменилось после ввода с клавиатуры.";
                    else if (before.Pixels is { } a && after.Pixels is { } b)
                    {
                        Pixel? point = step.Action == ActionKind.Tap ? step.Path!.Map(a.Area)[0] : control?.Rect.Center;
                        bool explicitColor = step.Action == ActionKind.Tap && step.Target.StartsWith('#');
                        if (point is { } p && await Task.Run(() => a.ColorApplied(b, p, explicitColor), job.Cancellation))
                            outcome = "Цвет появился в другой области окна.";
                        else if (point is { } tp && a.ChangedVisible(b, Around(tp, 14)))
                            outcome = "Видимое состояние окна изменилось после нажатия.";
                        else if (step.Action == ActionKind.Wheel && a.ChangedVisible(b))
                            outcome = "Область окна прокрутилась.";
                    }
                }
                if (outcome == null)
                {
                    // On the final poll, distinguish a verified no-op on a safe reversible step
                    // from an ambiguous high-risk action so the agent can self-correct instead of deadlocking.
                    bool safeReversible = count == 2 &&
                        step.Action is ActionKind.Click or ActionKind.Tap or ActionKind.Key or ActionKind.Wheel &&
                        step.Impact is { Risk: Risk.Low, Reversible: true, OthersAffected: false, Confirm: false } &&
                        desk.spokenRequest?.Direct == null &&
                        !RiskPolicy.MayChangeData(step.Target + " " + (control?.Label ?? "") + " " + (control?.Help ?? "")) &&
                        !Scope.Sending(step.Target) && !Scope.Sending(control?.Label ?? "");
                    bool visuallyUnchanged = before.Pixels == null || after.Pixels == null ||
                        !before.Pixels.ChangedVisible(after.Pixels);
                    if (safeReversible && after.State.Version == before.State?.Version && visuallyUnchanged)
                    {
                        pending = null;
                        job.Work.Settle(attempt, confirmed: false);
                        desk.Trace?.Invoke("verified-noop");
                        CarrySnapshot(after);
                        transferred = true;
                        return Report.NoEffect("Действие не вызвало изменений на экране. Проверь цель и попробуй другой элемент или область.");
                    }
                    continue;
                }
                if (!SameWindowPermit(before) || !Current(after)) return Report.Unknown;
                pending = null;
                if (!job.Work.Settle(attempt, confirmed: true, after.View.State)) return Report.Unknown;
                desk.Trace?.Invoke("verified");
                CarrySnapshot(after);
                transferred = true;
                return Report.Confirmed(outcome, confirmedValue);
                }
                finally { if (!transferred) after.Dispose(); }
            }
            return Report.Changed("Ввод передан один раз. Подтверди результат по новому состоянию без повторного ввода.");
        }

        async Task WaitForReaction(int maxMs)
        {
            const int minSettleMs = 18;
            if (maxMs <= minSettleMs)
            {
                await Task.Delay(maxMs, job.Cancellation);
                return;
            }
            var woke = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            long started = Environment.TickCount64;
            ulong? initialStamp = null;
            void OnSample(long _, ulong stamp)
            {
                initialStamp ??= stamp;
                if (stamp != initialStamp && Environment.TickCount64 - started >= minSettleMs)
                    woke.TrySetResult();
            }
            void OnRenamed(nint h)
            {
                if (window != null && h == window.Handle) woke.TrySetResult();
            }
            desk.Observer.Sample += OnSample;
            desk.changes.WindowRenamed += OnRenamed;
            try
            {
                await Task.Delay(minSettleMs, job.Cancellation);
                if (!woke.Task.IsCompleted)
                    await Task.WhenAny(woke.Task, Task.Delay(maxMs - minSettleMs, job.Cancellation));
                job.Cancellation.ThrowIfCancellationRequested();
            }
            finally
            {
                desk.Observer.Sample -= OnSample;
                desk.changes.WindowRenamed -= OnRenamed;
            }
        }

        async Task<string?> VisualResult(Snapshot before, Snapshot after, Step step, Fact? control)
        {
            if (!step.Impact.LowRiskEstimate || step.Compared || desk.spokenRequest?.Direct != null ||
                before.Pixels is not { } old || after.Pixels is not { } current || old.Area != current.Area ||
                !desk.VisionAvailable || !Current(before) || !Current(after) ||
                RiskPolicy.MayChangeData(step.Target) || Scope.Sending(step.Target)) return null;
            var click = step.Action == ActionKind.Tap ? step.Path!.Map(old.Area)[0] : control?.Rect.Center;
            Box? ignore = control?.Rect ?? (click is { } p ? Around(p, 18) : null);
            var pair = await Task.Run(() => old.Comparison(current, desk.Options.Vision, ignore), job.Cancellation);
            if (pair == null) return null;
            try
            {
                var proposed = control != null && Inspection.IsReference(step.Target)
                    ? step with { Target = Short(desk.HideLocalPaths(Vision.ProtectedScreen.Clean(control.Label)), 100) } : step;
                var response = await Decide(Plan.CompareFrames(goal, proposed), [ActionKind.Highlight, ActionKind.Ask],
                    () => Current(before) && Current(after), pair.Bytes);
                if (response?.Steps is not [{ Action: ActionKind.Highlight, Path: { } path } result] ||
                    !Current(before) || !Current(after) || result.Target.Contains(Privacy.Hidden)) return null;
                var area = Around(path.Map(current.Area)[0], 14).Clip(current.Area);
                if (ignore?.Overlaps(area) == true || !old.ChangedAt(current, area)) return null;
                using var fresh = await Observe(false);
                if (fresh.Pixels == null || !Current(before) || !Current(after) || !Current(fresh) ||
                    !current.SameRegion(fresh.Pixels, area)) return null;
                desk.Trace?.Invoke("verified-visual");
                return "Проверка по двум кадрам — " + Short(desk.HideLocalPaths(result.Target), 180);
            }
            finally { Array.Clear(pair.Bytes); }
        }

        async Task<Report> Check(Snapshot view, Step step)
        {
            var visible = Indicators(view);
            if (pending is { } check)
            {
                if (check.Step.Action == ActionKind.Stroke ||
                    check.Step is { Action: ActionKind.Tap, Expect: "selected" } ||
                    check.Step.Expect is not ("" or "visual") &&
                    !check.Step.Expect.Equals(step.Target, StringComparison.OrdinalIgnoreCase) ||
                    Match(check.Previous, visible, step.Target) is not { } found) return Report.Unknown;
                if (!job.Work.Settle(check.Attempt, confirmed: true)) return Report.Unknown;
                pending = null;
                return Report.Confirmed($"В окне появилось «{found}».", found);
            }
            if (uncertain || job.Work.Summary.Unresolved != 0) return Report.Unknown;
            if (proof != null)
            {
                if (proof.Recheck != null && !await proof.Recheck(job.Cancellation) || !Current(view) ||
                    confirmedTrace is { } trace && view.Pixels?.TraceStamp(trace.Path) != trace.Stamp ||
                    confirmedIcon is { } icon && view.State?.Elements.Any(f => f.Id == icon.Id &&
                        f.Rect == icon.Bounds && !f.Protected && view.Pixels?.Visible(f.Rect.Center) == true &&
                        (icon.BySelection ? f.Selected : f.Checked) == true) != true ||
                    confirmedValue != null && !visible.Contains(confirmedValue, StringComparer.OrdinalIgnoreCase))
                    return Report.Unknown;
                if (step.Target == PlanTool.PreviousResult || Match([], visible, step.Target) != null)
                    return proof;
            }
            if (!acted && Match([], visible, step.Target) is { } existing)
                return Report.Already($"Уже видно «{existing}». Ввод не потребовался.");
            return Report.Unknown;
        }
    }
}
