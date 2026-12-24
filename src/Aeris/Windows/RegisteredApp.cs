using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record RegisteredApp(string Name, string Executable, string Purpose = "")
{
    // Set only by the local Windows catalog, never deserialized from settings.
    internal string? AppId { get; init; }
    internal string ProcessName => Surface.ProcessKey(Executable);
    internal string Key => Commands.Normalize(Name);
    internal bool NamedIn(string text) => (" " + Commands.Normalize(text) + " ").Contains(" " + Key + " ", StringComparison.Ordinal);
    internal string Description => Purpose.Length == 0 ? Key : $"{Key} — {Purpose}";

    internal static void Validate(IEnumerable<RegisteredApp> apps)
    {
        var names = new HashSet<string>();
        foreach (var app in apps)
        {
            if (!Scope.RegistrationName(app.Name) || !names.Add(app.Key))
                throw new FormatException("Задайте уникальное короткое имя программы.");
            if (app.Purpose == null || !Regex.IsMatch(app.Purpose, @"^[\p{L}\d .,\-]{0,80}\z") ||
                Privacy.Clean(app.Purpose) != app.Purpose || app.Purpose.Contains(Privacy.Hidden))
                throw new FormatException("Опишите назначение программы в пределах 80 знаков без путей и личных данных.");
            var exe = app.Executable;
            if (string.IsNullOrEmpty(exe) || !Regex.IsMatch(exe, @"^[a-zA-Z]:\\[^:*?]*\.exe\z", RegexOptions.IgnoreCase) ||
                Path.GetFullPath(exe) != exe || exe.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                app.ProcessName is "aeris" or "powershell" or "pwsh" or "cmd" or
                    "wt" or "windowsterminal" or "wscript" or "cscript" or "rundll32" or "mshta" or "explorer")
                throw new FormatException("Выберите локальный EXE оконной программы без параметров запуска.");
        }
    }

    static bool Linked(FileSystemInfo node) => (node.Attributes & FileAttributes.ReparsePoint) != 0;

    internal void CheckLocation()
    {
        var file = new FileInfo(Executable);
        if (new DriveInfo(file.Directory!.Root.FullName).DriveType != DriveType.Fixed)
            throw new IOException("Требуется локальный диск.");
        var folders = new Stack<DirectoryInfo>();
        for (var folder = file.Directory; folder != null; folder = folder.Parent) folders.Push(folder);
        foreach (var folder in folders)
            if (Linked(folder)) throw new IOException("Переход по ссылке запрещён.");
        if (!file.Exists || Linked(file)) throw new IOException("Недоступен локальный EXE.");
    }

    // Pin the executable while checking identity and starting the process.
    internal async Task<string> Fingerprint(CancellationToken token)
    {
        Validate([this]);
        CheckLocation();
        await using var stream = new FileStream(Executable, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (reader.PEHeaders.PEHeader?.Subsystem != Subsystem.WindowsGui ||
            reader.PEHeaders.IsDll) throw new BadImageFormatException();
        stream.Position = 0;
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
    }

    internal bool Owns(AppWindow item)
    {
        if (item.Surface.App != ProcessName) return false;
        try
        {
            using var process = Process.GetProcessById(item.Pid);
            return string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal bool Running()
    {
        var existing = Process.GetProcessesByName(ProcessName);
        foreach (var process in existing) process.Dispose();
        return existing.Length != 0;
    }
}
