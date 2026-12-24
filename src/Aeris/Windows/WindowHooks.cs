using System.Runtime.InteropServices;
using System.Windows;
using Aeris.Core;

namespace Aeris.Windows;

internal static class WindowHooks
{
    internal delegate nint Hook(int code, nint w, nint data);
    [DllImport("user32")] internal static extern nint SetWindowsHookExW(int id, Hook fn, nint module, int threadId);
    [DllImport("user32")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32")] internal static extern nint CallNextHookEx(nint hook, int code, nint w, nint data);
    [DllImport("kernel32")] static extern int GetCurrentThreadId();

    const int WhCbt = 5, Activate = 5;
    [ThreadStatic] static nint moving;
    static readonly Hook keepFocus = (code, w, data) =>
        code == Activate && w == moving && w != 0 ? 1 : CallNextHookEx(0, code, w, data);

    internal static void PlaceOverlay(this Window overlay, Pixel point)
    {
        // WPF's nested SetWindowPos on WM_DPICHANGED drops SWP_NOACTIVATE.
        // Veto activation of this overlay only on our UI thread during that call.
        var window = overlay.Hwnd();
        var prior = moving;
        var guard = SetWindowsHookExW(WhCbt, keepFocus, 0, GetCurrentThreadId());
        moving = window;
        try { overlay.Place(point); }
        finally
        {
            moving = prior;
            if (guard != 0) UnhookWindowsHookEx(guard);
        }
    }
}
