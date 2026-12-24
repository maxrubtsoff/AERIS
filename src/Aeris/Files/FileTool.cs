using System.Text.Json;
using System.Text.RegularExpressions;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Files;

// Registrations are empty on installation. Only the settings UI can bind a name
// to an executable, its identity and the owner's selected files.
internal sealed record FileTool(string Name, string Purpose, string Application, string Executable,
    string Target, string Folder = "", string Extension = "", string Fingerprint = "")
{
    internal string Key => Commands.Normalize(Name);
    internal string App => Surface.ProcessKey(Application);
    internal string Helper => Surface.ProcessKey(Executable);
    internal bool UsesInput => Extension.Length > 0;
    internal string Description => $"{Name} — {Purpose}" + (UsesInput ? $" (вход {Extension})" : " (без входного файла)");

    static void CheckPath(string path)
    {
        if (string.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[A-Za-z]:\\[^:*?]+\z") ||
            path.Any(char.IsControl) || Path.GetFullPath(path) != path || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            throw new FormatException("Укажите полный локальный путь без параметров.");
    }

    internal static void Validate(IEnumerable<FileTool> tools, bool importing = false)
    {
        var seen = new HashSet<string>();
        foreach (var tool in tools)
        {
            if (tool == null || string.IsNullOrWhiteSpace(tool.Name) || string.IsNullOrWhiteSpace(tool.Purpose) ||
                string.IsNullOrWhiteSpace(tool.Application) || !Regex.IsMatch(tool.Application, @"^[\p{L}0-9._ -]{1,60}\z") ||
                string.IsNullOrWhiteSpace(tool.App) || !seen.Add(tool.Key))
                throw new FormatException("Инструменту нужны уникальное имя, назначение и имя процесса.");
            RegisteredApp.Validate([new(tool.Name, tool.Executable, tool.Purpose)]);
            if (WebHandlers.Current.Contains(tool.Helper))
                throw new FormatException("Веб-клиент нельзя подключить как инструмент обработки файлов.");
            if ((!importing || tool.Fingerprint != "") && !Regex.IsMatch(tool.Fingerprint, @"^[0-9A-F]{64}\z"))
                throw new FormatException("Обновите регистрацию инструмента.");
            CheckPath(tool.Target);
            if (tool.Target.Equals(tool.Executable, StringComparison.OrdinalIgnoreCase) || tool.Folder == null ||
                tool.Extension == null || (tool.Folder.Length > 0) != tool.UsesInput)
                throw new FormatException("Проверьте назначение, папку и расширение входного файла.");
            if (!tool.UsesInput) continue;
            CheckPath(tool.Folder);
            if (!Regex.IsMatch(tool.Extension, @"^\.[\p{L}0-9]{1,12}\z"))
                throw new FormatException("Укажите расширение файла с точкой.");
        }
    }

    internal static async Task<FileTool> Import(string descriptor)
    {
        var info = new FileInfo(LocalDocument.Local(descriptor));
        if (info.Length > 16_384) throw new FormatException("Слишком большое описание инструмента.");
        var options = new JsonSerializerOptions
        {
            AllowDuplicateProperties = false, RespectNullableAnnotations = true,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        };
        var tool = JsonSerializer.Deserialize<FileTool>(await File.ReadAllBytesAsync(info.FullName), options) ??
            throw new FormatException("Пустое описание инструмента.");
        // Do not access any path in an unvalidated descriptor, including a network share.
        Validate([tool], importing: true);
        var id = await ToolProcess.Fingerprint(tool.Executable, CancellationToken.None);
        if (tool.Fingerprint.Length > 0 && tool.Fingerprint != id) throw new FormatException("Программа изменилась.");
        LocalDocument.Local(tool.Target);
        if (tool.UsesInput) LocalDocument.Local(tool.Folder);
        return tool with { Fingerprint = id };
    }

    internal async Task<SelectedFiles> Resolve(InputDay day, CancellationToken ct)
    {
        if (await ToolProcess.Fingerprint(Executable, ct) != Fingerprint)
            throw new ToolProblem("Программа изменилась. Проверьте её и заново подключите инструмент.");
        var target = await LocalDocument.Inspect(Target, ct);
        if (!UsesInput)
        {
            if (day != InputDay.Unique) throw new ToolProblem("Этот инструмент не принимает дополнительный файл.");
            return new(this, target, null);
        }

        var today = DateTime.Today;
        var files = new DirectoryInfo(LocalDocument.Local(Folder)).EnumerateFiles("*" + Extension)
            .Where(f => !f.FullName.Equals(Target, StringComparison.OrdinalIgnoreCase) &&
                f.Extension.Equals(Extension, StringComparison.OrdinalIgnoreCase) &&
                FileSelection.Matches(day, f.LastWriteTime, today))
            .Take(2).ToArray();
        if (files.Length != 1)
            throw new ToolProblem(files.Length == 0 ? $"Не нашёл файл {Extension} за выбранную дату." :
                $"Подходят несколько файлов {Extension}. Уточните день или выберите папку с одним файлом.");
        return new(this, target, await LocalDocument.Inspect(files[0].FullName, ct));
    }
}

internal sealed record SelectedFiles(FileTool Tool, FileState Target, FileState? Source)
{
    internal Operation Operation(Surface surface, Consequence impact)
    {
        string input = Source == null ? "" : "\nИсточник\n" + Source.Preview;
        string payload = $"{Tool.Purpose}\nИнструмент\n{Tool.Executable} · {Tool.Fingerprint[..12]}…\n" +
            $"Заменить файл\n{Target.Preview}{input}\nСохраню прежний файл рядом с оригиналом.";
        return new(surface, Effect.Replace, Target.Path, $"{Target.Digest}|{Source?.Digest}|{Tool.Fingerprint}",
            Tool.Name, payload, Tool.App, impact);
    }
}
