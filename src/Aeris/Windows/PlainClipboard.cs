using Aeris.Core;

namespace Aeris.Windows;

internal readonly record struct ClipboardWrite(bool Cleared, ClipboardStamp? Verified);

internal sealed class PlainClipboard(IClipboardPort port, nint owner)
{
    const uint UnicodeText = 13;

    internal ClipboardStamp? Stamp => port.Stamp;

    static string? Check(string? raw)
    {
        if (raw == null || Scope.ContainsPath(raw)) return null;
        return TextFragment.Capture(raw, 0, raw.Length)?.Selected;
    }

    internal string? Read(ClipboardStamp expected, Func<bool> valid)
    {
        bool Current() => valid() && port.Stamp == expected;
        if (owner == 0 || expected.Owner == 0 || !Current() || !port.Open(owner)) return null;
        bool closed;
        string? text;
        try
        {
            if (expected.Owner != owner && port.Protected || !Current()) return null;
            text = ClipboardBlock.Decode(port.Get(UnicodeText));
        }
        finally { closed = port.Close(); }
        return closed && Current() ? Check(text) : null;
    }

    internal ClipboardWrite Copy(ClipboardStamp expected, string value, Func<bool> valid)
    {
        if (owner == 0 || Check(value) != value || !valid()) return default;
        uint exclude = port.ExcludeFormat;
        if (exclude == 0) return default;
        // Prepare everything before the irreversible EmptyClipboard call.
        string raw = value.ReplaceLineEndings("\r\n");
        using var content = ClipboardBlock.Encode(raw);
        using var marker = ClipboardBlock.Marker();
        if (content == null || marker.IsInvalid || !port.Open(owner)) return default;
        bool closed;
        ClipboardStamp? written = null;
        try
        {
            if (!valid() || port.Stamp != expected || !port.Clear()) return default;
            // Publish the history/sync exclusion first. Never publish unmarked
            // text, retry, or erase another program's subsequent clipboard entry.
            if (marker.Publish(port, exclude) && valid() && content.Publish(port, UnicodeText) &&
                ClipboardBlock.Decode(port.Get(UnicodeText)) == raw)
                written = port.Stamp;
        }
        finally { closed = port.Close(); }
        return new(true, closed && written is { } stamp && stamp.Owner == owner &&
            stamp.Sequence != expected.Sequence && port.Stamp == stamp ? stamp : null);
    }
}
