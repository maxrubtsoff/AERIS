using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Core;
using Aeris.Vision;

namespace Aeris.Windows;

internal enum SearchHint { Above, Below, Missing, Ambiguous }

// A page belongs to a single scrollable control. A reader never scrolls while looking for it.
internal sealed record ListPage(string Id, Box Bounds, WordLine[] Rows, double? Position, bool AtStart, bool AtEnd,
    Func<bool, Func<bool>, bool>? Scroll = null, nint WheelTarget = 0, SearchHint? Hint = null)
{
    internal string Fingerprint => Position?.ToString("R") ?? string.Join("\n", Rows.Select(x => x.Text));
    internal bool SameRegion(ListPage other) => Id == other.Id && Bounds == other.Bounds;
    internal bool Moved(ListPage next, bool down)
    {
        if (!SameRegion(next)) return false;
        if (Position is { } a && next.Position is { } b) return down ? b > a : b < a;
        // A blinking caret, a selection or an unrelated banner is not evidence of scrolling.
        if (Fingerprint == next.Fingerprint) return false;
        var shared = from old in Rows
                     join fresh in next.Rows on old.Text equals fresh.Text
                     where old.Text.Length > 0 && !old.Text.Contains(Privacy.Hidden) &&
                           Rows.Count(l => l.Text == old.Text) == 1 && next.Rows.Count(l => l.Text == old.Text) == 1
                     select old.Bounds.Center.Y - fresh.Bounds.Center.Y;
        return shared.Count(d => down ? d > 4 : d < -4) >= 2;
    }
}

internal sealed record PageScope(AppWindow Window, Display Screen, Navigation Query, Box? Anchor,
    Func<bool> Allowed, CancellationToken Cancellation)
{
    internal bool Covers(Box area) => area.Area > 0 && Screen.Bounds.Covers(area) &&
        Window.PageBounds?.Covers(area) != false && (Anchor == null || area.Covers(Anchor.Value));
}

internal readonly record struct PageMatch(ListPage? Page, bool Ambiguous = false);

internal interface IPageReader
{
    Tool Method { get; }
    PageMatch Read(PageScope scope);
}

internal sealed class AutomationPages : IPageReader
{
    public Tool Method => Tool.Automation;

    static readonly Condition Visible = new AndCondition(new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
        new PropertyCondition(AutomationElement.IsEnabledProperty, true),
        new PropertyCondition(AutomationElement.IsPasswordProperty, false));
    static readonly Condition Scrollable = new AndCondition(Visible,
        new PropertyCondition(AutomationElement.IsScrollPatternAvailableProperty, true));

    public PageMatch Read(PageScope scope)
    {
        if (!scope.Allowed()) return default;
        var window = scope.Window;
        try
        {
            var root = AutomationElement.FromHandle(window.WebContent ?? window.Handle);
            if (root == null) return default;
            ListPage? page = null;
            bool horizontal = scope.Query.Horizontal;
            foreach (AutomationElement item in root.FindAll(TreeScope.Subtree, Scrollable))
            {
                if (!scope.Allowed()) return default;
                System.Windows.Rect rect;
                ScrollPattern pattern;
                double position;
                int[] runtimeId;
                try
                {
                    rect = item.Current.BoundingRectangle;
                    if (rect.IsEmpty) continue;
                    var area = new Box((int)rect.Left, (int)rect.Top, (int)rect.Right, (int)rect.Bottom);
                    if (!scope.Covers(area) || !item.TryGetCurrentPattern(ScrollPattern.Pattern, out var value)) continue;
                    pattern = (ScrollPattern)value;
                    var state = pattern.Current;
                    if (!(horizontal ? state.HorizontallyScrollable : state.VerticallyScrollable)) continue;
                    position = horizontal ? state.HorizontalScrollPercent : state.VerticalScrollPercent;
                    if (!(position is >= 0 and <= 100)) continue;
                    if (page != null) return new(null, Ambiguous: true);
                    runtimeId = item.GetRuntimeId();
                    var id = string.Join(".", runtimeId);
                    if (id.Length == 0) return default;
                    bool Scroll(bool forward, Func<bool> valid)
                    {
                        if (!valid()) return false;
                        var live = pattern.Current;
                        var at = horizontal ? live.HorizontalScrollPercent : live.VerticalScrollPercent;
                        if (at != position || item.Current.BoundingRectangle != rect || !valid()) return false;
                        if (scope.Query.Edge)
                        {
                            double end = forward ? 100 : 0;
                            pattern.SetScrollPercent(horizontal ? end : ScrollPattern.NoScroll, horizontal ? ScrollPattern.NoScroll : end);
                        }
                        else
                        {
                            var amount = forward ? ScrollAmount.LargeIncrement : ScrollAmount.LargeDecrement;
                            pattern.Scroll(horizontal ? amount : ScrollAmount.NoAmount, horizontal ? ScrollAmount.NoAmount : amount);
                        }
                        return true;
                    }
                    page = new(id, area, [], position, position == 0, position == 100, Scroll);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
                {
                    continue;
                }
            }
            if (page == null || !scope.Allowed()) return default;
            if (scope.Query.Prefix != null)
            {
                // Search the same protected, visible labels as the planner. A raw
                // UIA Name could disclose the value of an adjacent sensitive field.
                var snapshot = Inspection.Read(window, scope.Screen, scope.Cancellation);
                if (!scope.Allowed()) return default;
                var rows = snapshot.Elements.Where(f => !f.Protected && f.Enabled && page.Bounds.Covers(f.Rect) &&
                    f.Kind is "ListItem" or "DataItem" or "Text" && scope.Query.Matches(f.Label));
                page = page with { Rows = [.. rows.Select(f => new WordLine(f.Label, f.Rect)).Distinct()] };
            }
            return new(page);
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException)
        {
            return default;
        }
    }
}

// ListBox's built-in prefix search needs neither a global hook nor direct access to other process memory.
// Never ask the control to copy arbitrary-length strings into a caller-provided buffer.
internal sealed class NativePages : IPageReader
{
    public Tool Method => Tool.Integration;
    delegate bool Child(nint handle, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint h, Child callback, nint data);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern nint Style(nint h, int index);
    [DllImport("user32", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern nint Message(nint h, int message, nint index, string? text, uint flags, int timeout, out nint result);

    static bool IsList(nint h)
    {
        var name = Native.Class(h).ToUpperInvariant();
        return (name == "LISTBOX" || name.StartsWith("WINDOWSFORMS10.LISTBOX.")) &&
            (Style(h, -16) & (0x10 | 0x20 | 0x200 | 0x2000 | 0x8000000)) == 0;
    }

    internal static (nint Handle, Box Bounds)? Region(AppWindow window, Display screen, Box? anchor = null)
    {
        if (window.WebContent != null) return default;
        var controls = new List<(nint, Box)>();
        EnumChildWindows(window.Handle, (h, _) =>
        {
            if (Native.Pid(h) == window.Pid && Native.IsWindowVisible(h) && IsList(h) &&
                Native.GetWindowRect(h, out var box) && screen.Bounds.Covers(box) &&
                (anchor == null || box.Covers(anchor.Value))) controls.Add((h, box));
            return controls.Count < 2;
        }, 0);
        return controls.Count == 1 ? controls[0] : null;
    }

    public PageMatch Read(PageScope scope)
    {
        var (window, screen, query, anchor, allowed, _) = scope;
        if (query.Horizontal || !allowed() || Region(window, screen, anchor) is not { } region) return default;
        var (h, box) = region;
        int Call(int id, int index = 0, string? text = null) =>
            allowed() && Native.GetAncestor(h, 2) == window.Handle && IsList(h) &&
            Message(h, id, index, text, 2, 350, out var value) != 0 ? (int)value : -2;
        var count = Call(0x18b); // LB_GETCOUNT
        var position = Call(0x18e);
        var height = Call(0x1a1);
        // Window bounds include borders and optional scrollbars. Only rows
        // inside the actual client rectangle count as visible.
        if (height <= 0 || count <= 0 || position < 0 || Native.ClientArea(h) is not { } client ||
            client.Height < height || !box.Covers(client)) return default;
        int size = client.Height / height;
        var rows = new List<WordLine>();
        SearchHint? hint = null;
        int? destination = null;
        if (query.Prefix is { } prefix)
        {
            // Search the exact row or a whole prefix. Matching "ID 27" must not stop at "ID 270".
            const int exact = 0x1a2, startsWith = 0x18f; // LB_FINDSTRINGEXACT, LB_FINDSTRING
            int full = Call(exact, -1, prefix);
            int partial = Call(startsWith, -1, prefix + " ");
            if (full == -2 || partial == -2) return default;
            int index = Math.Max(full, partial);
            if (index < 0) hint = SearchHint.Missing;
            else
            {
                int next = full >= 0 ? Call(exact, index, prefix) : Call(startsWith, index, prefix + " ");
                if (next < 0) return default;
                if (full >= 0 && partial >= 0 || next != index) hint = SearchHint.Ambiguous;
                else if (index < position || index >= position + size)
                {
                    hint = index < position ? SearchHint.Above : SearchHint.Below;
                    destination = Math.Clamp(index - size / 2, 0, Math.Max(0, count - size));
                }
                else
                {
                    int y = client.Top + (index - position) * height;
                    rows.Add(new(prefix, new(client.Left, y, client.Right, y + height)));
                }
            }
        }
        return new(new($"list-{h}", box, rows.ToArray(), position, position == 0, position + size >= count, (down, valid) =>
        {
            int next = query.Edge ? (down ? count - 1 : 0) :
                destination ?? Math.Clamp(position + (down ? 1 : -1) * Math.Max(1, size - 1), 0, count - 1);
            return allowed() && Region(window, screen, anchor) == region && Native.ClientArea(h) == client &&
                Call(0x18e) == position && Call(0x18b) == count && Call(0x1a1) == height && valid() && Call(0x197, next) == 0; // LB_SETTOPINDEX
        }, Hint: hint));
    }
}
