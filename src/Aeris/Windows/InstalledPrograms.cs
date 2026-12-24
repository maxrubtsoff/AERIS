using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Core;
using Aeris.Core;
using Microsoft.Win32;

namespace Aeris.Windows;

// The catalog stays local. Neither registry commands nor shortcuts are executed.
// Packaged programs are activated by their registered ID, never by running their executable.
internal static class InstalledPrograms
{
    internal static RegisteredApp[] Read()
    {
        var entries = new List<RegisteredApp>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var apps = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
                    if (apps == null) continue;
                    foreach (var name in apps.GetSubKeyNames())
                    {
                        try
                        {
                            using var entry = apps.OpenSubKey(name);
                            if (entry?.GetValue(null) is not string path) continue;
                            path = path.Trim().Trim('"');
                            if (Path.GetFileName(path).Equals(name, StringComparison.OrdinalIgnoreCase))
                                Add(path, null);
                        }
                        catch (Exception ex) when (Unavailable(ex)) { }
                    }
                }
                catch (Exception ex) when (Unavailable(ex)) { }
            }

        // AppsFolder also contains packaged apps, URLs and shortcuts with
        // arguments. Do not turn these into commands or follow links.
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is { } type && Activator.CreateInstance(type) is { } shell)
            {
                dynamic? folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
                if (folder != null)
                    foreach (dynamic item in folder.Items())
                    {
                        try
                        {
                            if (item.Path is string id && id.Contains('!') && item.Name is string display &&
                                PackageEntry(id, display) is { } package)
                            {
                                entries.Add(package);
                                continue;
                            }
                            if (item.ExtendedProperty("System.Link.TargetParsingPath") is string target &&
                                item.ExtendedProperty("System.Link.Arguments") is not string { Length: > 0 } &&
                                item.Name is string label)
                                Add(target, label);
                        }
                        catch (Exception ex) when (Unavailable(ex)) { }
                    }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { }
        return [.. entries.Distinct()];

        void Add(string path, string? label)
        {
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
            // Windows can expose a different Start menu name for the same executable.
            if (!paths.Add(path) && (label == null || !Scope.RegistrationName(label))) return;
            try
            {
                var app = new RegisteredApp(Surface.ProcessKey(path), path);
                RegisteredApp.Validate([app]);
                app.CheckLocation();
                var title = label;
                if (title == null || !Scope.RegistrationName(title))
                {
                    var info = FileVersionInfo.GetVersionInfo(path);
                    title = new[] { info.FileDescription, info.ProductName, Path.GetFileNameWithoutExtension(path) }
                        .FirstOrDefault(n => n != null && Scope.RegistrationName(n));
                }
                if (title != null) entries.Add(app with { Name = title });
            }
            catch (Exception ex) when (Unavailable(ex)) { }
        }
    }

    // Resolve only actual Start registrations. A shortcut's command line,
    // a model-supplied path or a guessed package name cannot authorize launch.
    static RegisteredApp? PackageEntry(string id, string label)
    {
        if (!Scope.RegistrationName(label) || id.Split('!') is not [var family, var entry] ||
            family.Length == 0 || entry.Length == 0 || id.IndexOfAny(['\\', '/', ':']) >= 0) return null;
        var info = AppInfo.GetFromAppUserModelId(id);
        if (info?.AppUserModelId != id || info.PackageFamilyName != family || info.Package.IsFramework) return null;
        string folder = Path.GetFullPath(info.Package.InstalledPath);
        using var file = File.OpenRead(Path.Combine(folder, "AppxManifest.xml"));
        var root = XElement.Load(file);
        XNamespace ns = root.Name.Namespace;
        var app = root.Element(ns + "Applications")?.Elements(ns + "Application")
            .SingleOrDefault(x => (string?)x.Attribute("Id") == entry);
        if ((string?)app?.Attribute("Executable") is not { Length: > 0 } relative ||
            Path.IsPathRooted(relative)) return null;
        var path = Path.GetFullPath(Path.Combine(folder, relative));
        if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        var registered = new RegisteredApp(label, path) { AppId = id };
        RegisteredApp.Validate([registered]);
        registered.CheckLocation();
        return registered;
    }

    internal static async Task<AppListEntry?> Activation(RegisteredApp app, CancellationToken token)
    {
        if (app.AppId is not { } id || PackageEntry(id, app.Name) != app) return null;
        var package = AppInfo.GetFromAppUserModelId(id)?.Package;
        if (package == null) return null;
        var list = await package.GetAppListEntriesAsync().AsTask(token);
        return list.SingleOrDefault(x => x.AppUserModelId == id &&
            Commands.Normalize(x.DisplayInfo.DisplayName) == app.Key);
    }

    static bool Unavailable(Exception error) => error is IOException or SecurityException or UnauthorizedAccessException
        or FormatException or ArgumentException or InvalidOperationException or BadImageFormatException
        or System.Xml.XmlException or NotSupportedException or COMException or System.ComponentModel.Win32Exception
        or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException;

    internal static (RegisteredApp? App, NameMatch Match) Find(IEnumerable<RegisteredApp> apps, string target)
    {
        var query = new ProgramName(target);
        var best = NameMatch.None;
        RegisteredApp? choice = null;
        foreach (var app in apps)
        {
            var match = query.Match(app.Name);
            var file = query.Match(app.ProcessName);
            if (file > match) match = file;
            if (match == NameMatch.None || match < best) continue;
            if (match == best && (choice?.AppId != app.AppId ||
                !string.Equals(choice?.Executable, app.Executable, StringComparison.OrdinalIgnoreCase)))
                choice = null;
            else choice = app;
            best = match;
        }
        return (choice, best);
    }
}
