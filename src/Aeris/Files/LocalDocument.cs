using System.Security.Cryptography;

namespace Aeris.Files;

internal sealed record FileState(string Path, long Bytes, DateTime Written, string Digest)
{
    internal string Preview => $"{Path}\n{Written.ToLocalTime():dd.MM.yyyy HH:mm} · {Bytes:N0} байт · SHA-256 {Digest[..12]}…";
}

internal sealed class ToolProblem(string message) : Exception(message);

internal static class LocalDocument
{
    internal static string Local(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || !Path.IsPathFullyQualified(raw) || raw.StartsWith('\\') ||
            raw.AsSpan(2).Contains(':') || raw.IndexOfAny(['"', '\r', '\n', ';']) >= 0)
            throw new ToolProblem("Выберите локальный путь на этом компьютере.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw));
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new ToolProblem("Нужен локальный фиксированный диск.");
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new ToolProblem("Ссылки и точки подключения в пути не поддерживаются.");
        return path;
    }

    internal static async Task<FileState> Inspect(string path, CancellationToken ct, bool requireContent = true)
    {
        var file = new FileInfo(Local(path));
        if (requireContent && file.Length == 0) throw new ToolProblem("Выбран пустой файл.");
        await using var stream = File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
        var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
        return new(file.FullName, file.Length, file.LastWriteTimeUtc, digest);
    }

    internal static async Task Copy(FileState expected, string copy, CancellationToken ct)
    {
        await using (var input = File.Open(Local(expected.Path), FileMode.Open, FileAccess.Read, FileShare.Read))
        await using (var output = File.Open(copy, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await input.CopyToAsync(output, ct);
        if ((await Inspect(copy, ct)).Digest != expected.Digest)
            throw new ToolProblem("Файл изменился после согласования. Повторите выбор.");
    }
}
