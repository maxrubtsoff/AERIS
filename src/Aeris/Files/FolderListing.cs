using Aeris.Core;

namespace Aeris.Files;

internal sealed record FolderListing(string Text, FileInfo? Selected = null)
{
    internal static FolderListing Read(LocalFolder folder, FolderQuery query, CancellationToken token, bool unrestricted = false)
    {
        const int shown = 20;
        var all = new List<FileInfo>();
        FileInfo? best = null;
        int count = 0;
        bool tied = false;
        var files = new DirectoryInfo(folder.Directory).EnumerateFiles("*", new EnumerationOptions
        {
            IgnoreInaccessible = unrestricted,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System | FileAttributes.Hidden
        });
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!query.Matches(file.Name)) continue;
            count++;
            if (query.Choice == FileChoice.Count) continue;
            if (query.Choice == FileChoice.List)
            {
                all.Add(file);
                continue;
            }
            int compare = best == null ? 1 : query.Choice switch
            {
                FileChoice.Largest => file.Length.CompareTo(best.Length),
                FileChoice.Smallest => best.Length.CompareTo(file.Length),
                FileChoice.Newest => file.LastWriteTimeUtc.CompareTo(best.LastWriteTimeUtc),
                FileChoice.Oldest => best.LastWriteTimeUtc.CompareTo(file.LastWriteTimeUtc),
                _ => 0
            };
            if (compare == 0) tied = true;
            if (compare > 0) { tied = false; best = file; }
        }
        token.ThrowIfCancellationRequested();
        string header = unrestricted ? $"«{folder.Name}» ({folder.Directory})" : $"«{folder.Name}»";
        string summary = $"{header} · найдено файлов — {count}.";
        if (query.Choice == FileChoice.Count) return new(summary);
        if (query.Choice == FileChoice.List)
        {
            var ordered = (unrestricted ? all.OrderByDescending(f => f.LastWriteTimeUtc) : (IEnumerable<FileInfo>)all)
                .Take(shown)
                .Select(f => unrestricted ? $"{Privacy.Clean(f.Name)} ({f.LastWriteTime:dd.MM HH:mm})" : Privacy.Clean(f.Name))
                .ToList();
            if (count > ordered.Count) ordered.Add($"Ещё {count - ordered.Count}. Уточните часть имени или расширение.");
            return new(string.Join("\n", new[] { summary }.Concat(ordered)));
        }
        if (best == null) throw new ToolProblem("Не нашёл подходящего файла в выбранной папке.");
        if (!unrestricted && tied) throw new ToolProblem("Подходит несколько файлов. Уточните часть имени или расширение.");
        if (Privacy.Clean(best.Name) != best.Name || best.Name.Contains(Privacy.Hidden))
            throw new ToolProblem("Имя файла скрыто. Проверьте его самостоятельно.");
        string detail = unrestricted
            ? $"{header} · {best.Name}\nПуть: {best.FullName}\n{best.Length:N0} байт · {best.LastWriteTime:dd.MM.yyyy HH:mm}"
            : $"«{folder.Name}» · {best.Name}\n{best.Length:N0} байт · {best.LastWriteTime:dd.MM.yyyy HH:mm}";
        return new(detail, best);
    }
}
