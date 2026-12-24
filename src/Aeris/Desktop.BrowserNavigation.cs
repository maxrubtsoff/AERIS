using System.Windows.Automation;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    bool NativeBrowser(AppWindow app) => app.WebContent == null && app.Pid != Environment.ProcessId &&
        app.Surface.Browser && WebHandlers.Current.Contains(app.Surface.App) &&
        Options.Tools.Contains(Tool.Integration) && Workspace.Allows(app, true, Tool.Input) &&
        Workspace.Allows(app, true) && Native.GetForegroundWindow() == app.Handle;

    async Task<Report> NewBrowserWindow(Job job, RegisteredApp app, AppWindow source, Permit pass)
    {
        var display = Screen;
        var prior = Workspace.WindowHandles();
        var focus = Fields.KeyFocus(source.Handle);
        if (focus == 0 || !NativeBrowser(source) || !app.Owns(source) ||
            Control.StartAttempt(pass, source.Surface, "new-window") is not { } attempt) return new(Changed);
        VoiceTrace.Dispatch(job);
        if (Input.Shortcut(pass, source.Handle, focus, new(0x4E, false, true, false)) != Dispatch.Submitted)
            return Report.Unknown;
        long deadline = Environment.TickCount64 + 6000;
        while (Control.Valid(pass) && Screen == display && Environment.TickCount64 < deadline)
        {
            await Task.Delay(80, job.Cancellation);
            bool Fresh(AppWindow w) => !prior.Contains(w.Handle) && w.Pid == source.Pid && app.Owns(w);
            PlaceNewWindow(pass, display, Workspace.WindowHandles().Except(prior), Fresh);
            if (ObservationWindow() is not { } current || !Fresh(current) || !NativeBrowser(current)) continue;
            job.Work.Settle(attempt, confirmed: true);
            return Report.Confirmed("Открыто новое окно.") with { Destination = current };
        }
        return Report.Unknown;
    }

    // No browser extension or global Enter tool. Only navigate through the
    // fresh, empty browser toolbar from this specific new-tab operation.
    async Task<Report> NavigateBrowser(Job job, AppWindow app, Uri? address)
    {
        var pass = await Control.WaitAsync(job, waiting: Waiting);
        var display = Screen;
        var rules = Protection.Revision;
        bool Live() => Screen == display && rules == Protection.Revision && Control.Valid(pass) &&
            Workspace.Identify(app.Handle) == app && NativeBrowser(app);
        if (!Live() || address != null && !Protection.Allows(app.Surface with { Site = address.IdnHost }))
            return new(Excluded);
        Task<Inspection> Inspect() => Read(job, () => Inspection.Read(app, display, job.Cancellation));
        var before = await Inspect();
        var tabs = before.Elements.Where(f => f.Kind == "TabItem").Select(f => f.Id).ToHashSet();
        var focus = Fields.KeyFocus(app.Handle);
        if (tabs.Count == 0 || !Live() || focus == 0)
            return Report.NotStarted("Не удалось определить панель вкладок активного окна.");
        if (Control.StartAttempt(pass, app.Surface, "new-tab") is not { } tabAttempt) return Report.Unknown;
        VoiceTrace.Dispatch(job);
        if (Input.Shortcut(pass, app.Handle, focus, new(0x54, false, true, false)) != Dispatch.Submitted)
            return Report.Unknown;
        long deadline = Environment.TickCount64 + 4500;
        string? selected = null;
        while (Live() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(70, job.Cancellation);
            var view = await Inspect();
            if (!Live()) break;
            var fresh = view.Elements.Where(f => f.Kind == "TabItem" && !tabs.Contains(f.Id)).ToArray();
            if (fresh is not [{ Selected: true } tab]) continue;
            if (selected == null)
            {
                selected = tab.Id;
                job.Work.Settle(tabAttempt, confirmed: true);
                Trace?.Invoke("new-tab");
                if (address == null)
                    return Report.Confirmed("Открыта новая вкладка.") with { Destination = app };
            }
            if (selected != tab.Id) break;
            if (view.Elements.Where(f => f.Kind == "Edit" && f.Focused && !f.Protected &&
                f.Enabled && f.Value.Length == 0).ToArray() is not [var field]) continue;
            var handle = Fields.KeyFocus(app.Handle);
            var entry = await Read(job, () => ToolbarEdit(field));
            if (entry == null || handle == 0 || !Live()) continue;
            bool Focused() => Live() && Fields.KeyFocus(app.Handle) == handle && field.Source.Current.HasKeyboardFocus;
            var url = address!.AbsoluteUri;
            if (Control.StartAttempt(pass, app.Surface, "navigation") is not { } attempt) return Report.Unknown;
            var sent = await Read(job, () => DirectControls.Submit(entry, "fill", url, () =>
                Focused() && entry.Current.Value.Length == 0));
            if (!sent || !Live()) return Report.Unknown;
            await Task.Delay(130, job.Cancellation);
            bool MatchesFilled(string currentValue) =>
                currentValue == url ||
                Unrestricted && string.Equals(Uri.UnescapeDataString(currentValue), Uri.UnescapeDataString(url), StringComparison.OrdinalIgnoreCase);
            if (!await Read(job, () => Focused() && MatchesFilled(entry.Current.Value)) || !Live() ||
                Input.Shortcut(pass, app.Handle, handle, new(0x0D, false, false, false)) != Dispatch.Submitted)
                return Report.Unknown;
            Trace?.Invoke("search");
            long end = Environment.TickCount64 + 10000;
            while (Live() && Environment.TickCount64 < end)
            {
                await Task.Delay(240, job.Cancellation);
                var result = await Inspect();
                if (!Live() || !result.Elements.Any(f => f.Id == selected && f.Selected == true)) break;
                var currentTab = result.Elements.First(f => f.Id == selected);
                if (result.DocumentVersion == view.DocumentVersion || currentTab.Label == tab.Label ||
                    !result.Elements.Any(f => f.Kind == "Edit" && f.Id == field.Id && !f.Focused)) continue;
                bool verified = await Read(job, () =>
                {
                    var displayed = entry.Current.Value;
                    var title = Native.Title(app.Handle);
                    if (WebSearch.Displayed(address, displayed, title)) return true;
                    if (!Unrestricted) return false;
                    return Uri.TryCreate(displayed.Contains("://") ? displayed : "https://" + displayed, UriKind.Absolute, out var actual) &&
                        (actual.IdnHost.Equals(address.IdnHost, StringComparison.OrdinalIgnoreCase) ||
                         address.IdnHost.Equals("www." + actual.IdnHost, StringComparison.OrdinalIgnoreCase));
                });
                if (verified && Live())
                {
                    job.Work.Settle(attempt, confirmed: true);
                    return Report.Confirmed("Открыта страница поиска.") with { Destination = app };
                }
            }
            return Report.Unknown;
        }
        return Report.Unknown;
    }

    internal static bool IsToolbarEdit(Fact field)
    {
        try
        {
            var el = field.Source;
            if (el.Current.IsPassword) return false;
            for (int i = 0; i < 10; i++)
            {
                el = TreeWalker.ControlViewWalker.GetParent(el);
                if (el == null || el.Current.ControlType == ControlType.Document) return false;
                if (el.Current.ControlType == ControlType.ToolBar) return true;
            }
        }
        catch { }
        return false;
    }

    static ValuePattern? ToolbarEdit(Fact field)
    {
        var el = field.Source;
        if (el.Current.IsPassword || !el.Current.HasKeyboardFocus ||
            !el.TryGetCurrentPattern(ValuePattern.Pattern, out var value)) return null;
        return IsToolbarEdit(field) ? (ValuePattern)value : null;
    }
}
