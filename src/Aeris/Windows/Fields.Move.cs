using System.Globalization;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Aeris.Core;

namespace Aeris.Windows;

internal static partial class Fields
{
    internal static bool SetRange(AppWindow window, Workspace space, FieldSelection selected,
        TextFragment target, Func<bool> valid)
    {
        var field = selected.Field;
        bool Allowed() => valid() && space.At(window, field.Bounds) && space.Allows(window, true, field.Tool) &&
            Native.GetForegroundWindow() == window.Handle && selected.Source.Current.HasKeyboardFocus;
        bool SameRange() => Range(window, field, selected.Source, allowCaret: true) is { } current &&
            selected.Fragment.Same(current);
        if (target.Document != field.Value || !Allowed()) return false;
        if (field.Tool == Tool.Integration)
        {
            nint handle = field.NativeId;
            if (!Standard(handle, window) || !Native.GetWindowRect(handle, out var box) || box != field.Bounds ||
                ReadNative(handle) is not { } raw || !Offsets(target, raw, out int from, out int to) ||
                !SameRange() || !Allowed() || FocusedChild(window.Handle) != handle) return false;
            return ReadLength(handle, 0x00B1, from, to, 2, Timeout, out _) != 0; // EM_SETSEL
        }
        if (!selected.Source.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return false;
        var text = (TextPattern)pattern;
        if (text.SupportedTextSelection == SupportedTextSelection.None) return false;
        var range = SelectableRange(text.DocumentRange, target);
        if (range == null || !SameRange() || !Allowed()) return false;
        range.Select();
        return true;
    }

    // Only the two exact line ending representations are supported. A raw offset
    // must not be used for a normalized selection after a CRLF.
    static bool Offsets(TextFragment target, string raw, out int from, out int to)
    {
        from = target.Start;
        to = target.End;
        if (raw == target.Document) return true;
        if (raw != target.Document.ReplaceLineEndings("\r\n")) return false;
        from += target.Document.AsSpan(0, target.Start).Count('\n');
        to += target.Document.AsSpan(0, target.End).Count('\n');
        return true;
    }

    static TextPatternRange? SelectableRange(TextPatternRange document, TextFragment target)
    {
        var raw = document.GetText(MaxText + 1);
        if (!Offsets(target, raw, out int start, out int end)) return null;
        var left = Prefix(document, raw[..start]);
        var right = Prefix(document, raw[..end]);
        if (left == null || right == null) return null;
        right.MoveEndpointByRange(TextPatternRangeEndpoint.Start, left, TextPatternRangeEndpoint.End);
        return right.GetText(MaxText + 1) == raw[start..end] ? right : null;
    }

    // A provider can count a line break, a surrogate pair or a sequence of
    // combining marks as one unit. Try ranges in memory, never on the live selection.
    static TextPatternRange? Prefix(TextPatternRange document, string prefix)
    {
        if (prefix.Length == 0) return Empty();
        int[] counts = [prefix.Length, FieldState.Lines(prefix).Length, StringInfo.ParseCombiningCharacters(prefix).Length];
        foreach (var count in counts.Distinct())
        {
            var range = Empty();
            range.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, count);
            if (range.GetText(MaxText + 1) == prefix) return range;
        }
        return null;

        TextPatternRange Empty()
        {
            var copy = document.Clone();
            copy.MoveEndpointByRange(TextPatternRangeEndpoint.End, document, TextPatternRangeEndpoint.Start);
            return copy;
        }
    }
}
