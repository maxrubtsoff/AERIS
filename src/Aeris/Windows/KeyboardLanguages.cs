using System.Globalization;
using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record InputFocus(nint Handle, uint Thread)
{
    internal static InputFocus? Capture(AppWindow window, Display screen)
    {
        var info = new Native.GuiThreadInfo();
        if (!Native.GetGUIThreadInfo(0, ref info) || info.Active != window.Handle ||
            info.Focus == 0 || info.Menu != 0 || info.Capture != 0 || info.Move != 0 || (info.Flags & 0x1e) != 0 ||
            !Native.IsWindowVisible(info.Focus) || Native.GetAncestor(info.Focus, 2) != window.Handle ||
            !Native.GetWindowRect(info.Focus, out var area) || area.Area <= 0 ||
            !screen.Bounds.Contains(area.Center)) return null;
        var thread = Native.GetWindowThreadProcessId(info.Focus, out int pid);
        return thread != 0 && pid == window.Pid ? new(info.Focus, thread) : null;
    }
}

internal sealed record KeyboardLanguage(nint Id, string Tag, string Name)
{
    internal string Title => $"{Name} ({Tag})";
}

internal sealed record KeyboardState(KeyboardLanguage[] Installed, int Current)
{
    internal KeyboardLanguage Active => Installed[Current];
    internal bool Same(KeyboardState other) => Current == other.Current && Installed.SequenceEqual(other.Installed);
    internal KeyboardLanguage? Resolve(InputLanguage request)
    {
        int? index = request.Resolve(Installed.Select(item => item.Tag).ToArray(), Current);
        return index == null ? null : Installed[index.Value];
    }
}

internal interface IKeyboardLanguages
{
    KeyboardState? Read(uint thread);
    bool Request(nint focus, nint id);
}

internal sealed class KeyboardLanguages : IKeyboardLanguages
{
    public KeyboardState? Read(uint thread)
    {
        if (thread == 0) return null;
        int count = GetKeyboardLayoutList(0, null);
        if (count is <= 0 or > 256) return null;
        var handles = new nint[count];
        if (GetKeyboardLayoutList(count, handles) != count || handles.Distinct().Count() != count) return null;
        var current = GetKeyboardLayout(thread);
        int index = Array.IndexOf(handles, current);
        if (current == 0 || index < 0) return null;
        var methods = new KeyboardLanguage[count];
        for (int i = 0; i < count; i++)
        {
            // HKLs and transient language IDs are session-specific. Do not
            // persist them or guess the language from a keyboard device name.
            int language = (int)(handles[i] & 0xffff);
            if ((language & 0x03ff) == 0) return null;
            CultureInfo culture;
            try { culture = CultureInfo.GetCultureInfo(language); }
            catch (CultureNotFoundException) { return null; }
            if (InputLanguage.Parse(culture.Name) is not { Choice: InputChoice.Language }) return null;
            methods[i] = new(handles[i], culture.Name, culture.DisplayName);
        }
        return count == GetKeyboardLayoutList(0, null) && current == GetKeyboardLayout(thread)
            ? new(methods, index) : null;
    }

    // WM_INPUTLANGCHANGEREQUEST is a request to the focused window. It can
    // be rejected. Only a subsequent observation establishes the result.
    public bool Request(nint focus, nint id) => focus != 0 && id != 0 && PostMessageW(focus, 0x0050, 0, id);

    [DllImport("user32")] static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32")] static extern int GetKeyboardLayoutList(int count, [Out] nint[]? values);
    [DllImport("user32")] static extern bool PostMessageW(nint window, uint message, nuint w, nint l);
}
