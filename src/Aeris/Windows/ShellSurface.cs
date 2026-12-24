using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

// Reads the visible Windows Taskbar and Desktop icon surfaces on the active monitor
// via documented UI Automation and MSAA (oleacc.dll) interfaces.
// Every label passes through Privacy.Clean / Privacy.SensitiveField before leaving this boundary.
internal static class ShellSurface
{
    static readonly Lock cacheLock = new();
    static (nint Display, long At, Fact[] Items)? cached;

    internal static Fact[] ReadCached(Display display, CancellationToken ct)
    {
        var now = Environment.TickCount64;
        lock (cacheLock)
        {
            if (cached is { } c && c.Display == display.Handle && now - c.At <= 2500)
                return c.Items;
        }
        var items = ReadTaskbar(display, ct).Concat(ReadDesktop(display, ct)).ToArray();
        lock (cacheLock) cached = (display.Handle, Environment.TickCount64, items);
        return items;
    }

    internal static bool IsShellWindow(nint handle) =>
        Native.Class(handle) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    internal static bool IsDesktopHandle(nint handle) =>
        handle != 0 && (Native.Class(handle) is "Progman" or "WorkerW" or "SHELLDLL_DefView" or "SysListView32"
            || Native.Class(Native.GetAncestor(handle, 2)) is "Progman" or "WorkerW");

    internal static bool IsTaskbarHandle(nint handle) =>
        handle != 0 && (Native.Class(handle) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            || Native.Class(Native.GetAncestor(handle, 2)) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");

    internal static Fact[] ReadTaskbar(Display display, CancellationToken ct)
    {
        var trays = new List<nint>();
        EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            var cls = Native.Class(h);
            if (cls is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")) return true;
            if (Native.GetWindowRect(h, out var r) && r.Overlaps(display.Bounds)) trays.Add(h);
            return true;
        }, 0);
        if (trays.Count == 0) return [];

        var request = new CacheRequest();
        foreach (var prop in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty,
            AutomationElement.IsEnabledProperty, AutomationElement.BoundingRectangleProperty,
            AutomationElement.RuntimeIdProperty, AutomationElement.HelpTextProperty })
            request.Add(prop);
        var filter = new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsControlElementProperty, true));

        var facts = new List<Fact>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tray in trays)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var root = AutomationElement.FromHandle(tray);
                if (root == null) continue;
                AutomationElementCollection? found;
                using (request.Activate()) found = root.FindAll(TreeScope.Descendants, filter);
                if (found == null) continue;
                foreach (AutomationElement item in found)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var prog = item.Cached.ControlType?.ProgrammaticName;
                        if (string.IsNullOrEmpty(prog)) continue;
                        var kind = prog.Split('.')[^1];
                        if (kind is not ("Button" or "MenuItem" or "CheckBox")) continue;
                        var rect = item.Cached.BoundingRectangle;
                        if (rect.IsEmpty) continue;
                        var box = new Box((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
                        if (box.Area == 0 || !display.Bounds.Covers(box)) continue;
                        var rawName = (item.Cached.Name ?? "").ReplaceLineEndings(" ").Trim();
                        if (rawName.Length == 0 || Privacy.SensitiveField(rawName)) continue;
                        var label = Privacy.Clean(rawName);
                        if (label.Length == 0 || label.Contains(Privacy.Hidden)) continue;
                        var runtime = item.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty, true) as int[] ?? [];
                        var id = "taskbar." + (runtime.Length > 0 ? string.Join(".", runtime) : $"{box.Left}.{box.Top}.{box.Width}");
                        if (!seen.Add(id)) continue;
                        facts.Add(new(id, kind, label.Length > 140 ? label[..140] + "…" : label, "", box,
                            item.Cached.IsEnabled, "", item) { Overlay = "taskbar" });
                    }
                    catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { }
                }
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException) { }
        }
        return [.. facts];
    }

    internal static Fact[] ReadDesktop(Display display, CancellationToken ct)
    {
        nint lv = FindDesktopList();
        if (lv == 0 || !Native.IsWindowVisible(lv)) return [];
        try
        {
            var iid = typeof(IAccessible).GUID;
            if (AccessibleObjectFromWindow(lv, 0xFFFFFFFC, ref iid, out var obj) != 0 || obj is not IAccessible acc)
                return [];
            int count = Math.Min(acc.accChildCount, 300);
            var listEl = AutomationElement.FromHandle(lv);
            if (listEl == null) return [];
            var facts = new List<Fact>();
            for (int i = 1; i <= count; i++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var rawName = (acc.get_accName(i) ?? "").Trim();
                    if (rawName.Length == 0 || Privacy.SensitiveField(rawName)) continue;
                    var label = Privacy.Clean(rawName);
                    if (label.Length == 0 || label.Contains(Privacy.Hidden)) continue;
                    acc.accLocation(out int x, out int y, out int w, out int h, i);
                    if (w <= 0 || h <= 0) continue;
                    var box = new Box(x, y, x + w, y + h);
                    if (!display.Bounds.Covers(box)) continue;
                    bool visible = IsDesktopHandle(Native.TopAt(box.Center));
                    string id = $"desktop.{i}.{x}.{y}";
                    facts.Add(new(id, "ListItem", label.Length > 140 ? label[..140] + "…" : label, "", box,
                        true, "", listEl) { Overlay = visible ? "desktop" : "desktop-covered" });
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
            }
            return [.. facts];
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ElementNotAvailableException)
        {
            return [];
        }
    }

    static nint FindDesktopList()
    {
        nint def = FindWindowExW(FindWindowW("Progman", null), 0, "SHELLDLL_DefView", null);
        if (def == 0)
        {
            EnumWindows((h, _) =>
            {
                nint d = FindWindowExW(h, 0, "SHELLDLL_DefView", null);
                if (d != 0) { def = d; return false; }
                return true;
            }, 0);
        }
        return def == 0 ? 0 : FindWindowExW(def, 0, "SysListView32", null);
    }

    [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface IAccessible
    {
        object accParent { get; }
        int accChildCount { get; }
        object get_accChild(object varChild);
        string? get_accName(object varChild);
        string? get_accValue(object varChild);
        string? get_accDescription(object varChild);
        object get_accRole(object varChild);
        object get_accState(object varChild);
        string? get_accHelp(object varChild);
        int get_accHelpTopic(out string pszHelpFile, object varChild);
        string? get_accKeyboardShortcut(object varChild);
        object accFocus { get; }
        object accSelection { get; }
        string? get_accDefaultAction(object varChild);
        void accSelect(int flagsSelect, object varChild);
        void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);
    }

    delegate bool EnumProc(nint handle, nint data);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc cb, nint arg);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowW(string? cls, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern nint FindWindowExW(nint parent, nint after, string? cls, string? title);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(nint hwnd, uint dwId, ref Guid riid,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppvObject);
}
