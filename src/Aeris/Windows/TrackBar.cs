using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

// Some native trackbars expose only a rounded percentage as ValuePattern.
// Use their logical scale for both reads and writes, never type that percentage.
internal static class TrackBar
{
    const int Position = 0x400, Minimum = 0x401, Maximum = 0x402, Increment = 0x418, SetAndNotify = 0x422;

    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")]
    static extern nint Style(nint handle, int index);

    [DllImport("user32", EntryPoint = "SendMessageTimeoutW")]
    static extern nint Message(nint handle, int message, nint wParam, nint value, uint flags, int timeout, out nint result);

    static bool Matches(AppWindow window, nint handle, Box area)
    {
        if (handle == 0 || Native.Pid(handle) != window.Pid || Native.GetAncestor(handle, 2) != window.Handle ||
            !Native.IsWindowVisible(handle) || !Native.GetWindowRect(handle, out var rect) || rect != area) return false;
        string type = Native.Class(handle).ToUpperInvariant();
        if (type != "MSCTLS_TRACKBAR32" && !type.StartsWith("WINDOWSFORMS10.MSCTLS_TRACKBAR32.")) return false;
        // Vertical or reversed tracks can use a different direction in the application.
        return (Style(handle, -16) & (0x2 | 0x80 | 0x200 | 0x400 | 0x08000000)) == 0;
    }

    internal static Slider? Read(AppWindow window, nint handle, Box area, Func<bool> allowed)
    {
        int? Get(int query) => allowed() && Matches(window, handle, area) &&
            Message(handle, query, 0, 0, 2, 200, out var value) != 0 ? unchecked((int)value) : null;

        if (Get(Minimum) is not { } min || Get(Maximum) is not { } max || min >= max ||
            Get(Position) is not { } position || position < min || position > max) return null;
        return new(min, max, position, Get(Increment));
    }

    internal static bool Set(AppWindow window, nint handle, Box area, double value, Func<bool> allowed)
    {
        if (value != Math.Truncate(value) || value is < int.MinValue or > int.MaxValue ||
            !Matches(window, handle, area) || !allowed()) return false;
        // A timeout does not prove that the window rejected the message.
        Message(handle, SetAndNotify, 0, (int)value, 2, 400, out _);
        return true;
    }
}
