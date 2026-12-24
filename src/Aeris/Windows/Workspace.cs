using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record AppWindow(nint Handle, int Pid, Surface Surface, long Version = 0, nint? WebContent = null)
{
    // An embedded page has its own native host. A missing or hidden host has
    // no usable area. The surrounding tab buttons stay outside generic input.
    internal Box? PageBounds
    {
        get
        {
            if (WebContent is not { } child) return null;
            return child != 0 && Native.GetAncestor(child, 2) == Handle && Native.IsWindowVisible(child) &&
                Native.GetWindowRect(child, out var area) ? area : default(Box);
        }
    }
}

internal sealed class Workspace(Boundaries rules, Func<Options> options, Func<Display> display, Func<int, bool>? permitted = null)
{
    internal TabRegistry Tabs { get; } = new();
    internal ConcurrentDictionary<nint, AppWindow> Documents { get; } = new();
    internal AppWindow? Owned(nint handle)
    {
        if (Tabs.Get(handle) is { } tab) return tab;
        if (Documents.GetValueOrDefault(handle) is { } doc) return doc;
        var owner = Native.WindowOwner(handle);
        if (owner != 0 && Documents.GetValueOrDefault(owner) is { } parent)
            return new(handle, parent.Pid, parent.Surface with { Window = $"{parent.Pid}.{handle:x}" });
        return null;
    }

    delegate bool Callback(nint handle, nint data);
    [DllImport("user32")] static extern bool EnumWindows(Callback callback, nint data);
    internal static HashSet<nint> WindowHandles()
    {
        var handles = new HashSet<nint>();
        EnumWindows((handle, _) => { handles.Add(handle); return true; }, 0);
        return handles;
    }

    internal AppWindow[] Applications(bool includeMinimized = false)
    {
        var matches = new List<AppWindow>();
        EnumWindows((handle, _) =>
        {
            if (OnScreen(handle, includeMinimized) && Identify(handle) is { } window && Visible(window, includeMinimized) &&
                Native.Class(handle) is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "tooltips_class32"))
                matches.Add(window);
            return true;
        }, 0);
        return matches.ToArray();
    }

    // Read only routing metadata here. Names, UIA and image content are acquired after the exclusion check.
    internal AppWindow? Identify(nint handle)
    {
        if (handle == 0) return null;
        int pid = Native.AppPid(handle);
        if (pid == Environment.ProcessId) return Owned(handle);
        if (pid <= 0 || permitted?.Invoke(pid) == false) return null;
        try
        {
            using var process = Process.GetProcessById(pid);
            var app = process.ProcessName.ToLowerInvariant();
            if (app is "lockapp" or "credentialuibroker" or "logonui" or "consent" or "aeris") return null;
            return new(handle, pid, WebHandlers.Current.Describe(app, $"{pid}.{handle:x}"));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    bool OnScreen(nint handle, bool includeMinimized) => Accessible.OnDisplay(handle, display()) ||
        includeMinimized && Native.IsWindowVisible(handle) && Native.IsIconic(handle) &&
        Native.MonitorFromWindow(handle, 0) == display().Handle;

    internal bool Visible(AppWindow window) => Visible(window, false);

    internal bool Visible(AppWindow window, bool includeMinimized) => Native.AppPid(window.Handle) == window.Pid &&
        OnScreen(window.Handle, includeMinimized) && rules.Allows(window.Surface) &&
        (window.Pid != Environment.ProcessId || Tabs.Visible(window, rules) || Owned(window.Handle) != null);

    internal bool Allows(AppWindow window, bool write = false, Tool tool = Tool.Automation)
    {
        if (!Visible(window)) return false;
        var settings = options();
        return settings.Tools.Contains(tool) && Tools.Allows(settings.Mode(window.Surface.App),
            Native.GetForegroundWindow() == window.Handle, write, tool);
    }

    // A verified, explicitly selected destination is scoped to one task. Do
    // not widen access for screen recording, other windows or raw input.
    internal bool Directed(AppWindow window, nint anchor, bool write = false)
    {
        if (anchor == 0) return Allows(window, write);
        var settings = options();
        // The foreground may change between two unrelated apps. An automation
        // readback remains valid for the original HWND and process only.
        return window.Handle == anchor && (!write || Native.GetForegroundWindow() != anchor) &&
            settings.Tools.Contains(Tool.Automation) && Native.IsWindowEnabled(window.Handle) &&
            (!settings.Background.ContainsKey(window.Surface.App) ||
                Tools.Allows(settings.Mode(window.Surface.App), false, write, Tool.Automation)) &&
            Identify(window.Handle) == window && Visible(window);
    }

    internal bool At(AppWindow window, Box rect) => Visible(window) &&
        display().Bounds.Covers(rect) && window.PageBounds?.Covers(rect) != false && Native.TopAt(rect.Center) == window.Handle;

    // Per-process loopback cannot isolate tabs, or two windows of one process.
    internal bool IsolatedAudio(AppWindow window)
    {
        if (window.Surface.Browser || window.Pid == Environment.ProcessId || !Visible(window) ||
            Native.GetForegroundWindow() != window.Handle) return false;
        bool single = true;
        EnumWindows((handle, _) =>
        {
            if (handle != window.Handle && Native.IsWindowVisible(handle) && Native.AppPid(handle) == window.Pid)
                single = false;
            return single;
        }, 0);
        return single;
    }
}
