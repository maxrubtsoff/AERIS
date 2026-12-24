using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record Target(nint Window, string Key, string Name, Box Rect, bool? Checked, string Help, AutomationElement Element);

internal static class Accessible
{
    public static bool OnDisplay(nint window, Display screen) => window != 0 && Native.IsWindowVisible(window)
        && !Native.IsIconic(window) && Native.GetWindowRect(window, out var box) && screen.Bounds.Contains(box.Center);

    // Ask only the top-level window for focus. Never invoke a child control to activate a window.
    internal static bool RequestFocus(nint handle, Func<bool> allowed)
    {
        try
        {
            var root = AutomationElement.FromHandle(handle);
            if (allowed()) root.SetFocus();
            return Native.GetForegroundWindow() == handle;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return false;
        }
    }

    public static Target? Read(nint window, Display display, AutomationElement item)
    {
        try
        {
            if (item.Current.IsPassword || item.Current.IsOffscreen) return null;
            var r = item.Current.BoundingRectangle;
            if (r.IsEmpty) return null;
            var box = new Box((int)r.Left, (int)r.Top, (int)r.Right, (int)r.Bottom);
            if (!display.Bounds.Covers(box)) return null;
            var key = string.Join(".", item.GetRuntimeId());
            var state = item.TryGetCurrentPattern(TogglePattern.Pattern, out var pattern)
                ? ((TogglePattern)pattern).Current.ToggleState : ToggleState.Indeterminate;
            return new(window, key, Privacy.Clean(item.Current.Name), box, state == ToggleState.Indeterminate ? null : state == ToggleState.On,
                Privacy.Clean(item.Current.HelpText), item);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return null;
        }
    }

    // Select() replaces the selection. Never discard an existing set. For tabs,
    // require a consistent account of the current page before switching it.
    internal static bool SingleChoice(Target target, SelectionItemPattern selection, Inspection live,
        out string? selectionGroup)
    {
        selectionGroup = null;
        var item = target.Element;
        if (Privacy.Clean(item.Current.Name) != target.Name || !item.Current.IsEnabled || item.Current.IsOffscreen) return false;
        var type = item.Current.ControlType;
        if (type == ControlType.RadioButton) return true;
        if (selection.Current.SelectionContainer is not { } parent ||
            !parent.TryGetCurrentPattern(SelectionPattern.Pattern, out var group)) return false;
        var state = ((SelectionPattern)group).Current;
        if (state.CanSelectMultiple) return false;
        if (parent.GetRuntimeId() is { Length: > 0 } id) selectionGroup = string.Join(".", id);
        if (type != ControlType.TabItem) return true;
        if (state.GetSelection() is not [var current] || current.Current.IsOffscreen) return false;
        // The container can expose a selected page which is missing from the
        // visible tree and mislabel the next page. Check against the same
        // inspection that produced the user's target, not a second enumeration.
        string key = string.Join(".", current.GetRuntimeId());
        var active = live.Elements.SingleOrDefault(f => f.Kind == "TabItem" && f.Id == key);
        return active is { Selected: true, Protected: false } && active.Id != target.Key &&
            !string.IsNullOrWhiteSpace(active.Label) && active.Label == Privacy.Clean(current.Current.Name) &&
            Commands.Normalize(active.Label) != Commands.Normalize(target.Name);
    }

    public static bool Toggle(Target target, Control control, Permit permit)
    {
        if (!target.Element.TryGetCurrentPattern(TogglePattern.Pattern, out var obj)) return false;
        return target.Checked is bool state && DirectControls.Submit(obj, state ? "uncheck" : "check", "", () =>
            target.Element.Current.IsEnabled && Native.TopAt(target.Rect.Center) == target.Window &&
            Native.GetForegroundWindow() == target.Window && control.Valid(permit));
    }
}
