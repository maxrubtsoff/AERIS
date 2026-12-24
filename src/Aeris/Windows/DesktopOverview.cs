using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aeris.Core;
using Aeris.Vision;

namespace Aeris.Windows;

internal static class DesktopOverview
{
    delegate bool EnumProc(nint hwnd, nint lParam);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc cb, nint lParam);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);

    internal sealed record WindowInfo(nint Handle, int Pid, string Process, string Title, int MonitorIndex, bool Active, bool Minimized);

    internal static (Display[] Displays, WindowInfo[] Windows) Snapshot(Boundaries protection)
    {
        var displays = Display.All();
        var fg = Native.GetForegroundWindow();
        var result = new List<WindowInfo>();
        EnumWindows((hwnd, _) =>
        {
            if (!Native.IsWindowVisible(hwnd)) return true;
            var cls = Native.Class(hwnd);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "tooltips_class32" or "Windows.UI.Core.CoreWindow")
                return true;
            if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            var title = Native.Title(hwnd).Trim();
            if (title.Length == 0) return true;
            int pid = Native.AppPid(hwnd);
            if (pid <= 0 || pid == Environment.ProcessId) return true;
            string proc;
            try
            {
                using var p = Process.GetProcessById(pid);
                proc = p.ProcessName;
            }
            catch { return true; }
            var low = proc.ToLowerInvariant();
            if (low is "lockapp" or "credentialuibroker" or "logonui" or "consent" or "aeris" or "textinputhost" or "applicationframehost" && title == "Параметры" == false)
            {
                if (low is "lockapp" or "credentialuibroker" or "logonui" or "consent" or "aeris" or "textinputhost") return true;
            }
            var surface = WebHandlers.Current.Describe(low, $"{pid}.{hwnd:x}");
            if (!protection.Allows(surface)) return true;
            bool minimized = Native.IsIconic(hwnd);
            if (!minimized && (!Native.GetWindowRect(hwnd, out var rect) || rect.Width < 40 || rect.Height < 40))
                return true;
            var mon = Native.MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
            int monIdx = 1;
            for (int i = 0; i < displays.Length; i++)
                if (displays[i].Handle == mon) { monIdx = i + 1; break; }
            var cleanTitle = ProtectedScreen.Clean(title);
            if (cleanTitle.Length > 100) cleanTitle = cleanTitle[..100] + "…";
            result.Add(new(hwnd, pid, proc, cleanTitle, monIdx, hwnd == fg, minimized));
            return true;
        }, 0);
        return (displays, [.. result]);
    }

    internal static string Describe(Boundaries protection, Display currentScreen)
    {
        var (displays, windows) = Snapshot(protection);
        var sb = new StringBuilder();
        sb.Append("Мониторы: ");
        for (int i = 0; i < displays.Length; i++)
        {
            if (i > 0) sb.Append(", ");
            var d = displays[i];
            sb.Append($"[{i + 1}] {d.Bounds.Width}x{d.Bounds.Height}");
            if (d.Handle == currentScreen.Handle) sb.Append(" (текущий)");
        }
        sb.AppendLine();
        sb.AppendLine("Открытые окна (все мониторы):");
        foreach (var w in windows.Take(25))
        {
            sb.Append("- ");
            if (w.Active) sb.Append("[АКТИВНОЕ] ");
            if (w.Minimized) sb.Append("[свёрнуто] ");
            sb.AppendLine($"[мон.{w.MonitorIndex}] {w.Process} (pid={w.Pid}, hwnd=0x{w.Handle:X}) — {w.Title}");
        }
        return sb.ToString().TrimEnd();
    }
}
