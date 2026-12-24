using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Aeris.Core;
using Microsoft.Win32;

namespace Aeris.Windows;

// Read association metadata only. Never invoke a registry command, open a page
// or inspect a window to determine whether its process can handle web URLs.
internal sealed class WebHandlers
{
    static volatile WebHandlers? current;
    internal static WebHandlers Current => current ?? Refresh();

    readonly HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
    bool incomplete;
    internal bool Uncertain => incomplete || names.Count == 0;
    internal IReadOnlySet<string> Names => names;
    internal bool Contains(string process) => names.Contains(process);
    internal Surface Describe(string process, string window) => new(process, window, Browser: Uncertain || Contains(process));

    // Ask Windows for the executable only. Never run the association's command
    // line, pass a URL, or accept a path proposed by the language model.
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int AssocQueryStringW(uint flags, uint query, string protocol, string verb,
        StringBuilder output, ref uint length);

    internal static string? DefaultBrowserPath()
    {
        const uint protocol = 0x1000, executable = 2;
        var path = new StringBuilder(32768);
        uint length = (uint)path.Capacity;
        return AssocQueryStringW(protocol, executable, "https", "open", path, ref length) == 0 &&
            Path.IsPathFullyQualified(path.ToString()) ? path.ToString() : null;
    }

    internal static WebHandlers Refresh()
    {
        var result = new WebHandlers();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                try { result.Read(hive, view); }
                catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException
                    or ArgumentException or RegexMatchTimeoutException)
                {
                    result.incomplete = true;
                }
        current = result;
        return result;
    }

    static string? Value(RegistryKey key, string name = "") =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;

    internal static string? ProcessName(string command)
    {
        var match = Regex.Match(command, @"^\s*""?(?<path>[^""\r\n]+?\.exe)(?:""|\s|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
        return match.Success ? Surface.ProcessKey(match.Groups["path"].Value) : null;
    }

    void Include(RegistryKey root, string key)
    {
        using var entry = root.OpenSubKey(key + @"\shell\open\command");
        if (entry != null && Value(entry) is { } line && ProcessName(line) is { Length: > 0 } name) names.Add(name);
    }

    void Read(RegistryHive hive, RegistryView view)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var clients = root.OpenSubKey(@"Software\Clients\StartMenuInternet");
        if (clients != null)
            foreach (string key in clients.GetSubKeyNames()) Include(clients, key);

        using var apps = root.OpenSubKey(@"Software\RegisteredApplications");
        if (apps == null) return;
        using var classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
        foreach (var app in apps.GetValueNames())
        {
            if (Value(apps, app) is not { Length: > 0 } path) continue;
            using var urls = root.OpenSubKey(path + @"\URLAssociations");
            if (urls == null) continue;
            if (Value(urls, "https") is { Length: > 0 } secure) Include(classes, secure);
            if (Value(urls, "http") is { Length: > 0 } plain) Include(classes, plain);
        }
    }
}
