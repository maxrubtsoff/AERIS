using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

internal static partial class Native
{
    [DllImport("user32", CharSet = CharSet.Unicode)]
    static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);

    // Packaged apps may be hosted inside a shared system frame. The root HWND
    // remains the routing/geometry boundary. Only its unique content PID owns the UI.
    internal static int AppPid(nint handle)
    {
        int owner = Pid(handle);
        if (owner <= 0 || Class(handle) != "ApplicationFrameWindow") return owner;
        var child = FindWindowExW(handle, 0, "Windows.UI.Core.CoreWindow", null);
        if (child == 0 || FindWindowExW(handle, child, "Windows.UI.Core.CoreWindow", null) != 0 ||
            !IsIconic(handle) && (DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) != 0 || cloaked != 0)) return 0;
        try
        {
            using var host = System.Diagnostics.Process.GetProcessById(owner);
            if (!string.Equals(host.MainModule?.FileName, Path.Combine(Environment.SystemDirectory,
                "ApplicationFrameHost.exe"), StringComparison.OrdinalIgnoreCase)) return 0;
            int content = Pid(child);
            return content != owner && Pid(handle) == owner && GetAncestor(child, 2) == handle ? content : 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
            System.ComponentModel.Win32Exception) { return 0; }
    }

    [DllImport("user32")] internal static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32")] internal static extern bool IsZoomed(nint window);
    [DllImport("user32")] internal static extern bool ShowWindowAsync(nint window, int command);
    [DllImport("user32")] static extern nint GetWindow(nint window, uint command);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint window, int key, out int flag, int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint window, int key, out Box value, int size);

    [DllImport("user32")] internal static extern bool IsWindowEnabled(nint window);
    internal static nint WindowOwner(nint window) => GetWindow(window, 4); // GW_OWNER

    internal static bool MainWindow(nint handle, out long style)
    {
        style = (long)GetStyle(handle, -16);
        const long caption = 0xc00000, tool = 0x80, noActivate = 0x08000000;
        const int cloaked = 14;
        return (style & caption) == caption && ((long)GetStyle(handle, -20) & (tool | noActivate)) == 0 &&
            WindowOwner(handle) == 0 && DwmGetWindowAttribute(handle, cloaked, out int flag, sizeof(int)) == 0 && flag == 0;
    }

    internal static bool ExtendedFrame(nint handle, out Box frame) =>
        DwmGetWindowAttribute(handle, 9, out frame, Marshal.SizeOf<Box>()) == 0 && frame.Area > 0;
}

internal enum FrameState { Normal, Minimized, Maximized }

// GetWindowRect includes transparent resize margins. Describe, compare and
// arrange visible frames. Convert back to the native rectangle at dispatch.
internal sealed record WindowFrame(Box Visible, Box Outer, FrameState State, long Style)
{
    internal static WindowFrame? Read(nint handle, Display screen)
    {
        if (!Native.MainWindow(handle, out var style) || Native.MonitorFromWindow(handle, 0) != screen.Handle) return null;
        if (Native.IsIconic(handle)) return new(default, default, FrameState.Minimized, style);
        if (!Native.GetWindowRect(handle, out var outer) || !Native.ExtendedFrame(handle, out var visible) ||
            !outer.Covers(visible) || !screen.Bounds.Covers(visible)) return null;
        return new(visible, outer, Native.IsZoomed(handle) ? FrameState.Maximized : FrameState.Normal, style);
    }

    internal bool Supports(WindowChange change) => change.Kind switch
    {
        Placement.Minimize => (Style & 0x20000) != 0,
        Placement.Maximize => (Style & 0x10000) != 0,
        Placement.Restore => true,
        _ when State != FrameState.Normal => false,
        _ => !change.Resize && !change.Tile || (Style & 0x40000) != 0
    };

    internal bool Satisfies(WindowChange change, Box? destination) => change.Kind switch
    {
        Placement.Minimize => State == FrameState.Minimized,
        Placement.Maximize => State == FrameState.Maximized,
        Placement.Restore => State == FrameState.Normal,
        _ => State == FrameState.Normal && Visible == destination
    };

    internal bool Apply(nint handle, WindowChange change, Box? destination)
    {
        if (change.Show)
        {
            int command = change.Kind switch
            {
                Placement.Minimize => Native.GetForegroundWindow() == handle ? 6 : 7,
                Placement.Maximize => 3,
                Placement.Restore => 9,
                _ => throw new InvalidOperationException()
            };
            return Native.ShowWindowAsync(handle, command);
        }
        if (destination is not { } box) return false;
        const uint noSize = 1, keepOrder = 4, noActivate = 16, keepOwnerOrder = 0x200, queue = 0x4000;
        uint flags = keepOrder | noActivate | keepOwnerOrder | queue;
        if (Visible.Width == box.Width && Visible.Height == box.Height) flags |= noSize;
        return Native.SetWindowPos(handle, 0,
            Outer.Left + box.Left - Visible.Left, Outer.Top + box.Top - Visible.Top,
            Outer.Width + box.Width - Visible.Width, Outer.Height + box.Height - Visible.Height, flags);
    }
}
