using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // Never serialized. This binds a decision made without screen content
    // to the same foreground window until its first real inspection.
    sealed record WindowBinding(string Caption, Box Bounds)
    {
        internal bool Matches(nint handle) => Native.GetWindowRect(handle, out var current) &&
            current == Bounds && Privacy.Clean(Native.Title(handle)) == Caption;
    }

    sealed record View(AppWindow? Window, Display Screen, long Rules, string State, string Text, PageImage? Picture = null)
    {
        internal nint Anchor { get; init; }
        internal WordLine[] Lines { get; init; } = [];
        internal bool HasSelection { get; init; }
        internal WindowBinding? Binding { get; init; }
        internal string[] StatusLines { get; init; } = [];
        internal ControlChoice[] Choices { get; init; } = [];
        internal ScreenRow[] Rows { get; init; } = [];
        internal Inspection? Controls { get; init; }
        internal Permit? ReadPermit { get; init; }
        internal Web.Viewport? Page { get; init; }
        internal Slider[] Scales { get; init; } = [];
        internal bool SameScales(View other) => Scales.SequenceEqual(other.Scales);
    }

    bool Matches(View view)
    {
        if (closed || !Active || view.Screen != Screen || view.Rules != Protection.Revision) return false;
        if (view.Window == null) return true;
        if (view.Anchor != 0)
            return (Workspace.Directed(view.Window, view.Anchor) ||
                Native.GetForegroundWindow() == view.Window.Handle && Workspace.Identify(view.Window.Handle) == view.Window &&
                Workspace.Allows(view.Window)) &&
                (view.Binding == null || view.Binding.Matches(view.Window.Handle));
        return view.Window.Handle == target && Workspace.Identify(target) == view.Window && Workspace.Visible(view.Window)
            && Native.GetForegroundWindow() == target &&
            (view.Binding == null || view.Binding.Matches(target));
    }

    AppWindow? ObservationWindow()
    {
        Track();
        var window = Workspace.Identify(target);
        return window != null && Workspace.Visible(window) && target == Native.GetForegroundWindow() ? window : null;
    }

    static ControlChoice[] VisibleChoices(Inspection inspection)
    {
        var hints = new List<ControlChoice>();
        var adjustments = new List<ControlChoice>();
        foreach (var group in inspection.Elements.GroupBy(f => Commands.Normalize(f.Label)))
        {
            if (group.Key.Length == 0 || Inspection.ControlWithCaption(group) is not { } control) continue;
            ActionKind? action = control switch
            {
                { Checked: true } => ActionKind.Off,
                { Checked: false } => ActionKind.On,
                { Selectable: true, Selected: false } => ActionKind.Select,
                { Kind: "Button" or "Hyperlink" } => ActionKind.Click,
                _ => null
            };
            if (action.HasValue) hints.Add(new(action.Value, control.Label));
            if (group.Count() > 1) continue;
            if (control.Expanded is { } expanded)
                adjustments.Add(new(ActionKind.Control, control.Label, expanded ? WidgetAction.Collapse : WidgetAction.Expand));
            if (control.Scale is { Valid: true })
                foreach (var mode in new[] { WidgetAction.Set, WidgetAction.Percent, WidgetAction.Increase, WidgetAction.Decrease })
                    adjustments.Add(new(ActionKind.Control, control.Label, mode));
        }
        return [.. hints, .. adjustments];
    }

    async Task<View> Examine(Job job, AppWindow? window, bool image, string? focus = null, Permit? check = null,
        bool defer = false, bool guardSelection = false, bool suggest = false, StepReading? previous = null)
    {
        job.Cancellation.ThrowIfCancellationRequested();
        var revision = Protection.Revision;
        var display = Screen;
        var empty = new View(null, display, revision, "none", "");
        if (window == null) return empty;
        if (window.Handle != target || Native.GetForegroundWindow() != target) throw new StaleView();
        View Deferred()
        {
            if (!Native.GetWindowRect(target, out var area)) throw new StaleView();
            var binding = new WindowBinding(Privacy.Clean(Native.Title(target)), area);
            return new(window, display, revision, $"{window.Handle}/unread", "") { Binding = binding };
        }
        if (defer) return Deferred();
        var recent = check == null && !image ? previous?.Take(this, window) : null;
        Trace?.Invoke(recent == null ? "inspect-controls" : "result-as-view");
        var labels = new List<Caption>();
        Inspection? controls = null;
        ControlChoice[] choices = [];
        List<Slider>? scales = null;
        string text = "", version = "";
        if (Workspace.Allows(window))
        {
            bool selected = false;
            var inspection = await Read(job, () =>
            {
                if (!Workspace.Allows(window)) return null;
                var state = recent ?? Inspection.Read(window, display, job.Cancellation);
                if (guardSelection && !window.Surface.Browser &&
                    Fields.HasSelection(window, Workspace, state, job.Cancellation))
                {
                    selected = true;
                    return state;
                }
                return WidgetState.IncludeScales(state, window, Workspace, job.Cancellation);
            });
            // A newly opened window can replace its initial page while UIA is enumerating it.
            // Do not pay for a request with the old title and the new controls.
            if (inspection == null || !Workspace.Allows(window) || Workspace.Identify(window.Handle) != window ||
                inspection.Caption != Privacy.Clean(Native.Title(window.Handle))) throw new StaleView();
            if (selected) return Deferred() with { HasSelection = true };
            version = inspection.Version;
            controls = inspection;
            if (suggest) choices = VisibleChoices(inspection);
            text = $"{window.Surface.App}\n{inspection.Caption}\n";
            foreach (var f in inspection.Elements)
            {
                // A safe visible link label remains useful even when its URL
                // contains a private query. Never project the underlying URL.
                if (f.Protected && (f.LinkVersion == null || f.Label.Contains(Privacy.Hidden))) continue;
                // TogglePattern.Value describes state, never the accessible name.
                // Keep the text used for pointing identical to the UIA lookup key.
                string detail = f.Kind == "Hyperlink" || f.Checked.HasValue ? "" : f.Value;
                if (f.Scale is { } scale)
                {
                    (scales ??= []).Add(scale);
                    detail = $"(от {scale.Minimum} до {scale.Maximum}, сейчас {scale.Current})";
                }
                else if (f.Kind == "Slider") detail = "(шкала неизвестна)";
                var line = HideLocalPaths(Privacy.Clean($"{f.Label} {detail}")).Trim();
                if (line.Length == 0) continue;
                string role = f.Enabled ? f.Kind : $"{f.Kind} (недоступно)";
                if (f.Checked is bool active) role += active ? " [checked=true]" : " [checked=false]";
                labels.Add(new(line, f.Rect, role));
            }
        }
        // Never add a second, possibly unlabelled OCR reading of a field already masked by UI Automation.
        if (labels.Count == 0 && Workspace.Allows(window, false, Tool.Input))
        {
            var ocr = await Ocr(job, window, AppLocale.OcrLanguageTag(Options.Language));
            if (ocr != null)
            {
                version = ocr.Version;
                controls = null;
                choices = [];
                labels.AddRange(ocr.Lines.Where(l => !l.Text.Contains(Privacy.Hidden) && !LooksLikeSharePath(l.Text))
                    .Select(l => new Caption(l.Text, l.Bounds, "")));
            }
        }
        var rows = ScreenRow.Arrange(labels);
        text += string.Join("\n", rows.Select(r => r.Description));
        var facts = labels.Select(c => new WordLine(c.Text, c.Bounds)).ToArray();
        PageImage? projection = null;
        if (image && facts.Length > 0 && Native.GetWindowRect(window.Handle, out var bounds))
        {
            var area = display.Bounds.Clip(bounds);
            projection = Reading.DecisionImage(facts, area, Options.Vision, Native.Cursor(), focus);
            text = $"Защищённое изображение {projection.Width}×{projection.Height}. " +
                (area == projection.Area ? "Обзор окна." : "Фрагмент окна.") + "\n" + text;
        }
        var view = new View(window, display, revision, $"{window.Handle}/{version}", HideLocalPaths(Privacy.Clean(text)), projection)
        {
            Lines = facts, Rows = rows, Controls = controls, Choices = choices,
            StatusLines = [.. labels.Where(c => c.Kind is "Text" or "StatusBar" or "").Select(c => c.Text)],
            ReadPermit = check, Scales = scales?.ToArray() ?? []
        };
        if (!Matches(view)) throw new StaleView();
        return view;
    }

    static string Short(string text, int limit) => text.Length <= limit ? text : text[..limit] + "…";

    async Task<Report> OpenDestination(Job job, Step step)
    {
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools);
        if (step.Action == ActionKind.Search)
        {
            string configured = step.Target == "images" ? Options.Search.Images : Options.Search.General;
            string template = step.Target is "browser" or "images" ? configured : step.Target;
            Uri? address = WebSearch.Address(template, step.Value);
            if (address == null && Unrestricted && Uri.TryCreate(template.Replace("{query}", Uri.EscapeDataString(step.Value)), UriKind.Absolute, out var directUri) &&
                directUri.Scheme is "http" or "https")
                address = directUri;
            if (ObservationWindow() is { } browser && NativeBrowser(browser))
            {
                if (!Unrestricted && step.Target is not ("browser" or "images") && configured.Length > 0)
                    return new("Предложенный адрес отличается от выбранной службы поиска. Запрос не отправлен.", true);
                if (address == null) return new("Проверьте поисковый адрес и текст запроса. Запрос не отправлен.", true);
                return await NavigateBrowser(job, browser, address);
            }
            if (Unrestricted && address != null)
                return await OpenExternalUrl(job, address, $"Открыта страница поиска «{step.Value}».");
            return await SearchBrowser(job, step.Value, step.Target, step.Impact, inputGeneration);
        }
        if (!Unrestricted && !step.Impact.LowRiskEstimate) return new("Не удалось проверить последствия перехода.");
        if (step.Action == ActionKind.Switch) return await FocusApp(job, step.Target);
        var name = Commands.Normalize(step.Target);
        if (name == "browser") return await DefaultBrowser(job, step.Impact, step.NewWindow);
        if (name == "tab")
            return ObservationWindow() is { } current && NativeBrowser(current)
                ? await NavigateBrowser(job, current, null)
                : await Browser(job, newTab: true, forecast: step.Impact);
        if (name == "draft") return await NewDraft(job, "");
        if (Unrestricted && Uri.TryCreate(step.Target, UriKind.Absolute, out var openUri) && openUri.Scheme is "http" or "https")
            return await OpenExternalUrl(job, openUri, $"Открыта страница {openUri.IdnHost}.");
        if (!Unrestricted && !Scope.RegistrationName(step.Target)) return new("Недопустимое имя приложения.");
        if (Scope.RegistrationName(step.Target))
        {
            var launched = await NamedProgram(job, name, step.Impact, step.NewWindow, step.Complete);
            if (launched != null) return launched;
        }
        if (Unrestricted)
            return await LaunchShellTarget(job, step.Target);
        return Report.NotStarted("Не нашёл однозначного соответствия в списке программ Windows.");
    }

    async Task<Report> OpenExternalUrl(Job job, Uri address, string summary)
    {
        if (ObservationWindow() is { } browser && NativeBrowser(browser))
            return await NavigateBrowser(job, browser, address);
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            await Task.Delay(700, job.Cancellation);
            Track();
            return Report.Confirmed(summary) with { Destination = ObservationWindow() };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report.NotStarted("Не удалось открыть ссылку: " + ex.Message);
        }
    }

    async Task<Report> LaunchShellTarget(Job job, string targetName)
    {
        if (string.IsNullOrWhiteSpace(targetName)) return Report.NotStarted("Пустое имя запуска.");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(targetName.Trim()) { UseShellExecute = true });
            await Task.Delay(700, job.Cancellation);
            Track();
            return Report.Confirmed($"Запущено «{targetName.Trim()}».") with { Destination = ObservationWindow() };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Report.NotStarted($"Не удалось запустить «{targetName.Trim()}»: {ex.Message}");
        }
    }

    Report PresentAnswer(View view, Step step, bool shared)
    {
        // Describe only the scope of the final screen observation. Neither
        // earlier history nor the model's conclusion is verified by this.
        string? scope = !shared || view.Window == null ? null :
            view.Window.Surface.Browser ? "в запросе одна вкладка" : "в запросе одно окно";
        var reply = Report.Narrate(step) with { ReadingScope = scope };
        if (step.Target.Length == 0) return reply;
        var rows = view.Rows.Where(r => ScreenQuote.Contains(r.Text, step.Target)).Take(2).ToArray();
        if (rows.Length > 1) return new("Есть несколько совпадений. Какую строку выбрать?", true);
        if (rows.Length == 0 || step.Expect.Length > 0 && !ScreenQuote.Contains(rows[0].Text, step.Expect))
            return new("Не удалось сверить ответ с видимой строкой. Где посмотреть подробности?", true);
        if (view.Window == null || !Matches(view) || !Workspace.At(view.Window, rows[0].Bounds))
            return new(Changed, true);
        Illustrate(rows[0].Bounds, Short(step.Target, 55), false);
        return reply;
    }

    async Task<Report> ExecuteStep(Job job, PlannedControl action)
    {
        var step = action.Step;
        var view = action.Origin;
        if (step.Action is ActionKind.Scroll or ActionKind.Find)
        {
            if (!step.Impact.LowRiskEstimate)
                return new("Уточните последствия прокрутки. " + step.Impact.Explanation, true);
            return step.Navigation is { } query ? await Navigate(job, query, view) : new(NoTools, true);
        }
        if (step.Action == ActionKind.Mouse) return await UseMouse(job, step, view);
        if (step.Action == ActionKind.Control) return await AdjustWidget(job, step, view);
        if (step.Action == ActionKind.Attachment)
            return await Attach(job, step, view);
        if (step.Action == ActionKind.Write)
            return await Edit(job, new(EditKind.Write, step.Target, step.Value), step.Impact, view.Window);
        Intent? intent = step.Action switch
        {
            ActionKind.On => Intent.SetOn, ActionKind.Off => Intent.SetOff, ActionKind.Click => Intent.Click,
            ActionKind.Select => Intent.Select, ActionKind.Point => Intent.Point, ActionKind.Teach => Intent.Teach, _ => null
        };
        if (intent == null) return new("Этот способ управления пока недоступен. Как продолжить?", true);
        var result = await Act(job, new(intent.Value, step.Target), step.Impact, planned: action);
        return step.Action == ActionKind.Teach ? result with { Speak = true } : result;
    }
}
