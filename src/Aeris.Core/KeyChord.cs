namespace Aeris.Core;

// Closed input grammar in restricted mode; full Windows keyboard support in unrestricted mode.
public readonly record struct KeyChord(ushort Code, bool Extended, bool Control, bool Shift, bool Alt = false, bool Win = false)
{
    public static KeyChord? Parse(string name, bool unrestricted = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (unrestricted) return ParseUnrestricted(name.Trim().ToLowerInvariant());
        bool ctrl = name.StartsWith("ctrl+", StringComparison.Ordinal);
        if (ctrl) name = name[5..];
        bool alt = name.StartsWith("alt+", StringComparison.Ordinal);
        if (alt) name = name[4..];
        bool shift = name.StartsWith("shift+", StringComparison.Ordinal);
        if (shift) name = name[6..];
        if (ctrl && alt) return null; // Never allow ctrl+alt+* (e.g. ctrl+alt+delete).
        int code = name switch
        {
            "left" when !alt || !ctrl && !shift => 0x25,
            "right" when !alt || !ctrl && !shift => 0x27,
            "up" when !alt => 0x26,
            "down" when !alt => 0x28,
            "home" when !alt => 0x24,
            "end" when !alt => 0x23,
            "pageup" when !ctrl && !alt => 0x21,
            "pagedown" when !ctrl && !alt => 0x22,
            "tab" when !ctrl && !alt => 0x09,
            "enter" when !alt => 0x0D,
            "escape" when !ctrl && !shift && !alt => 0x1B,
            "backspace" when !alt && !shift => 0x08,
            "delete" when !ctrl && !shift && !alt => 0x2E,
            "space" when !ctrl && !alt => 0x20,
            "f2" when !alt && !shift => 0x71,
            "f5" when !alt && !shift => 0x74,
            "a" when ctrl && !shift && !alt => 0x41,
            "c" when ctrl && !shift && !alt => 0x43,
            "f" when ctrl && !shift && !alt => 0x46,
            "l" when ctrl && !shift && !alt => 0x4C,
            "s" when ctrl && !shift && !alt => 0x53,
            "t" when ctrl && !shift && !alt => 0x54,
            "v" when ctrl && !shift && !alt => 0x56,
            "w" when ctrl && !shift && !alt => 0x57,
            "x" when ctrl && !shift && !alt => 0x58,
            "y" when ctrl && !shift && !alt => 0x59,
            "z" when ctrl && !alt => 0x5A,
            "plus" when ctrl && !shift && !alt => 0x6B,
            "minus" when ctrl && !shift && !alt => 0x6D,
            "0" when ctrl && !shift && !alt => 0x30,
            _ => 0
        };
        return code == 0 ? null : new((ushort)code, code is (>= 0x21 and <= 0x28) or 0x2E, ctrl, shift, alt);
    }

    static KeyChord? ParseUnrestricted(string raw)
    {
        bool ctrl = false, alt = false, shift = false, win = false;
        string[] parts = raw.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        if (raw.EndsWith("++", StringComparison.Ordinal) || raw == "+")
            parts = [.. parts.Append("plus")];
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i])
            {
                case "ctrl" or "control": ctrl = true; break;
                case "alt": alt = true; break;
                case "shift": shift = true; break;
                case "win" or "meta" or "super" or "cmd": win = true; break;
                default: return null;
            }
        }
        var key = parts[^1];
        if (ctrl && alt && key is "delete" or "del") return null; // Windows SAS cannot be synthesized anyway.
        int code = key.Length == 1 && key[0] is >= 'a' and <= 'z' ? char.ToUpperInvariant(key[0])
            : key.Length == 1 && key[0] is >= '0' and <= '9' ? key[0]
            : key switch
            {
                "left" => 0x25, "up" => 0x26, "right" => 0x27, "down" => 0x28,
                "home" => 0x24, "end" => 0x23, "pageup" or "pgup" => 0x21, "pagedown" or "pgdn" => 0x22,
                "tab" => 0x09, "enter" or "return" => 0x0D, "escape" or "esc" => 0x1B,
                "backspace" or "bksp" => 0x08, "delete" or "del" => 0x2E, "insert" or "ins" => 0x2D,
                "space" => 0x20, "printscreen" or "prtsc" => 0x2C, "win" or "lwin" or "meta" or "super" => 0x5B,
                "apps" or "menu" => 0x5D,
                "f1" => 0x70, "f2" => 0x71, "f3" => 0x72, "f4" => 0x73, "f5" => 0x74, "f6" => 0x75,
                "f7" => 0x76, "f8" => 0x77, "f9" => 0x78, "f10" => 0x79, "f11" => 0x7A, "f12" => 0x7B,
                "plus" or "+" or "=" or "equals" => 0xBB, "minus" or "-" => 0xBD,
                "multiply" or "numpad*" or "numpad_multiply" or "*" => 0x6A,
                "add" or "numpad+" or "numpad_add" => 0x6B,
                "subtract" or "numpad-" or "numpad_subtract" => 0x6D,
                "[" => 0xDB, "]" => 0xDD, "\\" => 0xDC, ";" => 0xBA, "'" => 0xDE,
                "," => 0xBC, "." => 0xBE, "/" => 0xBF, "`" => 0xC0,
                _ => 0
            };
        if (code == 0) return null;
        bool extended = code is (>= 0x21 and <= 0x28) or 0x2C or 0x2D or 0x2E or 0x5B or 0x5D;
        return new((ushort)code, extended, ctrl, shift, alt, win);
    }
}
