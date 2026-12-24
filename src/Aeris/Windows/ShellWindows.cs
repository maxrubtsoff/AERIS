using System.Diagnostics;
using System.Runtime.InteropServices;
using Aeris.Core;
using Microsoft.Win32;

namespace Aeris.Windows;

// The shell also publishes virtual folders in AppsFolder. A display name is
// not an executable and a generic shell command is never accepted as a folder.
internal sealed record ShellFolder(string Name, Guid Id)
{
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    internal static int Owner => Native.Pid(GetShellWindow());

    internal static HashSet<nint> OpenWindows()
    {
        HashSet<nint> result = [];
        if (Type.GetTypeFromProgID("Shell.Application") is { } type && Activator.CreateInstance(type) is { } shell)
            foreach (dynamic item in ((dynamic)shell).Windows())
                try { result.Add((nint)(int)item.HWND); }
                catch (COMException) { }
        return result;
    }

    internal static ShellFolder? Resolve(string key)
    {
        if (Type.GetTypeFromProgID("Shell.Application") is not { } type ||
            Activator.CreateInstance(type) is not { } shell) return null;
        dynamic folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
        ShellFolder? match = null;
        foreach (dynamic item in folder.Items())
        {
            if (item.Name is not string title || Commands.Normalize(title) != key ||
                item.ExtendedProperty("System.Link.Arguments") is string { Length: > 0 } ||
                item.ExtendedProperty("System.Link.TargetParsingPath") is not string target ||
                !target.StartsWith("::", StringComparison.Ordinal) || !Guid.TryParseExact(target[2..], "B", out var id) ||
                !Registered(id)) continue;
            if (match != null && match.Id != id) return null;
            match = new(title, id);
        }
        return match;
    }

    static bool Registered(Guid id)
    {
        string cls = $@"Software\Classes\CLSID\{id:B}";
        using var shadow = Registry.CurrentUser.OpenSubKey(cls);
        using var server = Registry.LocalMachine.OpenSubKey(cls + @"\InProcServer32");
        using var command = Registry.LocalMachine.OpenSubKey(cls + @"\shell\OpenNewWindow\command");
        return shadow == null && server?.GetValue(null) is string dll &&
            string.Equals(dll, Path.Combine(Environment.SystemDirectory, "shell32.dll"), StringComparison.OrdinalIgnoreCase) &&
            command?.GetValue(null) is not string { Length: > 0 } &&
            command?.GetValue("DelegateExecute") is string handler && Guid.TryParse(handler, out var actual) && actual == id;
    }

    internal bool Open()
    {
        if (!Registered(Id)) return false;
        using var process = Process.Start(new ProcessStartInfo($"shell:::{Id:B}")
            { UseShellExecute = true, Verb = "OpenNewWindow" });
        return true;
    }
}
