using System.Windows.Automation;
using System.Windows.Automation.Text;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record FieldSelection(FieldState Field, TextFragment Fragment, string Caption, AutomationElement Source)
{
    internal bool Same(FieldSelection other) => Caption == other.Caption && Field.Same(other.Field) &&
        Fragment.Same(other.Fragment);
}

internal static partial class Fields
{
    // A user can point out a passage without ever mentioning a selection.
    // Probe only range occupancy before deciding whether to withhold a view.
    internal static bool HasSelection(AppWindow window, Workspace space, Inspection state, CancellationToken token, nint anchor = 0)
    {
        foreach (var fact in state.Elements)
        {
            if (fact.Kind != "Edit" || fact.Protected || !fact.Enabled || fact.Value.Length == 0) continue;
            token.ThrowIfCancellationRequested();
            if (!space.Directed(window, anchor)) return true;
            var element = fact.Source;
            try
            {
                if (!element.Current.HasKeyboardFocus) continue;
                if (space.Allows(window, tool: Tool.Integration))
                {
                    var h = (nint)element.Current.NativeWindowHandle;
                    if (Standard(h, window) && FocusedChild(window.Handle) == h)
                        return ReadLength(h, 0x00B0, 0, 0, 2, Timeout, out var selection) == 0 || selection < 0 ||
                            ((int)selection & 0xffff) != (int)selection >> 16;
                }
                return element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern) &&
                    ((TextPattern)pattern).GetSelection().Any(range => range.GetText(1).Length > 0);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                continue;
            }
        }
        return false;
    }

    internal static FieldSelection? Selected(AppWindow window, Workspace space, Display display, CancellationToken token,
        bool allowCaret = false)
    {
        if (!space.Allows(window) || Native.GetForegroundWindow() != window.Handle) return null;
        var state = Inspection.Read(window, display, token);
        var focused = state.Elements.Where(e => e.Kind == "Edit" && e.Enabled && !e.Protected &&
            !e.Help.Contains(Privacy.Hidden) && !Scope.FileField(e.Label) && space.At(window, e.Rect) &&
            space.Allows(window) && e.Source.Current.HasKeyboardFocus).Take(2).ToArray();
        if (focused is not [var item]) return null;

        var field = Read(window, space, display, item.Label, token, state).SingleOrDefault(f => f.Key == item.Id);
        if (field == null || !space.Allows(window, tool: field.Tool)) return null;
        var range = Range(window, field, item.Source, allowCaret);
        return range == null || !space.Allows(window) || !space.At(window, field.Bounds) ||
            state.Caption != Privacy.Clean(Native.Title(window.Handle)) ? null : new(field, range, state.Caption, item.Source);
    }

    static TextFragment? Range(AppWindow window, FieldState field, AutomationElement element, bool allowCaret)
    {
        if (Native.GetForegroundWindow() != window.Handle || !element.Current.HasKeyboardFocus ||
            element.Current.IsPassword || !element.Current.IsEnabled || element.Current.IsOffscreen) return null;
        var fragment = field.Tool == Tool.Integration ? NativeRange(window, field.NativeId, allowCaret)
            : AutomationRange(element, allowCaret);
        return fragment?.Document == field.Value && element.Current.HasKeyboardFocus ? fragment : null;
    }

    static TextFragment? NativeRange(AppWindow window, nint handle, bool allowCaret)
    {
        // EM_GETSEL packs two 16-bit offsets. ReadNative limits the entire
        // document to 24,000 code units. Rich Edit uses a different indexing model.
        string type = Native.Class(handle).ToUpperInvariant();
        if (type != "EDIT" && !type.StartsWith("WINDOWSFORMS10.EDIT.", StringComparison.Ordinal)) return null;
        if (!Standard(handle, window) || FocusedChild(window.Handle) != handle || ReadNative(handle) is not { } raw ||
            ReadLength(handle, 0x00B0, 0, 0, 2, Timeout, out var selection) == 0 || selection < 0) return null;
        return TextFragment.Capture(raw, (int)selection & 0xffff, (int)selection >> 16, allowCaret);
    }

    static TextFragment? AutomationRange(AutomationElement item, bool allowCaret)
    {
        if (!item.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
        var text = (TextPattern)pattern;
        if (text.GetSelection() is not [var range]) return null;
        var whole = text.DocumentRange;
        var prefix = whole.Clone();
        var suffix = whole.Clone();
        prefix.MoveEndpointByRange(TextPatternRangeEndpoint.End, range, TextPatternRangeEndpoint.Start);
        suffix.MoveEndpointByRange(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End);
        var before = prefix.GetText(MaxText + 1);
        var chosen = range.GetText(MaxText + 1);
        var after = suffix.GetText(MaxText + 1);
        string raw = before + chosen + after;
        return raw.Length <= MaxText && raw == whole.GetText(MaxText + 1)
            ? TextFragment.Capture(raw, before.Length, before.Length + chosen.Length, allowCaret) : null;
    }

    internal static bool ReplaceSelection(AppWindow window, Workspace space, FieldSelection selected,
        string replacement, string expected, Func<bool> valid)
    {
        var field = selected.Field;
        bool Allowed() => valid() && space.Allows(window) && space.At(window, field.Bounds) &&
            space.Allows(window, true, field.Tool) && Native.GetForegroundWindow() == window.Handle;
        string value = expected.ReplaceLineEndings("\r\n");
        if (field.ReadOnly || value.Length > MaxText || !Allowed() || selected.Fragment.Replace(replacement) != expected ||
            Range(window, field, selected.Source, selected.Fragment.Selected.Length == 0) is not { } live ||
            !selected.Fragment.Same(live)) return false;
        if (field.Tool == Tool.Integration)
        {
            // EM_REPLACESEL changes just the selected range and keeps native undo.
            if (!Standard(field.NativeId, window) || (Style(field.NativeId, -16) & 0x800) != 0 ||
                FocusedChild(window.Handle) != field.NativeId || !Allowed()) return false;
            return SetText(field.NativeId, 0x00C2, 1, replacement.ReplaceLineEndings("\r\n"), 2, Timeout, out _) != 0;
        }
        // ValuePattern has no range write. Reconstruct the entire plain Edit
        // locally from the approved snapshot, preserving all other text.
        if (field.ValuePattern is not { } edit || edit.Current.IsReadOnly ||
            FieldState.Lines(edit.Current.Value) != field.Value || !selected.Source.Current.HasKeyboardFocus || !Allowed())
            return false;
        edit.SetValue(value);
        return true;
    }
}
