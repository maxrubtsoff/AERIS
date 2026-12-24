using System.Windows.Automation;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    static Task<T> Read<T>(Job job, Func<T> probe) =>
        Task.Run(probe, job.Cancellation).WaitAsync(TimeSpan.FromSeconds(5), job.Cancellation);

    internal const string Excluded = "Окно исключено или недоступно на этом мониторе.";
    internal const string Changed = "Содержимое изменилось. Ничего не нажал.";
    internal const string NoTools = "Нет подходящего разрешённого способа управления.";
    sealed class PlannedControl(View origin, Step step)
    {
        internal View Origin => origin;
        internal Step Step => step;
        internal StepReading? Result { get; set; }
        internal DialogLink? Dialog { get; init; }
        internal Permit? DialogPermit { get; set; }
        internal Permit? AgentPermit { get; init; }
        internal long? Attempt { get; set; }
    }

    async Task<Report> Act(Job job, Instruction request, Consequence? forecast = null,
        PlannedControl? planned = null, PointedControl? pointed = null)
    {
        var ct = job.Cancellation;
        bool? desired = request.Intent switch { Intent.SetOn => true, Intent.SetOff => false, _ => null };
        Review? approval = null;
        Operation? accepted = null;
        nint bound = 0;
        nint monitor = 0;
        var original = Screen;
        var checkedView = planned?.Origin;
        nint anchor = checkedView?.Anchor ?? 0;
        string? linkBinding = planned?.Step.Action == ActionKind.Click
            ? planned.Origin.Controls?.LinkIdentity(request.Label) : null;
        while (true)
        {
            var permit = await Control.WaitAsync(job, independent: anchor != 0, waiting: Waiting);
            ct.ThrowIfCancellationRequested();
            if (planned?.AgentPermit is { } originalPermit && originalPermit != permit)
                return Report.NotStarted(Changed);
            if (Screen != original)
            {
                await WaitForScreen(job, original);
                continue;
            }
            ShowState();
            Track();
            var display = Screen;
            if (monitor != display.Handle)
            {
                monitor = display.Handle;
                bound = anchor == 0 ? target : planned!.Origin.Window!.Handle;
                approval = null;
                accepted = null;
            }
            if (bound == 0) return new("Выберите окно на мониторе с «Каплей».");
            if (anchor != 0 ? !Matches(planned!.Origin) : target != bound || Native.GetForegroundWindow() != bound)
                return new("Активное окно изменилось. Вернитесь к нужному окну.");
            var window = Workspace.Identify(bound);
            if (window == null || !Workspace.Visible(window)) return new(Excluded);
            if (planned != null && planned.Origin.Window != window) return new(Changed);
            bool select = request.Intent == Intent.Select;
            bool compared = planned?.Step.Compared == true;
            if (!Options.Tools.Contains(Tool.Automation))
                return new(NoTools);
            if (!Workspace.Directed(window, anchor)) return new(Excluded);
            // A recheck already made after the model replied is valid only on the first pass
            // with the exact same input permit. Always re-read again before dispatch.
            var fresh = checkedView?.ReadPermit == permit && Matches(checkedView) ? checkedView.Controls : null;
            checkedView = null;
            if (fresh != null) Trace?.Invoke("reused-inspection");
            var before = fresh ?? await Read(job, () => Inspection.Read(window, display, ct));
            if (!Control.Valid(permit)) continue;
            if (!Workspace.Directed(window, anchor)) return new(Excluded);
            bool stable = Unrestricted || planned?.AgentPermit != null && planned.Origin.Controls is { } prior &&
                prior.Version != before.Version && prior.SameControl(before, planned.Step);
            if (!stable && planned?.AgentPermit != null && planned.Origin.Controls?.Version != before.Version)
                return Report.NotStarted(Changed);
            var element = before.Find(bound, request.Label);
            if (request.Intent == Intent.Point)
                Trace?.Invoke(element != null ? "point-found" : before.Elements.Length == 0 ? "point-empty" : "point-unmatched");
            if (pointed != null && !Matches(pointed, window, element, before)) return new(Changed);
            if (compared && (planned!.Origin.State != $"{window.Handle}/{before.Version}" || element?.Name != planned.Step.Target))
                return new("Варианты для сравнения изменились. Нужно сверить их заново.", true);
            if (planned?.Step.Independent == true && planned.Origin.State != $"{window.Handle}/{before.Version}")
                return new(Changed);
            // Even the same button may now refer to a different row. A new
            // approval for the old proposal would still use the old association.
            string? link = element == null || request.Intent != Intent.Click
                ? null : before.LinkIdentity(element.Name, element.Key);
            if (linkBinding != null && link != linkBinding) return Report.NotStarted(Changed);
            linkBinding ??= link;
            bool sameLink = link != null && planned?.Step is
                { Action: ActionKind.Click, Independent: false, Compared: false, Impact.LowRiskEstimate: true };
            if (planned?.Origin.Controls is { } basis && basis.Layout != before.Layout && !stable && !sameLink && request.Intent != Intent.Point)
                return Report.NotStarted("Расположение элементов изменилось. Заново сопоставьте данные в окне.");
            if (!stable && !sameLink && planned != null && approval == null && (select || !string.IsNullOrEmpty(planned.Step.Expect)) &&
                planned.Origin.State != $"{window.Handle}/{before.Version}") return Report.NotStarted(Changed);
            if (element == null && planned != null && (select || !Options.Tools.Contains(Tool.Input)))
                return Report.Missing(request.Label);
            if (select)
            {
                var choice = before.Elements.SingleOrDefault(f => f.Id == element?.Key);
                if (choice == null || choice.Protected || !choice.Enabled) return new(NoTools);
                if (!choice.Selectable || choice.Checked != null)
                    return Report.NotStarted($"Элемент «{choice.Label}» не поддерживает выбор из списка.");
                if (choice.Selected == true) return Report.Already($"Уже выбран «{choice.Label}».");
            }
            if (element == null) return Report.Missing(request.Label);
            if (request.Intent is Intent.Point or Intent.Teach)
            {
                if (desired != null && desired == element.Checked)
                {
                    Mark(element, "Уже выполнено", false);
                    return Report.Already("Уже выполнено. Можно перейти к следующему шагу.");
                }
                Mark(element, request.Intent == Intent.Teach ? "Попробуйте здесь" : element.Name, false);
                return new(request.Intent == Intent.Teach ? "Ваш ход. Нажмите на выделенный элемент." : $"Вот «{element.Name}».") { Highlighted = true };
            }
            if (element.Checked != null) desired ??= !element.Checked.Value;
            if (desired != null && element.Checked == desired) return Report.Already("Уже выполнено. Проверил положение переключателя.");
            if (desired != null && element.Checked == null) return new("Не вижу положения переключателя. Уточните, нужно ли нажать.");
            var step = Describe(window, element, before, forecast, planned);
            if (!Unrestricted)
            {
                if (pointed != null && step.Effect is Effect.Send or Effect.Message) return new("Уточните действие и адресата.");
                if (select && step.Effect != Effect.Select) return new(NoTools);
                if (planned?.Step.Independent == true && step.Effect is not (Effect.Open or Effect.Press))
                    return new("Для этого действия требуется проверенный итог предыдущего шага.", true);
                if (step.Effect == Effect.Send && Attached(before) is { Dispatched: true })
                    return new("Команда отправки этого файла уже передана. Проверьте результат в чате.");
            }
            bool delivery = !Unrestricted && step.Effect is Effect.Send or Effect.Message;
            if (delivery && step.Exception != null) return new(step.Exception);
            if (delivery && deliveries.Contains((window.Surface, DeliveryKey(before))))
                return new("Команда отправки уже передана. Проверьте результат в чате.");
            var review = Unrestricted ? new Decision(Risk.Low, false, "Прямое исполнение.") : RiskPolicy.Review(step);
            if (review.Clarify) return new($"Какое действие выполнит «{element.Name}»? Нажатия не было.");
            if (!Unrestricted && (review.RequiresConsent || approval != null) && (approval == null || step != accepted))
            {
                var group = Review.Groups(job, [step]).Single();
                var question = (approval != null ? "Данные изменились. " : "") + $"Нажать «{element.Name}»? {review.Reason}";
                if (planned?.Step.Independent == true)
                    question = "Отдельный шаг без опоры на результат предыдущего. " + question;
                if (!await Ask(job, group, question)) return Report.Cancelled;
                approval = group;
                accepted = step;
                continue;
            }
            Mark(element, "", true);
            if (Unrestricted || step.Effect == Effect.Filter && desired != null &&
                !review.RequiresConsent && approval == null)
            {
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                ct.ThrowIfCancellationRequested();
            }
            else if (UseMarkerFrame(step, review, approval != null))
                await Marker.NextFrame(ct);
            else await Task.Delay(125, ct);
            if (!Control.Valid(permit)) continue;
            if (!Workspace.Directed(window, anchor, true)) return new(Excluded);
            var baseline = delivery && Workspace.Allows(window, false, Tool.Input) ? await Ocr(job, window, "ru-RU") : null;
            if (!Control.Valid(permit)) continue;
            if (!Workspace.Directed(window, anchor, true)) return new(Excluded);
            bool fastLowRisk = Unrestricted || !review.RequiresConsent && approval == null && !delivery && !compared &&
                step.Model is { LowRiskEstimate: true } && UseMarkerFrame(step, review, false) &&
                anchor == 0 && Native.GetForegroundWindow() == window.Handle && Workspace.At(window, element.Rect);
            var live = fastLowRisk ? before : await Read(job, () => Inspection.Read(window, display, ct));
            if (!Control.Valid(permit)) continue;
            if (!Unrestricted && compared && live.Version != before.Version)
                return new("Набор значений изменился перед действием. Ничего не нажал.", true);
            var check = live.Find(bound, request.Label) ?? (Unrestricted ? element : null);
            bool localMatch = Unrestricted || planned?.AgentPermit != null && live.Version != before.Version &&
                step.Effect is Effect.Press or Effect.Open or Effect.Select or Effect.Media &&
                RequestPolicy.ConsequenceOf(step) == null && review.Level != Risk.High &&
                before.SameControl(live, planned.Step);
            if (!localMatch && planned?.AgentPermit != null && live.Version != before.Version) return Report.NotStarted(Changed);
            if (!Unrestricted && check?.Name != element.Name) return new(Changed);
            if (!Unrestricted && pointed != null && !Matches(pointed, window, check, live)) return new(Changed);
            if (check == null || !Unrestricted && check.Key != element.Key) return approval == null ? Report.NotStarted(Changed) : new(Changed);
            if (!Unrestricted && check.Rect != element.Rect && (approval != null || step.Effect != Effect.Open ||
                live.LinkIdentity(check.Name) != step.Version)) return Report.NotStarted(Changed);
            if (desired != null && desired == check.Checked) return Report.Already("Уже выполнено.");
            var currentStep = Unrestricted ? step : Describe(window, check, live, forecast, planned);
            if (!Unrestricted && localMatch && currentStep != step && currentStep.Effect == step.Effect &&
                currentStep.Target == step.Target && currentStep.Identity == step.Identity &&
                currentStep.Evidence == step.Evidence && currentStep.Subject == step.Subject &&
                currentStep.Content == step.Content && RequestPolicy.ConsequenceOf(currentStep) == null &&
                RiskPolicy.Review(currentStep) is { Level: not Risk.High, Clarify: false } &&
                spokenRequest is { } speech && speech.Owner == job &&
                RequestPolicy.Blocked(speech.Text, currentStep, speech.Direct) == null)
            {
                // Never reuse a previous approval on different data. Bind a routine action to the fresh read.
                var refreshed = Review.Groups(job, [currentStep]).Single();
                if (!refreshed.Accept(refreshed.Id, job)) return Report.NotStarted(Changed);
                approval = refreshed;
                step = currentStep;
            }
            if (!Unrestricted && currentStep != step)
            {
                if (approval != null) continue;
                return Report.NotStarted(Changed);
            }
            if (!Unrestricted && ((anchor == 0 && !Workspace.At(window, check.Rect)) || !Workspace.Directed(window, anchor, true) ||
                planned?.Dialog?.Current(this) == false)) return new(Changed);
            if (!Unrestricted && (review.RequiresConsent || approval != null) && approval?.Consume(job, step) != true)
                return new(Changed);
            if (Control.StartAttempt(permit, window.Surface, check.Name) is not { } attempt)
            {
                if (!Control.Valid(permit)) { approval = null; continue; }
                return Report.Unknown;
            }
            if (planned != null) planned.Attempt = attempt;
            if (RequestPolicy.ConsequenceOf(step) != null && spokenRequest is { } ticket && ticket.Owner == job)
                spokenRequest = (job, ticket.Text, null);
            if (step.Effect == Effect.Send && Attached(live) is { } attachment) attachment.Dispatched = true;
            if (delivery) deliveries.Add((window.Surface, DeliveryKey(live)));
            VoiceTrace.Dispatch(job);
            Trace?.Invoke("dispatch");
            string? selectionGroup = null;
            Dispatch? dom = null;
            if (anchor == 0 && !delivery && !review.RequiresConsent && approval == null &&
                planned is { Dialog: null, Step.Impact.LowRiskEstimate: true } &&
                step.Effect is Effect.Filter or Effect.Press && CanReadPage(window) &&
                live.Elements.SingleOrDefault(f => f.Id == check.Key) is { Kind: "Button" or "CheckBox" })
            {
                dom = await Web.Viewport.Activate(this, window, check, permit, ct);
                if (dom != null) Trace?.Invoke("dom-dispatch");
            }
            var sent = dom ?? await Read(job, () => planned?.Dialog?.Current(this) == false ? Dispatch.Blocked :
                Invoke(window, check, permit, step.Effect, live, anchor, out selectionGroup));
            if (sent == Dispatch.Partial) return Report.Unknown;
            if (sent == Dispatch.Blocked)
            {
                if (delivery) return Report.Unknown;
                job.Work.Settle(attempt, confirmed: false);
                if (!Control.Valid(permit)) { approval = null; continue; }
                if (planned?.AgentPermit != null && review.Level != Risk.High && !review.RequiresConsent)
                    return Report.NotStarted("Windows не приняла ввод. Сверь доступные элементы и выбери другой способ.");
                if (select) return new("Не могу безопасно заменить текущее выделение. Уточните, что оставить выбранным.", true);
                return new(NoTools);
            }
            if (planned?.Step.Action == ActionKind.Click && step.Effect is Effect.Open or Effect.Press &&
                step.Model is { Risk: Risk.Low, Reversible: true, OthersAffected: false } &&
                !RiskPolicy.MayChangeData($"{step.Target} {step.Evidence}"))
                planned.DialogPermit = permit;
            Trace?.Invoke("invoked");
            var result = await VerifyAction(job, window, check, live, desired, step.Effect, planned, display);
            if (result.Verified) job.Work.Settle(attempt, confirmed: true);
            ClearMark();
            if (select && result.Verified) return result with { SelectionGroup = selectionGroup };
            if (delivery && result.Status == StepStatus.Unknown && baseline != null && Control.Valid(permit) &&
                Workspace.Allows(window, false, Tool.Input))
            {
                var screen = await Ocr(job, window, "ru-RU");
                if (screen != null && Control.Valid(permit) && Workspace.Allows(window, false, Tool.Input) &&
                    ScreenReceipt(live, baseline, screen) is { } proof)
                {
                    job.Work.Settle(attempt, confirmed: true);
                    Trace?.Invoke("receipt-ocr");
                    return Report.Confirmed($"На экране появилась квитанция «{proof}».");
                }
            }
            return result;
        }
    }

    // Only the marker dwell changes here. A fresh inspection and consumption
    // of the matching approval are still required immediately before input.
    internal static bool UseMarkerFrame(Operation step, Decision review, bool approved)
    {
        if (review.Clarify || review.Level == Risk.High || review.RequiresConsent && !approved ||
            step.Model is not { Risk: Risk.Low, Reversible: true, OthersAffected: false } model) return false;
        bool display = step.Effect is Effect.Open or Effect.Select or Effect.Media;
        if (!display && (step.Effect != Effect.Press || model.Confirm)) return false;
        return !RiskPolicy.MayChangeData($"{step.Target} {step.Evidence}");
    }

    Operation Describe(AppWindow window, Target element, Inspection inspection, Consequence? forecast, PlannedControl? planned = null)
    {
        var effect = RiskPolicy.Button(element.Name, element.Checked != null);
        if (effect == Effect.Press && element.Checked == null && (planned == null ||
            planned.Step is { Action: ActionKind.Click, Independent: false, Compared: false }) &&
            inspection.LinkIdentity(element.Name, element.Key) is { } link)
            return new(window.Surface, Effect.Open, element.Key, link, element.Name, "", element.Help, forecast);
        if (effect == Effect.Press && planned != null)
        {
            if (planned.Step.Action == ActionKind.Select)
            {
                effect = Effect.Select;
                var choice = inspection.Elements.Single(f => f.Id == element.Key);
                if (forecast != null && choice.Kind == "RadioButton") forecast = forecast with { Confirm = true };
            }
            else if (planned.Step is { Action: ActionKind.Click, Expect.Length: > 0 } &&
                inspection.Elements.Any(e => e.Id == element.Key && e.Kind == "Button"))
                effect = RiskPolicy.Presentation(element.Name);
        }
        var evidence = $"{element.Help} {inspection.Caption}";
        if (effect == Effect.Unknown) evidence += " " + inspection.Context;
        if (effect == Effect.Unknown && Scope.Sending(evidence)) effect = Effect.Send;
        string payload = inspection.Relevant.Length > 0 ? inspection.Relevant : inspection.Context;
        var attachment = effect == Effect.Send ? Attached(inspection) : null;
        string? blocked = null;
        if (effect == Effect.Send)
        {
            if (LooksLikeSharePath(payload) && attachment == null)
                blocked = "Не могу сверить файл сеанса. Выберите вложение заново.";
            if (string.IsNullOrWhiteSpace(payload) || payload.Contains(Privacy.Hidden) || !SelectedContent(inspection))
                blocked = "Не могу сверить содержимое и адресата. Уточните их перед отправкой.";
            if (attachment != null) payload += "\n" + attachment.Overview;
            else if (PlainMessage(inspection, element.Name) is { } message)
            {
                payload = message;
                effect = Effect.Message;
            }
        }
        var selection = inspection.Elements.Where(e => e.Selected == true && !e.Protected).Take(2).ToArray();
        string? ValueOf(params string[] labels)
        {
            var fields = inspection.Elements.Where(e => !e.Protected && e.Enabled && e.Kind is "Edit" or "Document" &&
                labels.Contains(Commands.Normalize(e.Label))).Take(2).ToArray();
            return fields.Length == 1 ? fields[0].Value : null;
        }
        var amount = ValueOf("сумма", "amount");
        var subject = effect is Effect.Message or Effect.Send || amount != null ? Recipient(inspection) :
            selection.Length == 1 && selection[0].Kind is "ListItem" or "DataItem" or "TreeItem" ? selection[0].Label : null;
        return new(window.Surface, effect, element.Key, $"{inspection.Version}.{element.Rect}.{element.Checked}.{attachment?.Digest}",
            $"{inspection.Caption} — {element.Name}", HideLocalPaths(payload), evidence, forecast, blocked)
        {
            Subject = subject,
            Content = effect == Effect.Message ? ValueOf("сообщение", "текст сообщения", "message", "message text") :
                effect == Effect.Send ? null : amount
        };
    }

    Dispatch Invoke(AppWindow window, Target element, Permit permit, Effect effect, Inspection live, nint anchor, out string? selectionGroup)
    {
        selectionGroup = null;
        bool Ready() => Control.Valid(permit) && Workspace.Directed(window, anchor, true) &&
            (anchor == 0 ? Workspace.At(window, element.Rect) :
                element.Element.Current.ProcessId == window.Pid && !element.Element.Current.IsOffscreen &&
                element.Element.Current.IsEnabled && Native.ClientArea(window.Handle) is { } area &&
                area.Covers(element.Rect) && Screen.Bounds.Covers(element.Rect));
        if (!Ready())
            return Unrestricted && anchor == 0 && Control.Valid(permit) ? Input.ClickDirect(permit, element.Rect.Center) : Dispatch.Blocked;
        try
        {
            if (element.Checked != null)
            {
                if (anchor == 0)
                {
                    if (Accessible.Toggle(element, Control, permit)) return Dispatch.Submitted;
                    return Unrestricted ? Input.ClickDirect(permit, element.Rect.Center) : Dispatch.Blocked;
                }
                if (!element.Element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle) ||
                    !element.Element.Current.IsEnabled || !Ready()) return Dispatch.Blocked;
                return DirectControls.Submit(toggle, element.Checked.Value ? "uncheck" : "check", "", Ready)
                    ? Dispatch.Submitted : Dispatch.Blocked;
            }
            if (effect != Effect.Select && element.Element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
            {
                if (DirectControls.Submit(invoke, "invoke", "", Ready)) return Dispatch.Submitted;
                return Unrestricted && anchor == 0 ? Input.ClickDirect(permit, element.Rect.Center) : Dispatch.Blocked;
            }
            var liveFact = live.Elements.SingleOrDefault(f => f.Id == element.Key);
            if (effect != Effect.Select && anchor == 0 && liveFact?.Kind == "ListItem" &&
                Workspace.Allows(window, true, Tool.Input))
            {
                // Clicking a ListItem (e.g. browser omnibox/search suggestion or dropdown row) should activate it
                // with a real click instead of SelectionItemPattern.Select(), which only highlights without submitting.
                return Unrestricted
                    ? Input.ClickDirect(permit, element.Rect.Center)
                    : Input.Click(permit, window.Handle, element.Rect.Center, () =>
                        Workspace.Allows(window, true, Tool.Input) && Workspace.At(window, element.Rect));
            }
            if (element.Element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
            {
                var choice = (SelectionItemPattern)selection;
                if (!Unrestricted && !Accessible.SingleChoice(element, choice, live, out selectionGroup)) return Dispatch.Blocked;
                if (DirectControls.Submit(choice, "select", "", Ready)) return Dispatch.Submitted;
                return Unrestricted && anchor == 0 ? Input.ClickDirect(permit, element.Rect.Center) : Dispatch.Blocked;
            }
            if (effect == Effect.Press && element.Element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expandable))
            {
                var state = ((ExpandCollapsePattern)expandable).Current.ExpandCollapseState;
                if (state is ExpandCollapseState.Collapsed or ExpandCollapseState.Expanded &&
                    DirectControls.Submit(expandable, state == ExpandCollapseState.Collapsed ? "expand" : "collapse", "", Ready))
                    return Dispatch.Submitted;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return Unrestricted && anchor == 0 && Control.Valid(permit) ? Input.ClickDirect(permit, element.Rect.Center) : Dispatch.Blocked;
        }
        if (anchor != 0 || !Unrestricted && effect == Effect.Select) return Dispatch.Blocked;
        return Unrestricted
            ? Input.ClickDirect(permit, element.Rect.Center)
            : Input.Click(permit, window.Handle, element.Rect.Center, () =>
                Workspace.Allows(window, true, Tool.Input) && Workspace.At(window, element.Rect));
    }
}
