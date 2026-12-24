using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record FieldState(string Key, string Label, string Value, Box Bounds, Tool Tool, bool ReadOnly,
    nint NativeId, ValuePattern? ValuePattern)
{
    internal static string Lines(string input) => input.ReplaceLineEndings("\n");
    internal bool Same(FieldState other) => Key == other.Key && Label == other.Label && Value == other.Value &&
        Bounds == other.Bounds && Tool == other.Tool && ReadOnly == other.ReadOnly && NativeId == other.NativeId;
}

// Standard Edit controls expose a bounded Win32 interface. Replacing a selection
// preserves the editor's undo history without focusing it or using the clipboard.
internal static partial class Fields
{
    [DllImport("user32")] static extern bool ClientToScreen(nint window, ref Pixel point);
    const int Timeout = 450;
    const int MaxText = TextFragment.MaxDocument;
    delegate bool Child(nint window, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint h, Child callback, nint data);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern nint Style(nint h, int index);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW")] static extern nint ReadLength(nint h, int message, int w,
        nint l, uint flags, int timeout, out nint count);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint ReadText(nint h, int message, int w, StringBuilder l, uint flags, int timeout, out nint count);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint SetText(nint h, int message, int w, string text, uint flags, int timeout, out nint result);

    static bool TextControl(nint h)
    {
        string type = Native.Class(h).ToUpperInvariant();
        return type is "EDIT" or "RICHEDIT50W" or "RICHEDIT20W" or "RICHEDITD2DPT" ||
               type.StartsWith("WINDOWSFORMS10.EDIT.") || type.StartsWith("WINDOWSFORMS10.RICHEDIT");
    }

    static bool Standard(nint h, AppWindow window) =>
        h != 0 && Native.Pid(h) == window.Pid && Native.GetAncestor(h, 2) == window.Handle &&
        Native.IsWindowVisible(h) && Native.IsWindowEnabled(h) && (Style(h, -16) & 0x20) == 0 && TextControl(h);

    // Geometry only. An OCR engine can misread a sensitive word or return the
    // field before its label, so remove native input rectangles before recognition.
    internal static Box[] TextRegions(AppWindow window, Box area, bool passwordsOnly = false)
    {
        var boxes = new List<Box>();
        if (Native.AppPid(window.Handle) != window.Pid) return [area];
        EnumChildWindows(window.Handle, (h, _) =>
        {
            if (!Native.IsWindowVisible(h) || !TextControl(h)) return true;
            if (passwordsOnly && (Style(h, -16) & 0x20) == 0) return true;
            if (!Native.GetWindowRect(h, out var box))
            {
                boxes.Add(area);
                return false;
            }
            if (area.Overlaps(box)) boxes.Add(area.Clip(box));
            return true;
        }, 0);
        return boxes.ToArray();
    }

    internal static bool SameFocus(nint window, nint field)
    {
        var info = new Native.GuiThreadInfo();
        return Native.GetGUIThreadInfo(0, ref info) && info.Active == window && info.Focus == field && info.Caret == field;
    }

    internal static nint FocusedChild(nint window)
    {
        var focus = KeyFocus(window);
        return focus == window ? 0 : focus;
    }

    internal static nint KeyFocus(nint window)
    {
        var info = new Native.GuiThreadInfo();
        if (!Native.GetGUIThreadInfo(0, ref info) || info.Active != window || info.Focus == 0 ||
            info.Menu != 0 || info.Move != 0 || info.Capture != 0 || Native.GetAncestor(info.Focus, 2) != window)
            return 0;
        return info.Focus;
    }

    internal static int? CaretX(nint field)
    {
        var info = new Native.GuiThreadInfo();
        if (!Native.GetGUIThreadInfo(0, ref info) || info.Focus != field || info.Caret != field) return null;
        var point = new Pixel(info.Cursor.Left, info.Cursor.Top);
        return ClientToScreen(field, ref point) ? point.X : null;
    }

    // Routing metadata only. In keyboard-only mode we never query the application's text.
    internal static (nint Handle, Box Box)? FocusedEdit(AppWindow window, Display display, bool atStart)
    {
        var info = new Native.GuiThreadInfo();
        if (!Native.GetGUIThreadInfo(0, ref info) || info.Active != window.Handle ||
            info.Menu != 0 || info.Move != 0 || info.Capture != 0 || !Standard(info.Focus, window) ||
            (Style(info.Focus, -16) & 0x807) != 0 || info.Caret != info.Focus ||
            !Native.GetWindowRect(info.Focus, out var box) || !display.Bounds.Covers(box) ||
            Native.WindowFromPoint(box.Center) != info.Focus) return null;
        // A left aligned, single line field with the caret at the left before typing.
        if (atStart && (info.Cursor.Left < 0 || info.Cursor.Left > 16 * display.Scale)) return null;
        return (info.Focus, box);
    }

    static string? ReadNative(nint h)
    {
        if (ReadLength(h, 0x000E, 0, 0, 2, Timeout, out var length) == 0 || length < 0 || length > MaxText) return null;
        var text = new StringBuilder((int)length + 2);
        if (ReadText(h, 0x000D, text.Capacity, text, 2, Timeout, out var read) == 0 || read != length) return null;
        return text.ToString();
    }

    static FieldState? State(string id, string name, string? text, Box rect, Tool via, bool readOnly, nint h, ValuePattern? pattern)
    {
        if (text == null || text.Length > MaxText || Privacy.SensitiveField(name) || Privacy.Clean(text) != text ||
            Privacy.Clean(name) != name || name.Contains(Privacy.Hidden) || text.Contains(Privacy.Hidden)) return null;
        return new(id, name, FieldState.Lines(text), rect, via, readOnly, h, pattern);
    }

    internal static FieldState[] Read(AppWindow window, Workspace space, Display display, string label, CancellationToken token,
        Inspection? inspected = null, string? identity = null)
    {
        var list = new List<FieldState>();
        bool integration = space.Allows(window, false, Tool.Integration);
        if (space.Allows(window, false, Tool.Automation))
        {
            var state = inspected ?? Inspection.Read(window, display, token);
            bool byReference = Inspection.IsReference(label);
            var selected = byReference ? state.Choice(label) : null;
            if (byReference && selected == null) return [];
            foreach (var fact in state.Elements)
            {
                token.ThrowIfCancellationRequested();
                if (byReference && fact != selected || identity != null && fact.Id != identity) continue;
                if (fact.Kind is not ("Edit" or "Document") || fact.Label.Contains(Privacy.Hidden) ||
                    fact.Value.Contains(Privacy.Hidden) || fact.Help.Contains(Privacy.Hidden)) continue;
                if (!space.Allows(window)) return [];
                try
                {
                    var item = fact.Source;
                    var b = item.Current.BoundingRectangle;
                    var box = new Box((int)b.Left, (int)b.Top, (int)b.Right, (int)b.Bottom);
                    if (b.IsEmpty || box != fact.Rect || !display.Bounds.Covers(box) || !item.Current.IsEnabled) continue;
                    string name = item.Current.Name.Trim();
                    if (name != fact.Label.Trim() || Privacy.SensitiveField(name) || item.Current.IsPassword ||
                        !byReference && label.Length > 0 && Commands.Normalize(name) != Commands.Normalize(label)) continue;
                    string key = string.Join(".", item.GetRuntimeId());
                    var h = (nint)item.Current.NativeWindowHandle;
                    if (h == 0 && integration && fact.Kind == "Document")
                    {
                        var matches = new List<nint>();
                        EnumChildWindows(window.Handle, (c, _) =>
                        {
                            if (Standard(c, window) && Native.GetWindowRect(c, out var cr) && cr.Overlaps(box))
                                matches.Add(c);
                            return true;
                        }, 0);
                        if (matches is [var onlyChild]) h = onlyChild;
                    }
                    FieldState? field = null;
                    if (integration && Standard(h, window))
                        field = State(key, name, ReadNative(h), box, Tool.Integration, (Style(h, -16) & 0x800) != 0, h, null);
                    if (field == null && item.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern))
                    {
                        var value = (ValuePattern)pattern;
                        field = State(key, name, value.Current.Value, box, Tool.Automation, value.Current.IsReadOnly, h, value);
                    }
                    if (field != null) list.Add(field);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException)
                {
                    continue;
                }
            }
        }
        else if (integration && label.Length == 0)
        {
            if (Privacy.SensitiveField(Native.Title(window.Handle))) return [];
            var children = new List<nint>();
            var captions = new List<nint>();
            // Without accessible labels only an unambiguous multiline editor is supported.
            // A plain single-line Edit can hold a token without the ES_PASSWORD style.
            EnumChildWindows(window.Handle, (h, _) =>
            {
                if (Standard(h, window) && (Style(h, -16) & 4) != 0) children.Add(h);
                else if (Native.IsWindowVisible(h) && Native.Pid(h) == window.Pid)
                {
                    var type = Native.Class(h).ToUpperInvariant();
                    if (type == "STATIC" || type.StartsWith("WINDOWSFORMS10.STATIC.")) captions.Add(h);
                }
                return true;
            }, 0);
            if (children.Count != 1) return [];
            foreach (var caption in captions)
            {
                token.ThrowIfCancellationRequested();
                if (!space.Allows(window, false, Tool.Integration) || !Native.GetWindowRect(caption, out var area) ||
                    !display.Bounds.Covers(area) || ReadNative(caption) is not { } name || Privacy.SensitiveField(name)) return [];
            }
            foreach (var h in children)
            {
                token.ThrowIfCancellationRequested();
                if (!space.Allows(window, false, Tool.Integration)) return [];
                if (!Native.GetWindowRect(h, out var box) || !display.Bounds.Covers(box) || !Standard(h, window)) continue;
                var field = State($"edit-{h}", "Текст", ReadNative(h), box, Tool.Integration, (Style(h, -16) & 0x800) != 0, h, null);
                if (field != null) list.Add(field);
            }
        }
        return list.ToArray();
    }

    internal static bool Write(AppWindow window, Workspace space, FieldState field, string text, Func<bool> valid)
    {
        if (field.ReadOnly || text.Length > MaxText || text.Contains('\0') || field.Value == text ||
            !space.Allows(window, true, field.Tool)) return false;
        string value = text.ReplaceLineEndings("\r\n");
        if (field.Tool == Tool.Integration)
        {
            var h = field.NativeId;
            if (!Standard(h, window) || (Style(h, -16) & 0x800) != 0 ||
                !Native.GetWindowRect(h, out var rect) || rect != field.Bounds || ReadNative(h) is not { } latest ||
                FieldState.Lines(latest) != field.Value || !space.Allows(window, true, Tool.Integration) || !valid()) return false;
            // EM_SETSEL and EM_REPLACESEL. WM_SETTEXT can omit EN_CHANGE for
            // multiline controls, leaving the owning application unaware of edits.
            // RichEdit controls store '\r' internally, so EM_GETSEL end can match
            // either the CRLF length or the LF/CR single-char newline length.
            int crlfLen = latest.Length;
            int singleLen = latest.Replace("\r\n", "\r").Length;
            if (ReadLength(h, 0x00B1, 0, -1, 2, Timeout, out _) == 0 || !Standard(h, window) ||
                ReadNative(h) != latest || ReadLength(h, 0x00B0, 0, 0, 2, Timeout, out var selection) == 0 ||
                ((long)selection & 0xFFFF) != 0 ||
                (((long)selection >> 16) != crlfLen && ((long)selection >> 16) != singleLen) ||
                !space.Allows(window, true, Tool.Integration) || !valid()) return false;
            return SetText(h, 0x00C2, 1, value, 2, Timeout, out _) != 0;
        }
        return field.ValuePattern is { } pattern && DirectControls.Submit(pattern, "fill", value, () =>
            FieldState.Lines(pattern.Current.Value) == field.Value && space.Allows(window, true) && valid());
    }
}
