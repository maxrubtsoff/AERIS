using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

// The planner never supplies a screen coordinate. The native child under the
// chosen point must remain the same even if its parent keeps the same title.
internal sealed record MouseSite(AppWindow Window, nint Child, Pixel Point)
{
    internal static MouseSite? Locate(AppWindow window, Fact fact)
    {
        var point = fact.Rect.Center;
        nint child = Native.WindowFromPoint(point);
        if (child == 0 || Native.Pid(child) != window.Pid || Native.TopAt(point) != window.Handle ||
            !Native.FreePointer(window.Handle)) return null;
        return new(window, child, point);
    }

    internal bool UnderPointer() => Native.GetCursorPos(out var cursor) && cursor.Near(Point, 2) &&
        Native.WindowFromPoint(Point) == Child && Native.Pid(Child) == Window.Pid &&
        Native.TopAt(Point) == Window.Handle && Native.FreePointer(Window.Handle);

    internal static bool SingleItem(Inspection live, Fact item, nint window) =>
        item.Kind is "ListItem" or "DataItem" or "TreeItem" &&
        item.Source.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection) &&
        Accessible.SingleChoice(Inspection.AsTarget(window, item), (SelectionItemPattern)selection, live, out _);

    delegate bool Callback(nint handle, nint data);
    [DllImport("user32")] static extern bool EnumThreadWindows(uint thread, Callback callback, nint data);

    internal HashSet<nint> Popups()
    {
        uint thread = Native.GetWindowThreadProcessId(Window.Handle, out _);
        var visible = new HashSet<nint>();
        if (thread != 0) EnumThreadWindows(thread, (h, _) =>
        {
            if (h != Window.Handle && Native.IsWindowVisible(h)) visible.Add(h);
            return true;
        }, 0);
        return visible;
    }

    // Some menus run in a Win32 menu loop, others are UI Automation menus.
    // Test only the role of a new popup in the owner's UI thread. Do not read
    // item labels, follow instructions inside it or choose a default item.
    internal bool OpenedMenu(HashSet<nint> before, Workspace workspace, Display display)
    {
        var info = new Native.GuiThreadInfo();
        if (!Native.GetGUIThreadInfo(0, ref info) || info.Active != Window.Handle) return false;
        int margin = (int)Math.Ceiling(24 * display.Scale);
        foreach (var handle in Popups().Except(before))
        {
            if (!workspace.Allows(Window) || Native.Pid(handle) != Window.Pid ||
                workspace.Identify(handle) is not { } popup || !workspace.Visible(popup) ||
                !Native.GetWindowRect(handle, out var rect) || !display.Bounds.Covers(rect) ||
                Point.X < rect.Left - margin || Point.X > rect.Right + margin ||
                Point.Y < rect.Top - margin || Point.Y > rect.Bottom + margin) continue;
            bool native = (info.Flags & 0x10) != 0 && info.Menu != 0 &&
                Native.GetAncestor(info.Menu, 2) == Window.Handle;
            if (native || MenuRole(handle))
                return workspace.Visible(popup) && Native.TopAt(rect.Center) == handle;
        }
        return false;
    }

    static bool MenuRole(nint popup)
    {
        try
        {
            var menu = AutomationElement.FromHandle(popup);
            if (menu == null) return false;
            if (menu.Current.ControlType == ControlType.Menu) return true;
            return menu.FindFirst(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)) != null;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return false;
        }
    }
}
