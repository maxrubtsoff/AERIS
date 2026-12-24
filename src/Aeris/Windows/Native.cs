using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record Display(nint Handle, Box Bounds, Box Work, bool Primary, double Scale)
{
    public static Display[] All()
    {
        var list = new List<Display>();
        Native.EnumDisplayMonitors(0, 0, (h, _, _, _) =>
        {
            var info = new Native.MonitorInfo { Size = Marshal.SizeOf<Native.MonitorInfo>() };
            if (Native.GetMonitorInfo(h, ref info))
            {
                Native.GetDpiForMonitor(h, 0, out uint dpi, out _);
                list.Add(new(h, info.Bounds, info.Work, info.Flags == 1, dpi > 0 ? dpi / 96d : 1));
            }
            return true;
        }, 0);
        return list.OrderByDescending(x => x.Primary).ThenBy(x => x.Bounds.Left).ThenBy(x => x.Bounds.Top).ToArray();
    }
    public static Display At(Pixel point)
    {
        var all = All();
        return all.FirstOrDefault(x => x.Bounds.Contains(point)) ?? all.First();
    }
}

internal static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct GuiThreadInfo
    {
        public GuiThreadInfo() => Size = Marshal.SizeOf<GuiThreadInfo>();
        internal int Size, Flags;
        internal nint Active, Focus, Capture, Menu, Move, Caret;
        internal Box Cursor;
    }
    [DllImport("user32")] internal static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32")] static extern bool GetClientRect(nint h, out Box rect);
    [DllImport("user32")] static extern bool ClientToScreen(nint h, ref Pixel origin);

    // Both UI Automation and capture use the application's content rectangle.
    // Children of the system title bar also appear as ordinary buttons in UIA.
    internal static Box? ClientArea(nint window)
    {
        var origin = new Pixel(0, 0);
        if (!GetClientRect(window, out var rect) || !ClientToScreen(window, ref origin)) return null;
        return new(origin.X, origin.Y, origin.X + rect.Width, origin.Y + rect.Height);
    }

    [DllImport("user32")] internal static extern uint GetDoubleClickTime();
    [DllImport("user32", EntryPoint = "SystemParametersInfoW")]
    static extern bool GetParameter(uint action, uint param, out uint value, uint update);
    internal static uint HoverTime() => GetParameter(0x66, 0, out uint value, 0) ? value : 400;
    internal static bool ButtonsSwapped => GetSystemMetrics(23) != 0;

    // Reject modal menus, capture and move/resize loops on the active thread.
    internal static bool FreePointer(nint window)
    {
        var info = new GuiThreadInfo();
        return GetGUIThreadInfo(0, ref info) && info.Active == window && info.Capture == 0 &&
            info.Menu == 0 && info.Move == 0 && (info.Flags & 0x1e) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct MonitorInfo
    {
        internal int Size;
        internal Box Bounds, Work;
        internal uint Flags;
    }
    internal delegate bool MonitorCallback(nint handle, nint dc, nint rect, nint data);
    [DllImport("user32")] internal static extern bool EnumDisplayMonitors(nint hdc, nint clip, MonitorCallback cb, nint data);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] internal static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore")] internal static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint window, out Box rect);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32")] internal static extern bool IsIconic(nint window);
    [DllImport("user32", EntryPoint = "GetForegroundWindow")] static extern nint ForegroundHandle();

    internal static nint GetForegroundWindow()
    {
        // Windows sometimes reports the hosted CoreWindow rather than its
        // frame as active. Never collapse an owned dialog into its owner.
        var active = ForegroundHandle();
        if (active == 0) return 0;
        var root = GetAncestor(active, 2);
        return root != 0 && root != active && Class(root) == "ApplicationFrameWindow" &&
            Class(active) == "Windows.UI.Core.CoreWindow" && AppPid(root) == Pid(active) ? root : active;
    }
    [DllImport("user32")] internal static extern nint WindowFromPoint(Pixel point);
    [DllImport("user32")] internal static extern nint GetAncestor(nint window, int flags);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32")] internal static extern bool SetForegroundWindow(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int GetWindowTextW(nint window, StringBuilder text, int length);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int GetClassNameW(nint window, StringBuilder text, int length);
    [DllImport("user32")] internal static extern int GetSystemMetrics(int index);
    [DllImport("user32")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] internal static extern bool GetCursorPos(out Pixel point);
    [DllImport("user32")] internal static extern bool SetWindowPos(nint w, nint ordering, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] internal static extern bool PostMessageW(nint w, uint message, nuint wParam, nint lParam);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern nint GetStyle(nint w, int index);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] static extern nint SetStyle(nint w, int index, nint style);
    [DllImport("user32")] internal static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    internal static int Pid(nint h) { GetWindowThreadProcessId(h, out int pid); return pid; }
    internal static string Title(nint h)
    {
        var buffer = new StringBuilder(1024);
        GetWindowTextW(h, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static string Class(nint h)
    {
        var buffer = new StringBuilder(128);
        GetClassNameW(h, buffer, buffer.Capacity);
        return buffer.ToString();
    }
    internal static nint Hwnd(this Window w) => new WindowInteropHelper(w).Handle;
    internal static Box Bounds(this Window w) { GetWindowRect(w.Hwnd(), out var box); return box; }
    internal static Pixel Cursor() { GetCursorPos(out var pixel); return pixel; }
    internal static nint TopAt(Pixel p) => GetAncestor(WindowFromPoint(p), 2);
    internal static void Place(this Window w, Pixel p) => SetWindowPos(w.Hwnd(), -1, p.X, p.Y, 0, 0, 0x11);
    internal static void RaiseTopmost(this Window w)
    {
        var h = w.Hwnd();
        if (h != 0) SetWindowPos(h, -1, 0, 0, 0, 0, 0x13);
    }
    internal static void PassClicks(this Window w, bool pass)
    {
        var handle = w.Hwnd();
        var style = GetStyle(handle, -20);
        SetStyle(handle, -20, pass ? style | 0x20 : style & ~0x20);
    }

    internal static void Overlay(this Window w, bool clickThrough = false, bool activate = false)
    {
        var h = w.Hwnd();
        SetStyle(h, -20, GetStyle(h, -20) | 0x80 | (activate ? 0 : 0x08000000) | (clickThrough ? 0x20 : 0));
        SetWindowDisplayAffinity(h, 0x11);
    }
}
