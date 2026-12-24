using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    List<PlanTool> InitialAgentTools(AppWindow? app, bool aside)
    {
        var tools = AccessPlan.InitialTools(CurrentCard != null, aside);
        if (!aside && app != null && NativeBrowser(app) && Options.Search.General.Length == 0)
            tools.Add(new(ActionKind.Search, "template"));
        return tools;
    }

    sealed partial class AgentRun
    {
        AppWindow? page;
        PageNavigation? navigation;

        List<PlanTool> Available(Snapshot sample)
        {
            if (access == TaskAccess.None)
                return desk.InitialAgentTools(uncertain || acted || refreshed ? null : window,
                    suspended != null && CanResume(suspended));
            List<PlanTool> tools = [ActionKind.Ask];
            if (!desk.Unrestricted && Has(TaskAccess.History))
            {
                tools.Add(ActionKind.Answer);
                return tools;
            }
            // Pixel evidence has a local identity, not a text label in the document.
            tools.Add(proof != null && (proof.Recheck != null || confirmedTrace != null || confirmedIcon != null)
                ? PlanTool.Recheck : ActionKind.Check);
            if ((desk.Unrestricted || !refreshed) && !restrictedText && Has(TaskAccess.View)) tools.Add(ActionKind.Look);
            if (!desk.Unrestricted && (uncertain || job.Work.Summary.Unresolved != 0)) return tools;
            tools.Add(ActionKind.Answer);
            if (Has(TaskAccess.View) || Has(TaskAccess.Tools)) tools.Add(ActionKind.Note);
            if (sample.View.Anchor == 0 && dialog == null)
            {
                tools.AddRange([ActionKind.Clock, ActionKind.Cost, ActionKind.Privacy, ActionKind.Monitor, ActionKind.Annotate]);
                if (desk.CurrentCard != null) tools.Add(ActionKind.Redisplay);
            }
            if (!desk.Unrestricted && Has(TaskAccess.Sources))
            {
                if (CanCompareSources) tools.Add(ActionKind.Sources);
                return tools;
            }
            if (sample.View.Anchor != 0)
            {
                if (CanAct && sample.State != null && window != null && desk.Workspace.Directed(window, sample.View.Anchor, true))
                    tools.AddRange([ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select]);
                if (CanAct && desk.Options.Tools.Contains(Tool.Integration)) tools.Add(PlanTool.SelectedWindow);
                return tools;
            }
            bool integration = desk.Options.Tools.Contains(Tool.Integration);
            bool automation = desk.Options.Tools.Contains(Tool.Automation);
            if ((Has(TaskAccess.View) || restrictedText) && window is { Surface.Browser: false } && automation)
            {
                if (restrictedText || sample.View.HasSelection) tools.Add(ActionKind.Fragment);
                if (CanEdit) tools.Add(ActionKind.Range);
                if (Has(TaskAccess.Clipboard) && integration && desk.ClipboardPort != null) tools.Add(ActionKind.Clipboard);
                if (!restrictedText && desk.Languages != null) tools.Add(ActionKind.Language);
            }
            else if (desk.Unrestricted && Has(TaskAccess.Clipboard) && integration && desk.ClipboardPort != null)
            {
                tools.Add(ActionKind.Clipboard);
            }
            if (Has(TaskAccess.Tools))
            {
                tools.Add(ActionKind.Recall);
            }
            if (Has(TaskAccess.Tools) && integration)
            {
                tools.Add(ActionKind.Status);
                if (desk.DeviceControls is { Controls.Count: > 0 } devices) tools.Add(PlanTool.Devices(devices.Controls));
                tools.Add(new(ActionKind.Files, Files.LocalFolder.Available(desk.Options.Folders, goal)));
                var registered = desk.Options.FileTools.Where(desk.CanUse).Select(t => t.Description).ToArray();
                if (Has(TaskAccess.Manage) && registered.Length != 0) tools.Add(new(ActionKind.Transform, string.Join(" | ", registered)));
            }
            if (!Has(TaskAccess.View) || preparedSelection != null) return tools;
            if (integration && dialog == null)
            {
                tools.Add(ActionKind.Windows);
                if (desk.DescribedPrograms().Length > 0) tools.Add(ActionKind.Programs);
                if (CanAct)
                {
                    tools.AddRange([ActionKind.Open, ActionKind.Switch, ActionKind.Return]);
                    if (desk.ActiveFrame() != null) tools.Add(PlanTool.Window());
                    if (desk.Unrestricted || PageLink.RequestedBy(goal) != null) tools.Add(ActionKind.Visit);
                    var service = desk.Options.Search.General.Length > 0 ? "browser" : "template";
                    tools.Add(new(ActionKind.Search, service + (desk.Options.Search.Images.Length > 0 ? ",images" : "")));
                }
            }
            if (sample.State == null)
            {
                if (desk.Unrestricted && CanAct)
                {
                    tools.AddRange([ActionKind.Key, ActionKind.Type]);
                    if (sample.View.Picture != null)
                        tools.AddRange([ActionKind.Tap, ActionKind.Drag, ActionKind.Wheel, ActionKind.Highlight]);
                }
                return tools;
            }
            if (window == null || ShellSurface.IsShellWindow(window.Handle))
            {
                tools.AddRange([ActionKind.Point, ActionKind.Teach]);
                if (CanAct)
                {
                    tools.Add(ActionKind.Click);
                    if (desk.Unrestricted)
                    {
                        tools.AddRange([ActionKind.Key, ActionKind.Type, ActionKind.Mouse]);
                        if (sample.View.Picture != null)
                            tools.AddRange([ActionKind.Tap, ActionKind.Drag, ActionKind.Wheel, ActionKind.Highlight]);
                    }
                }
                return tools;
            }
            if (CanWatch(sample.View)) tools.Add(ActionKind.Watch);
            if (desk.CanReadPage(window)) tools.Add(ActionKind.Layout);
            if (words is { Length: > 0 } && !acted && automation && Pointing.Available(words, desk.Observer.Memory, display.Handle))
                tools.Add(ActionKind.Gesture);
            tools.AddRange([ActionKind.Point, ActionKind.Teach]);
            if (sample.View.Picture != null) tools.Add(ActionKind.Highlight);
            if (!CanAct) return tools;
            tools.AddRange([ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select, ActionKind.Write,
                ActionKind.Scroll, ActionKind.Find]);
            if (automation) tools.AddRange([ActionKind.Control, ActionKind.Attachment, ActionKind.Document]);
            if (desk.MouseAvailable) tools.Add(ActionKind.Mouse);
            if (desk.Unrestricted || desk.Workspace.Allows(window, true, Tool.Input))
            {
                tools.AddRange([ActionKind.Type, ActionKind.Key]);
                if (sample.View.Picture != null)
                    tools.AddRange([ActionKind.Tap, ActionKind.Stroke, ActionKind.Drag, ActionKind.Wheel]);
            }
            OfferComparisons(sample.View, sample.View.Text, VisibleChoices(sample.State), tools);
            return tools;
        }

        static bool IsTool(ActionKind action) => action is ActionKind.Monitor or ActionKind.Privacy or ActionKind.Cost
            or ActionKind.Clock or ActionKind.Recall or ActionKind.Return or ActionKind.Annotate or ActionKind.Redisplay
            or ActionKind.Watch or ActionKind.Gesture or ActionKind.Tab or ActionKind.Sources or ActionKind.Programs
            or ActionKind.Range or ActionKind.Language or ActionKind.Clipboard or ActionKind.Fragment or ActionKind.Files
            or ActionKind.Status or ActionKind.Device or ActionKind.Windows or ActionKind.Layout or ActionKind.Transform;

        void RememberResult(Report result, Surface? source = null)
        {
            last = result.LocalOnly && !desk.Unrestricted ? "Локальный шаг проверен." : result.Text;
            if (!result.LocalOnly || desk.Unrestricted)
            {
                desk.History.Remember(Speaker.Result, last, source);
                desk.Session.RecordAction("tool", source?.App ?? "system", last, source);
            }
            verified++;
            acted = true;
            proof = result;
            confirmedValue = result.Observed;
            confirmedTrace = null;
            confirmedIcon = null;
            if (result.Status == StepStatus.Applied) progress.Advanced();
        }

        bool Concluded(Step step, Report result, Surface origin)
        {
            RememberResult(result, origin);
            return step.Complete || !desk.Unrestricted && result.LocalOnly;
        }

        Report? FinishTool(Step step, Report result)
        {
            if (result.Status == StepStatus.Cancelled || result.EditedOverlay) return result;
            if (!desk.Unrestricted && !result.Verified) return result;
            if (Concluded(step, result, result.Destination?.Surface ?? window?.Surface ??
                new Surface("AERIS", "tool"))) return result;
            if (result.Destination is { } destination)
            {
                FollowForegroundMonitor();
                window = destination;
                foreground = result.Anchor != 0 ? 0 : destination.Handle;
                desk.Track();
            }
            CarrySnapshot(null);
            refreshed = false;
            return null;
        }

        async Task<Report?> ToolTurn(Plan plan, Snapshot initial, ListedWindow? active, TabSet? tabs,
            InputFocus? focus, long overlay)
        {
            var step = plan.Steps[0];
            var view = initial.View;
            var permit = initial.Permit;
            if (!desk.Unrestricted && !Current(initial)) throw new StaleView();
            if (preparedSelection is { } prior && prior.Window != window) return SelectionChanged;
            Report? Wrap(Report? outcome) =>
                outcome == null ? null : desk.Unrestricted ? FinishTool(step, outcome) : outcome;
            switch (step.Action)
            {
                case ActionKind.Clock:
                    return Wrap(Report.Confirmed(DateTime.Now.ToString("Сейчас HH:mm.")));
                case ActionKind.Cost:
                    return Wrap(TryChoice<Period>(step.Target, out var period) ? await desk.CostReport(period) : new(NoTools));
                case ActionKind.Privacy:
                    if (!TryChoice<ExclusionType>(step.Target, out var type) ||
                        step.Value is not ("exclude" or "restore" or "persist") ||
                        step.Value == "persist" && type != ExclusionType.Site) return Wrap(new(NoTools));
                    return Wrap(desk.ApplyExclusion(type, step.Value == "restore", step.Value == "persist"));
                case ActionKind.Monitor:
                    var displays = Display.All();
                    if (!int.TryParse(step.Target, out var index) || index < 1 || index > displays.Length)
                        return Wrap(new("Такого монитора нет."));
                    desk.Switch(displays[index - 1]);
                    if (desk.Unrestricted)
                    {
                        display = desk.Screen;
                        location = desk.screenRevision;
                        foreground = Native.GetForegroundWindow();
                        window = desk.ObservationWindow();
                        CarrySnapshot(null);
                    }
                    return Wrap(Report.Confirmed("Выбран монитор " + index + ".") with { Destination = window });
                case ActionKind.Annotate:
                    return Wrap(desk.EditAnnotation(step.Annotation!, overlay, location));
                case ActionKind.Redisplay:
                    if (desk.CurrentCard is not { } card || desk.annotationRevision != overlay) return new(Changed);
                    desk.Message(card.Text, card.Heading);
                    return Report.Confirmed("") with { LocalOnly = true, EditedOverlay = true };
                case ActionKind.Recall:
                    return Wrap(Recall(step));
                case ActionKind.Return:
                    return Wrap(await desk.ReturnToWindow(job, (step.Target, desk.Observer.Memory.MatchingWindows(step.Target, display.Handle))));
                case ActionKind.Watch: return Wrap(await WatchTurn(step, view));
                case ActionKind.Gesture: return Wrap(await desk.Gesture(job, step.Gesture!, goal, words!, step.Impact));
                case ActionKind.Tab: return tabs == null ? Wrap(new(NoTools)) : await TabTurn(step, tabs, view, permit);
                case ActionKind.Sources: return Wrap(await CompareSources(step, active, view, permit));
                case ActionKind.Programs: return await ChooseProgram(step, view);
                case ActionKind.Range: return Wrap(await RangeTurn(step, window, focus, view, permit));
                case ActionKind.Language: return Wrap(await LanguageTurn(step, window, focus, view, permit));
                case ActionKind.Clipboard: return Wrap(await ClipboardTurn(step, window, view, permit));
                case ActionKind.Fragment: return Wrap(await FragmentTurn(step, window, view, permit));
                case ActionKind.Files: return Wrap(await FolderTurn(step, view));
                case ActionKind.Transform: return Wrap(await desk.Transform(job, step));
                case ActionKind.Status: return await SystemStatus(plan.Steps, view);
                case ActionKind.Device: return await DeviceTurn(step, view);
                case ActionKind.Windows:
                    if (!desk.Unrestricted && !progress.TryStart(step, view.State)) return new("Расположение окон уже проверено.");
                    return await WindowTurn(permit);
                case ActionKind.Layout:
                    if (!desk.CanReadPage(window)) throw new PageUnavailable();
                    page = window;
                    return null;
                default: return Wrap(new(NoTools));
            }
        }

        static bool TryChoice<T>(string text, out T value) where T : struct, Enum =>
            Enum.TryParse(text, true, out value) && string.Equals(value.ToString(), text, StringComparison.OrdinalIgnoreCase);

        Report Recall(Step step)
        {
            string? found = step.Target switch
            {
                "video" => desk.videoNote,
                "screen" when desk.Observer.Memory.Recall(step.Value, display.Handle) is
                    { Summary: { Length: > 0 } summary, Source: { } source } && desk.Protection.Allows(source)
                    => Short(summary, 1200),
                _ => null
            };
            return new Report(found ?? "В этом сеансе нет подходящего наблюдения.") { LocalOnly = true };
        }

        async Task<Report?> PageTurn(AppWindow tab)
        {
            var permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            var view = await desk.ExaminePage(job, tab);
            bool Valid() => Current() && desk.Control.Valid(permit) && desk.Matches(view) && desk.CanReadPage(tab);
            List<PlanTool> tools = [ActionKind.Ask];
            if (navigation == null) tools.Add(ActionKind.Answer);
            else tools.Add(ActionKind.Check);
            if (CanAct && view.Page is { Plain: true } && desk.Workspace.Allows(tab, true, Tool.Input))
                tools.Add(ActionKind.Arrow);
            var plan = await Decide(Plan.ToolResult(goal, tools, PlanTopic.Page, view.Text, last, navigation != null), tools, Valid);
            if (!Valid() || plan?.Steps is not [var step]) return new(Changed);
            if (step.Action is ActionKind.Ask or ActionKind.Answer) return Report.Narrate(step);
            if (step.Action == ActionKind.Check) return navigation!.Finish(step, view);
            if (!progress.TryStart(step, view.State)) return Report.Unknown;
            navigation ??= new(desk, job, goal);
            var result = await navigation.Press(step, view);
            last = navigation.Last;
            return result;
        }
    }
}
