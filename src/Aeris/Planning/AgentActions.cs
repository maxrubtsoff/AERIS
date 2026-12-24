using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        async Task<Report> Execute(Snapshot initial, Snapshot live, Step step)
        {
            if (step.Action == ActionKind.Visit)
            {
                if (PageLink.RequestedBy(goal) is { } link)
                    return desk.Unrestricted
                        ? await desk.OpenExternalUrl(job, link.Address, $"Открыта страница {link.Address.IdnHost}.")
                        : await desk.Browser(job, newTab: true, forecast: step.Impact, destination: new(link.Address));
                if (desk.Unrestricted && Uri.TryCreate(step.Target.Contains("://") ? step.Target : "https://" + step.Target,
                    UriKind.Absolute, out var directUrl) && directUrl.Scheme is "http" or "https")
                    return await desk.OpenExternalUrl(job, directUrl, $"Открыта страница {directUrl.IdnHost}.");
            }
            if (live.View.Anchor != 0 && step.Action == ActionKind.Switch && window is { } selected)
            {
                if (step.Target != "current" || !desk.Unrestricted && !step.Impact.LowRiskEstimate || !Current(live))
                    return Report.NotStarted("Для выбранного окна укажи switch с target=current.");
                if (await desk.Foreground(job, selected) == null)
                    return new("Windows не передала фокус окну. Глобальный ввод остановлен.");
                return Report.Confirmed("Окно активно. Сверь доступные элементы заново.") with { Destination = selected };
            }
            if (step.Action is ActionKind.Open or ActionKind.Switch or ActionKind.Search)
                return await desk.OpenDestination(job, step);
            if (desk.Unrestricted && step.Action == ActionKind.Key && KeyChord.Parse(step.Target, unrestricted: true) is { } directKey)
            {
                var sent = desk.Input.ShortcutDirect(live.Permit, directKey);
                if (sent == Dispatch.Blocked) return Report.NotStarted("Сочетание клавиш не было отправлено.");
                desk.VoiceTrace.Dispatch(job);
                desk.Trace?.Invoke("dispatch");
                await Task.Delay(120, job.Cancellation);
                return Report.Confirmed($"Нажал {step.Target}.");
            }
            if (desk.Unrestricted && step.Action == ActionKind.Type)
            {
                try
                {
                    if (System.Windows.Automation.AutomationElement.FocusedElement is { Current.IsPassword: true })
                        return new("Активное поле защищено паролем.");
                }
                catch { }
                var typed = await desk.Input.TypeDirect(live.Permit, step.Value, () => desk.Control.Valid(live.Permit));
                if (typed.Count == 0 && step.Value.Length > 0) return Report.NotStarted("Не удалось ввести текст.");
                desk.VoiceTrace.Dispatch(job);
                desk.Trace?.Invoke("dispatch");
                await Task.Delay(80, job.Cancellation);
                return Report.Confirmed("Текст введён.");
            }
            if (live.State is not { } state)
            {
                if (desk.Unrestricted && step.Path != null)
                    return await PointerDirect(live, step, step.Path);
                return new(Excluded);
            }
            if (state.Choice(step.Target) is { Overlay: "taskbar" or "desktop" or "desktop-covered" } shellTarget)
                return await ShellControlAction(live, step, shellTarget, state);
            if (window is not { } app)
            {
                if (desk.Unrestricted && step.Path != null)
                    return await PointerDirect(live, step, step.Path);
                return new(Excluded);
            }
            if (step.Action == ActionKind.Window && step.Window is { } change)
            {
                if (desk.ActiveFrame() is not { } active || active.App != app) return new(WindowUnclear);
                return await desk.Arrange(job, new(display, rules, [active]), active, null, change, step.Impact);
            }
            if (step.Edit is { } edit) return await desk.Edit(job, edit, step.Impact, app);
            if (step.Action is ActionKind.Control or ActionKind.Attachment or ActionKind.Scroll or ActionKind.Find)
                return await desk.ExecuteStep(job, new(live.View, step) { AgentPermit = live.Permit });
            if (step.Action == ActionKind.Type)
            {
                if (!desk.Options.Tools.Contains(Tool.Automation))
                    return await desk.TypeAtCaret(job, step.Value);
                var focus = Fields.KeyFocus(app.Handle);
                if (focus == 0 || focus != live.Focus || !desk.Workspace.Allows(app, true, Tool.Input))
                    return Report.NotStarted("Нет фокуса для ввода текста.");
                if (string.IsNullOrEmpty(step.Value) || step.Value.Length > 500 || step.Value.Any(char.IsControl) ||
                    Privacy.Clean(step.Value) != step.Value || step.Value.Contains(Privacy.Hidden))
                    return Report.NotStarted("Нужна короткая строка без скрытых данных.");
                if (state.Elements.Any(f => f.Focused && f.Protected &&
                    !(app.Surface.Browser && f.Kind == "Edit" && !f.Label.Contains(Privacy.Hidden) &&
                      !Privacy.SensitiveField(f.Label + " " + f.Help) && Desktop.IsToolbarEdit(f))))
                    return new("Активное поле защищено.");
                try
                {
                    var focused = System.Windows.Automation.AutomationElement.FocusedElement;
                    if (focused != null && (focused.Current.IsPassword || Privacy.SensitiveField(focused.Current.Name)))
                        return new("Активное поле защищено.");
                }
                catch { }
                return await Packet(live, step, "type/" + step.Value, async () =>
                {
                    var typed = await desk.Input.Type(live.Permit, step.Value,
                        () => CurrentSameDocument(live) && desk.Workspace.Allows(app, true, Tool.Input) && Native.GetForegroundWindow() == app.Handle,
                        () => Fields.KeyFocus(app.Handle) == focus);
                    if (typed.Partial) return Dispatch.Partial;
                    if (typed.Count == step.Value.Length) return Dispatch.Submitted;
                    return typed.Count == 0 ? Dispatch.Blocked : Dispatch.Partial;
                });
            }
            if (step.Action == ActionKind.Key)
            {
                var focus = Fields.KeyFocus(app.Handle);
                if (focus == 0 || focus != live.Focus ||
                    !desk.Workspace.Allows(app, true, Tool.Input) || KeyChord.Parse(step.Target) is not { } key)
                    return Report.NotStarted("Нет фокуса для клавиатуры.");
                return await Packet(live, step, "key/" + step.Target, () =>
                    Task.FromResult(desk.Input.Shortcut(live.Permit, app.Handle, focus, key)));
            }
            if (step.Path != null) return await Pointer(initial, live, step, step.Path, app, state);
            return await ControlAction(live, step, app, state);
        }

        async Task<Report> ControlAction(Snapshot live, Step step, AppWindow app, Inspection state)
        {
            var control = state.Choice(step.Target);
            if (control == null ||
                !desk.Unrestricted && (!live.Area.Covers(control.Rect) || (live.View.Anchor == 0 && !desk.Workspace.At(app, control.Rect)) ||
                    step.Action != ActionKind.Write && live.Pixels?.Visible(control.Rect.Center) == false ||
                    !(Inspection.IsReference(step.Target) || Inspection.IsShortRef(step.Target)
                        ? state.ContainsRenderedRef(live.View.Text, control)
                        : live.View.Text.Contains(control.Label, StringComparison.Ordinal))))
                return Report.Missing(step.Target);
            if (!desk.Unrestricted)
            {
                bool repeatable = step.Impact.LowRiskEstimate && !RiskPolicy.MayChangeData(control.Label + " " + control.Help) &&
                    !Scope.Sending(control.Label);
                if (step.Action == ActionKind.Click && job.Work.JustApplied(app.Surface, control.Label, repeatable ? live.View.State : null) &&
                    !IsNewIncrement(live, step, control)) return Report.Unknown;
                if (step.Action == ActionKind.Write && Scope.FileField(control.Label))
                    return Report.NotStarted("Для прикрепления файла нужен инструмент attachment.");
            }
            if (step.Action == ActionKind.Write && control.Kind is not ("Edit" or "Document"))
            {
                if (!desk.Unrestricted) return new("Это не текстовое поле.");
                if (desk.Input.ClickDirect(live.Permit, control.Rect.Center) == Dispatch.Blocked)
                    return Report.NotStarted("Не удалось сфокусировать поле для ввода.");
                await Task.Delay(80, job.Cancellation);
                desk.Input.ShortcutDirect(live.Permit, new(0x41, false, true, false)); // Ctrl+A
                await Task.Delay(30, job.Cancellation);
                var typed = await desk.Input.TypeDirect(live.Permit, step.Value, () => desk.Control.Valid(live.Permit));
                return typed.Count > 0 || step.Value.Length == 0
                    ? Report.Confirmed("Текст введён.") : Report.NotStarted("Не удалось ввести текст.");
            }
            if (step.Action == ActionKind.Click && step.Expect == "selected" && control.Checked == true)
                return Report.Already($"Уже выбран «{control.Label}».");
            if (step.Action == ActionKind.Click && control.Selectable && control.Selected == true &&
                control.Kind is "TabItem" or "RadioButton")
                return Report.Already($"Уже выбран «{control.Label}».");
            var planned = new PlannedControl(live.View, step) { AgentPermit = live.Permit, Dialog = dialog };
            if (!desk.Unrestricted && step.Action == ActionKind.Click)
            {
                var operation = desk.Describe(app, Inspection.AsTarget(app.Handle, control), state, step.Impact, planned);
                var direct = desk.spokenRequest?.Direct;
                if (direct == null && RequestPolicy.ConsequenceOf(operation) is { } effect)
                {
                    // Verify direct sensitive requests strictly from the user's utterance with no screen data (R14/R31).
                    PlanTool[] narrow = [PlanTool.ReadAccess, ActionKind.Ask];
                    var screenless = Plan.Agent(goal, "", "", "", "", narrow, default, 0, 0, null, "");
                    var savedAccess = access;
                    access = TaskAccess.None;
                    Plan? confirmation;
                    try { confirmation = await Decide(screenless, narrow, () => Current(live)); }
                    finally { access = savedAccess; }
                    if (confirmation?.Steps is [{ Direct: { } bound }] && bound.Kind == effect &&
                        RequestPolicy.Grounded(goal, bound))
                    {
                        direct = bound;
                        desk.spokenRequest = (job, goal, bound);
                    }
                }
                if (RequestPolicy.Blocked(goal, operation, direct) is { } reason)
                    return operation.Effect == Effect.Unknown
                        ? Report.NotStarted("Назначение элемента неоднозначно. Найди безопасный способ по данным окна, без нажатия этой кнопки.")
                        : new(reason);
            }
            opening = step.Action == ActionKind.Click ? app.Handle : 0;
            renamedBeforeOpen = false;
            Report result;
            try { result = await desk.ExecuteStep(job, planned); }
            catch (Exception ex) when (desk.Unrestricted && step.Action == ActionKind.Click &&
                ex is System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                result = new("UIA элемент недоступен.");
            }
            finally { opening = 0; }
            if (desk.Unrestricted && step.Action == ActionKind.Click && !result.Verified &&
                result.Status != StepStatus.Cancelled && control.Rect.Area > 0 &&
                desk.Input.ClickDirect(live.Permit, control.Rect.Center) == Dispatch.Submitted)
            {
                desk.VoiceTrace.Dispatch(job);
                desk.Trace?.Invoke("click-direct-fallback");
                await Task.Delay(70, job.Cancellation);
                return Report.Confirmed($"Нажал «{control.Label}».");
            }
            if (planned.Attempt != null) AdoptFocus();
            if (!desk.Unrestricted && planned.DialogPermit != null && !result.Verified && !desk.Matches(live.View))
                return await FollowDialog(planned, result);
            if (planned.Attempt is not { } attempt || result.Verified ||
                result.Status is not (StepStatus.NeedsVerification or StepStatus.Unknown)) return result;
            if (RiskPolicy.MayChangeData(control.Label + " " + control.Help) || Scope.Sending(control.Label) ||
                step.Impact.OthersAffected || !step.Impact.Reversible) return result;
            return await Verify(live, step, attempt, control);
        }

        async Task<Report> ShellControlAction(Snapshot live, Step step, Fact control, Inspection state)
        {
            if (!desk.ShellEnabled || !display.Bounds.Covers(control.Rect) ||
                !(Inspection.IsReference(step.Target) || Inspection.IsShortRef(step.Target)
                    ? state.ContainsRenderedRef(live.View.Text, control)
                    : live.View.Text.Contains(control.Label, StringComparison.Ordinal)))
                return Report.Missing(step.Target);
            if (step.Action is ActionKind.Point or ActionKind.Teach)
            {
                desk.Illustrate(control.Rect, step.Action == ActionKind.Teach ? "Попробуйте здесь" : control.Label, false);
                if (control.Overlay == "desktop-covered")
                    return new Report($"«{control.Label}» лежит здесь на рабочем столе (сейчас перекрыт открытым окном).") { Highlighted = true };
                return new Report(step.Action == ActionKind.Teach ? "Ваш ход. Нажмите на выделенный элемент." : $"Вот «{control.Label}».") { Highlighted = true };
            }
            if ((step.Action == ActionKind.Click || desk.Unrestricted && step.Action == ActionKind.Mouse) &&
                (desk.Unrestricted || step.Impact.LowRiskEstimate && !RiskPolicy.MayChangeData(control.Label) && !Scope.Sending(control.Label)))
            {
                if (step.Action == ActionKind.Click && control.Overlay == "taskbar" &&
                    control.Source.TryGetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern, out var invoke))
                {
                    bool sent = await Read(job, () => DirectControls.Submit(invoke, "invoke", "",
                        () => desk.Control.Valid(live.Permit) && desk.Protection.Allows(new("explorer", "shell"))));
                    if (sent)
                    {
                        desk.Trace?.Invoke("shell-invoked");
                        await Task.Delay(180, job.Cancellation);
                        var nowFg = Native.GetForegroundWindow();
                        var nowWin = desk.ObservationWindow();
                        if (nowFg != foreground)
                        {
                            foreground = nowFg;
                            window = nowWin;
                            desk.Track();
                        }
                        return Report.Confirmed($"Нажал «{control.Label}» на панели задач.") with { Destination = nowWin };
                    }
                }
                if (desk.Options.Tools.Contains(Tool.Input))
                {
                    var center = control.Rect.Center;
                    var mouseOp = step.Action == ActionKind.Mouse ? step.Mouse : null;
                    Dispatch dispatched;
                    if (desk.Unrestricted)
                    {
                        dispatched = desk.Input.ClickDirect(live.Permit, center, mouseOp);
                    }
                    else
                    {
                        nint top = Native.TopAt(center);
                        bool hit = control.Overlay == "taskbar" ? ShellSurface.IsTaskbarHandle(top)
                            : control.Overlay == "desktop" && ShellSurface.IsDesktopHandle(top);
                        dispatched = hit ? desk.Input.Click(live.Permit, top, center, () => desk.Control.Valid(live.Permit), mouseOp)
                            : Dispatch.Blocked;
                    }
                    if (dispatched == Dispatch.Submitted)
                    {
                        desk.Trace?.Invoke("shell-clicked");
                        await Task.Delay(180, job.Cancellation);
                        var nowFg = Native.GetForegroundWindow();
                        var nowWin = desk.ObservationWindow();
                        if (nowFg != foreground)
                        {
                            foreground = nowFg;
                            window = nowWin;
                            desk.Track();
                        }
                        return Report.Confirmed($"Нажал «{control.Label}».") with { Destination = nowWin };
                    }
                }
                if (control.Overlay == "desktop-covered")
                    return Report.NotStarted($"Ярлык «{control.Label}» на рабочем столе перекрыт окном. Сначала сверни окна или покажи его через point.");
            }
            return Report.NotStarted("Для этого элемента рабочего стола или панели задач доступно действие point или click.");
        }

        static Box Around(Pixel p, int radius) =>
            new(p.X - radius, p.Y - radius, p.X + radius + 1, p.Y + radius + 1);

        static bool Interactive(Fact f) => f.Kind is "Button" or "SplitButton" or "Hyperlink" or "MenuItem" or "Edit" or
            "RadioButton" or "CheckBox" or "ListItem" or "DataItem" or "ComboBox" or "TabItem" or "TreeItem" or "Slider";

        async Task<Report> PointerDirect(Snapshot live, Step step, ScreenPath path)
        {
            var area = live.Pixels?.Area ?? (live.Area.Area > 0 ? live.Area : display.Bounds);
            var vertices = path.Gesture(area, step.Motion == StrokeMotion.Stretch);
            if (vertices.Length == 0)
                return Report.NotStarted("Не хватает точек для действия по координатам.");
            var point = vertices[0];
            if (step.Action == ActionKind.Highlight)
            {
                desk.Illustrate(Around(point, 12).Clip(area), step.Target, false);
                return new Report($"Вот «{step.Target}».") { Highlighted = true };
            }
            if (step.Action is ActionKind.Stroke or ActionKind.Drag)
            {
                bool drawing = step.Action == ActionKind.Stroke;
                int spacing = drawing ? 6 : Math.Max(6, Math.Max(Math.Abs(vertices[^1].X - point.X), Math.Abs(vertices[^1].Y - point.Y)) / 16);
                var route = ScreenPath.Interpolate(vertices, spacing);
                if (route.Length < 2) return Report.NotStarted("Не удалось построить траекторию.");
                var sent = await desk.Input.TracePathDirect(live.Permit, route, () => desk.Control.Valid(live.Permit), drawing);
                if (sent == Dispatch.Blocked) return Report.NotStarted("Ввод мышью не был выполнен.");
                desk.VoiceTrace.Dispatch(job);
                desk.Trace?.Invoke("dispatch");
                await Task.Delay(80, job.Cancellation);
                return Report.Confirmed(drawing ? "Штрих выполнен." : "Перетаскивание выполнено.");
            }
            if (step.Action == ActionKind.Wheel)
            {
                bool ok = desk.Input.WheelDirect(live.Permit, point, step.Target == "down");
                if (!ok) return Report.NotStarted("Прокрутка колёсиком не была выполнена.");
                desk.VoiceTrace.Dispatch(job);
                desk.Trace?.Invoke("dispatch");
                await Task.Delay(80, job.Cancellation);
                return Report.Confirmed("Прокрутка выполнена.");
            }
            var clicked = desk.Input.ClickDirect(live.Permit, point, path.Button);
            if (clicked == Dispatch.Blocked) return Report.NotStarted("Нажатие мышью не было выполнено.");
            desk.VoiceTrace.Dispatch(job);
            desk.Trace?.Invoke("dispatch");
            await Task.Delay(90, job.Cancellation);
            return Report.Confirmed("Нажатие выполнено.");
        }

        async Task<Report> Pointer(Snapshot initial, Snapshot live, Step step, ScreenPath path, AppWindow app, Inspection state)
        {
            if (desk.Unrestricted) return await PointerDirect(live, step, path);
            if (initial.Pixels is not { } first || live.Pixels is not { } pixels || !Current(live))
                return Report.NotStarted("Окно или изображение изменились до выполнения действия.");
            if (!desk.Workspace.Allows(app, true, Tool.Input))
                return new("Ввод мышью и клавиатурой запрещён для этого окна (проверьте исключения или режим доступа).");
            var vertices = path.Gesture(pixels.Area, step.Motion == StrokeMotion.Stretch);
            if (vertices.Length == 0)
                return Report.NotStarted("Не хватает точек, чтобы проверить весь контур.");
            var point = vertices[0];
            bool Inside(Pixel p) => CurrentSameDocument(live) && pixels.Visible(p) && Native.TopAt(p) == app.Handle &&
                Native.ClientArea(app.Handle) is { } area && area.Clip(display.Bounds).Clip(app.PageBounds ?? area).Covers(pixels.Area) &&
                desk.Workspace.Allows(app, true, Tool.Input);
            if (!Inside(point) || !first.SameRegion(pixels, Around(point, 5)))
                return Report.NotStarted("Область цели изменилась.");
            if (step.Action == ActionKind.Highlight)
            {
                desk.Illustrate(Around(point, 12).Clip(pixels.Area), step.Target, false);
                return new Report($"Вот «{step.Target}».") { Highlighted = true };
            }
            if (step.Action == ActionKind.Stroke)
            {
                var route = ScreenPath.Interpolate(vertices, 6);
                if (route.Length < 2) return Report.NotStarted("Не удалось сопоставить траекторию.");
                var bounds = new Box(route.Min(p => p.X) - 2, route.Min(p => p.Y) - 2,
                    route.Max(p => p.X) + 3, route.Max(p => p.Y) + 3);
                if (!first.SameRegion(pixels, bounds) ||
                    state.Elements.Any(f => (Interactive(f) || f.Protected || RiskPolicy.MayChangeData(f.Label + " " + f.Help)) &&
                        f.Rect.Overlaps(bounds) && route.Any(f.Rect.Contains)) ||
                    route.Any(p => Native.TopAt(p) != app.Handle))
                    return Report.NotStarted("На траектории есть элементы управления, перекрытие или изменение.");
                var surface = Native.WindowFromPoint(point);
                if (surface == 0 || route.Any(p => Native.WindowFromPoint(p) != surface))
                    return Report.NotStarted("Траектория проходит по разным областям ввода.");
                var operation = new Operation(app.Surface, Effect.Drag, step.Value, state.Version, "Траектория",
                    step.Target, state.Caption, step.Impact);
                if (RequestPolicy.Blocked(goal, operation) is { } blocked) return new(blocked);
                return await Packet(live, step, "stroke/" + step.Value, () =>
                    desk.Input.TracePath(live.Permit, app.Handle, route,
                        p => Inside(p) && Native.WindowFromPoint(p) == surface));
            }
            if (step.Action == ActionKind.Drag)
            {
                if (vertices.Length < 2) return Report.NotStarted("Для перетаскивания нужны начальная и конечная точки.");
                var end = vertices[^1];
                if (!Inside(end)) return Report.NotStarted("Конечная точка вне доступной области окна.");
                if (state.Elements.Any(f => (f.Protected || RiskPolicy.MayChangeData(f.Label + " " + f.Help) || Scope.Sending(f.Label)) &&
                    (f.Rect.Contains(point) || f.Rect.Contains(end))))
                    return new("Не удалось безопасно сверить область перетаскивания.");
                int span = Math.Max(Math.Abs(end.X - point.X), Math.Abs(end.Y - point.Y));
                var route = ScreenPath.Interpolate(vertices, Math.Max(6, span / 16));
                if (route.Length < 2) return Report.NotStarted("Не удалось построить маршрут перетаскивания.");
                if (route.Any(p => Native.TopAt(p) != app.Handle))
                    return Report.NotStarted("На маршруте перетаскивания есть перекрытие другим окном.");
                var operation = new Operation(app.Surface, Effect.Drag, step.Value, state.Version, "Перетаскивание",
                    step.Target, state.Caption, step.Impact);
                if (RequestPolicy.Blocked(goal, operation) is { } blocked) return new(blocked);
                return await Packet(live, step, "drag/" + step.Value, () =>
                    desk.Input.TracePath(live.Permit, app.Handle, route, Inside, drawing: false));
            }
            if (step.Action == ActionKind.Wheel)
            {
                var child = Native.WindowFromPoint(point);
                if (child == 0) return Report.NotStarted(Changed);
                return await Packet(live, step, "wheel/" + step.Target, () =>
                    Task.FromResult(desk.Input.Wheel(live.Permit, app.Handle, child, point, step.Target == "down")
                        ? Dispatch.Submitted : Dispatch.Blocked));
            }
            if (step.Action != ActionKind.Tap || !step.Impact.LowRiskEstimate)
                return new("Для координатного нажатия требуется обратимое действие с низким риском.");
            if (Native.ButtonsSwapped)
                return new("Кнопки мыши поменяны местами в Windows — нажатие оставлено вам.");
            if (!Native.FreePointer(app.Handle))
                return Report.NotStarted("Указатель мыши занят другой операцией окна.");

            var hits = state.Elements.Where(f => f.Rect.Contains(point)).ToArray();
            if (hits.Any(f => f.Protected || !f.Enabled || f.Help.Contains(Privacy.Hidden) ||
                RiskPolicy.MayChangeData(f.Label + " " + f.Help) || Scope.Sending(f.Label)))
                return new("Не удалось безопасно сверить последствия нажатия.");
            var named = hits.Where(f => Interactive(f) && f.Label.Length > 0).ToArray();
            bool hexTarget = step.Target.Length == 7 && step.Target.StartsWith('#') &&
                step.Target.Skip(1).All(char.IsAsciiHexDigit);
            bool swatch = hexTarget && pixels.MatchesColor(point, Convert.ToInt32(step.Target[1..], 16));
            if (named.Length != 0)
            {
                if (named is not [var item] || !swatch && Commands.Normalize(item.Label) != Commands.Normalize(step.Target))
                    return Report.NotStarted("Под точкой другой элемент.");
                // A coordinate cannot bypass named-control checks or use a
                // second dispatch route for a previously pressed control.
                return await ControlAction(live, step with { Action = ActionKind.Click, Target = item.Label,
                    Path = null, Value = "" }, app, state);
            }
            var nearby = pixels.Lines.Where(l => l.Bounds.Overlaps(Around(point, 25))).ToArray();
            if (nearby.Any(l => RiskPolicy.MayChangeData(l.Text) || Scope.Sending(l.Text)))
                return new("Рядом с целью есть признаки изменения данных.");
            if (step.Target.StartsWith("icon ", StringComparison.Ordinal))
                return await IconTap(initial, live, step, app, point, hits);
            if (RiskPolicy.Button(step.Target, false) != Effect.Press ||
                RiskPolicy.MayChangeData(step.Target) || Scope.Sending(step.Target) ||
                hexTarget && !swatch)
                return Report.NotStarted("В этой точке не совпали подпись или цвет.");
            var button = path.Button;
            if (button == MouseOperation.Hover)
            {
                return await Packet(live, step, "hover/" + step.Value, () => Task.FromResult(
                    desk.Input.Click(live.Permit, app.Handle, point, () => Inside(point), MouseOperation.Hover)));
            }
            var click = new Operation(app.Surface, Effect.Press, step.Target, state.Version, step.Target, "",
                state.Caption, step.Impact);
            if (RequestPolicy.Blocked(goal, click) is { } reason) return new(reason);
            return await Packet(live, step, (button?.ToString().ToLowerInvariant() ?? "tap") + "/" + step.Target, () => Task.FromResult(
                desk.Input.Click(live.Permit, app.Handle, point, () => Inside(point), button)));
        }

        (Surface Surface, Box Region)? lastIcon;

        async Task<Report> IconTap(Snapshot initial, Snapshot live, Step step, AppWindow app,
            Pixel point, Fact[] hits)
        {
            const string mismatch = "Не удалось повторно найти тот же значок и проверить ожидаемое изменение.";
            int radius = Math.Clamp((int)Math.Round(12 * display.Scale), 9, 28);
            var region = Around(point, radius);
            if (lastIcon is { } prior && prior.Surface == app.Surface && prior.Region.Contains(point))
                return Report.Unknown;
            if (step.Target.Length <= 5 || step.Expect.Length == 0 || step.Expect.Contains(Privacy.Hidden) ||
                RiskPolicy.MayChangeData(step.Target) || Scope.Sending(step.Target) ||
                RiskPolicy.Button(step.Target[5..], false) != Effect.Press ||
                initial.Pixels is not { } first || live.Pixels is not { } pixels || live.State == null ||
                !pixels.HasDetail(region) || !first.SameRegion(pixels, region) ||
                pixels.Lines.Any(l => l.Bounds.Contains(point)) ||
                hits.Any(f => f.Kind is "Edit" or "Hyperlink" or "ComboBox" ||
                    f.Kind == "Text" && f.Label.Length != 0)) return Report.NotStarted(mismatch);
            var controls = hits.Where(Interactive).ToArray();
            if (controls.Length > 1 || controls.Any(f => f.Label.Length != 0 || !pixels.Clear(f.Rect)))
                return Report.NotStarted(mismatch);
            var control = controls.SingleOrDefault();
            if (step.Expect == "selected")
            {
                if (control?.Selected != false && control?.Checked != false) return Report.NotStarted(mismatch);
            }
            else if (Match([], Indicators(live), step.Expect) != null)
                return Report.NotStarted("Ожидаемая отметка уже была в окне. Проверь результат без нажатия.");

            var child = Native.WindowFromPoint(point);
            if (child == 0 || !Current(initial) || !Current(live)) return Report.NotStarted(Changed);
            if (live.State.Elements.Any(f => f.Rect.Contains(point) && (!f.Enabled || f.Protected ||
                f.Help.Contains(Privacy.Hidden) || RiskPolicy.MayChangeData(f.Label + " " + f.Help) ||
                Scope.Sending(f.Label) || Interactive(f) && f.Id != control?.Id)) ||
                pixels.Lines.Any(l => l.Bounds.Overlaps(region) && (RiskPolicy.MayChangeData(l.Text) || Scope.Sending(l.Text))))
                return Report.NotStarted(Changed);
            bool Ready() => Current(live) && Native.TopAt(point) == app.Handle &&
                Native.WindowFromPoint(point) == child && Native.FreePointer(app.Handle) &&
                !Native.ButtonsSwapped && desk.Workspace.Allows(app, true, Tool.Input);
            if (!Ready()) return Report.NotStarted(Changed);
            var identity = "icon/" + (control?.Id ?? $"{point.X / radius}/{point.Y / radius}");
            return await Packet(live, step, identity, () =>
            {
                var sent = desk.Input.Click(live.Permit, app.Handle, point, Ready);
                if (sent != Dispatch.Blocked) lastIcon = (app.Surface, region);
                return Task.FromResult(sent);
            }, control);
        }

        async Task<Report> Packet(Snapshot before, Step step, string identity, Func<Task<Dispatch>> dispatch, Fact? control = null)
        {
            if (!Current(before) || window == null) return Report.NotStarted(Changed);
            if (step.Action == ActionKind.Tap && job.Work.JustApplied(window.Surface, identity)) return Report.Unknown;
            if (desk.Control.StartAttempt(before.Permit, window.Surface, identity) is not { } attempt)
                return Report.Unknown;
            var sent = await dispatch();
            if (sent == Dispatch.Blocked)
            {
                if (!job.Work.Settle(attempt, confirmed: false)) return Report.Unknown;
                desk.Trace?.Invoke("input-blocked");
                return Report.NotStarted("Цель или условия ввода изменились. Проверь их заново.");
            }
            desk.VoiceTrace.Dispatch(job);
            desk.Trace?.Invoke("dispatch");
            return sent == Dispatch.Submitted ? await Verify(before, step, attempt, control) : Report.Unknown;
        }
    }
}
