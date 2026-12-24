using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

// In a native checklist every row has its own HWND. Identifiers are useful for
// locating controls again. All properties, including state and help, are read anew.
internal sealed class CheckList
{
    readonly record struct Child(nint Handle, Box Bounds, string Class);
    delegate bool Callback(nint h, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint h, Callback callback, nint data);
    AppWindow? owner;
    Child[] children = [];
    AutomationElement[] items = [];

    static Child[]? Shape(AppWindow window, Display screen)
    {
        if (!Native.Class(window.Handle).StartsWith("WindowsForms10.Window.", StringComparison.Ordinal)) return null;
        var entries = new List<Child>();
        bool supported = true;
        EnumChildWindows(window.Handle, (h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            var type = Native.Class(h);
            if (Native.Pid(h) != window.Pid || !Native.GetWindowRect(h, out var box) || !screen.Bounds.Covers(box) ||
                !(type.StartsWith("WindowsForms10.Window.", StringComparison.Ordinal) ||
                  type.StartsWith("WindowsForms10.Button.", StringComparison.Ordinal)))
                return supported = false;
            entries.Add(new(h, box, type));
            return true;
        }, 0);
        return supported && entries.Count > 0 ? entries.ToArray() : null;
    }

    internal AutomationElement[]? Refresh(AppWindow window, Display screen, CacheRequest request, CancellationToken ct)
    {
        if (window != owner) return null;
        var shape = Shape(window, screen);
        if (shape == null || !children.SequenceEqual(shape)) return null;
        var fresh = new AutomationElement[items.Length];
        try
        {
            for (var i = 0; i < items.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var current = items[i].GetUpdatedCache(request);
                if (current.Cached.IsOffscreen || current.Cached.IsPassword || !current.Cached.IsControlElement ||
                    current.Cached.NativeWindowHandle != items[i].Cached.NativeWindowHandle ||
                    current.Cached.ControlType != items[i].Cached.ControlType) return null;
                fresh[i] = current;
            }
            return Shape(window, screen) is { } after && children.SequenceEqual(after) ? fresh : null;
        }
        catch (ElementNotAvailableException) { return null; }
    }

    internal void Remember(AppWindow window, Display screen, AutomationElement[] found)
    {
        owner = null;
        items = [];
        var shape = Shape(window, screen);
        if (shape == null) return;
        var handles = shape.Select(c => c.Handle).ToHashSet();
        foreach (var item in found)
        {
            var h = (nint)item.Cached.NativeWindowHandle;
            var type = item.Cached.ControlType;
            if (h == 0)
            {
                // Only system non-client controls may lack their own handle.
                if (type != ControlType.Button && type != ControlType.MenuBar && type != ControlType.MenuItem) return;
                if (item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty, true) is not int[] id ||
                    id.Length < 2 || id[0] is not (1 or 4) || id[1] != window.Handle) return;
            }
            else if (!handles.Remove(h) || type != ControlType.CheckBox && type != ControlType.Pane) return;
        }
        if (handles.Count != 0) return;
        owner = window;
        children = shape;
        items = found;
    }
}
