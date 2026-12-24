using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace WorkFile;

// Test fixture for the installed Configurator. The product never references this assembly.
internal sealed class DesignerProblem(string message) : Exception(message);

internal static class Designer
{
    internal const string App = "1cv8";
    internal const string DatabaseName = "1Cv8.1CD";
    static string Platforms => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), App);
    internal static string[] Versions() => !Directory.Exists(Platforms) ? [] :
        Directory.EnumerateDirectories(Platforms).Select(p => Path.GetFileName(p))
            .Where(s => Version.TryParse(s, out var v) && v.Major == 8 && v.Revision >= 0 &&
                v.ToString() == s && File.Exists(Path.Combine(Platforms, s, "bin", "1cv8.exe")))
            .OrderByDescending(s => Version.Parse(s)).ToArray();

    static string Local(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw) || raw.StartsWith('\\') ||
            raw.AsSpan(2).Contains(':') || raw.IndexOfAny(['"', '\r', '\n', ';']) >= 0)
            throw new DesignerProblem("Выберите локальный путь на этом компьютере.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new DesignerProblem("Нужен локальный фиксированный диск.");
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new DesignerProblem("Ссылки и точки подключения в пути базы не поддерживаются.");
        return path;
    }

    internal static string Exe(string version)
    {
        if (!Versions().Contains(version)) throw new DesignerProblem("Выберите установленную платформу 1С в настройках.");
        return Local(Path.Combine(Platforms, version, "bin", "1cv8.exe"));
    }

    internal static async Task Run(string executable, string database, string root, string phase,
        string[] actions, CancellationToken ct)
    {
        string log = Path.Combine(root, $"{phase}.log"), code = Path.Combine(root, $"{phase}.code");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = root
        };
        foreach (var arg in new[] { "DESIGNER", "/F", database }.Concat(actions)
            .Concat(["/DisableStartupDialogs", "/DisableStartupMessages", "/Out", log, "/DumpResult", code]))
            start.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new DesignerProblem("Не удалось запустить Конфигуратор.");
        try { await child.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            // This process owns a disposable copy. Never terminate unrelated sessions.
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            await child.WaitForExitAsync();
            throw;
        }
        ct.ThrowIfCancellationRequested();
        if (child.ExitCode != 0 || !File.Exists(code) || (await File.ReadAllTextAsync(code, ct)).Trim() != "0")
            throw new DesignerProblem($"Конфигуратор не завершил этап «{phase}». Исходная база сохранена.");
    }

    internal static string VersionFrom(string xml)
    {
        using var reader = XmlReader.Create(Local(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64_000_000
        });
        var root = XDocument.Load(reader).Root ?? throw new InvalidDataException();
        var ns = root.Name.Namespace;
        var props = root.Element(ns + "Configuration")?.Element(ns + "Properties");
        string? name = props?.Element(ns + "Name")?.Value;
        string? number = props?.Element(ns + "Version")?.Value;
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || number?.Length > 80)
            throw new DesignerProblem("Не удалось сверить конфигурацию. Оригинал сохранён.");
        return string.IsNullOrWhiteSpace(number) ? $"{name}, версия не указана" : $"{name} {number}";
    }
}
