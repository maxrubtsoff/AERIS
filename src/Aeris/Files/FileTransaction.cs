using System.Security.Cryptography;
using Aeris.Core;

namespace Aeris.Files;

// Work on private copies. The only live write is a same-volume replacement
// with a backup after separate verification and a last check of the permit.
internal sealed class FileTransaction : IDisposable
{
    readonly SelectedFiles selected;
    readonly string parent, root, copy;
    readonly string? input;
    string? applied;
    byte[]? verified;

    internal FileTransaction(SelectedFiles selected)
    {
        this.selected = selected;
        parent = Path.GetDirectoryName(selected.Target.Path)!;
        root = Path.Combine(parent, ".aeris-" + Guid.NewGuid().ToString("N") + ".work");
        var folder = Path.Combine(root, "target");
        copy = Path.Combine(folder, Path.GetFileName(selected.Target.Path));
        input = selected.Source == null ? null : Path.Combine(root, "input" + selected.Tool.Extension);
        if (Directory.Exists(root)) throw new IOException("Folder already exists.");
        Directory.CreateDirectory(folder);
    }

    internal async Task Prepare(CancellationToken ct)
    {
        await LocalDocument.Copy(selected.Target, copy, ct);
        if (selected.Source != null) await LocalDocument.Copy(selected.Source, input!, ct);
    }

    internal async Task Apply(CancellationToken ct)
    {
        var result = await ToolProcess.Run(selected.Tool, root, "apply", copy, input, ct);
        applied = (await LocalDocument.Inspect(copy, ct)).Digest;
        if (result.Digest != applied || applied == selected.Target.Digest)
            throw new ToolProblem("Не подтверждено изменение рабочей копии. Оригинал сохранён.");
    }

    internal async Task<string> Verify(CancellationToken ct)
    {
        var receipt = await ToolProcess.Run(selected.Tool, root, "verify", copy, input, ct);
        var actual = (await LocalDocument.Inspect(copy, ct)).Digest;
        if (applied != actual || receipt.Digest != actual)
            throw new ToolProblem("Результат проверки расходится с рабочей копией. Оригинал сохранён.");
        verified = Convert.FromHexString(actual);
        return Privacy.Clean(receipt.Summary);
    }

    internal async Task<string> Install(Func<bool> allowed, CancellationToken ct)
    {
        if (verified == null || !allowed()) throw new ToolProblem("Исходный файл сохранён. Проверьте согласование.");
        var expected = verified;
        verified = null;
        string original = LocalDocument.Local(selected.Target.Path);
        string backup = Path.Combine(parent, $"AERIS-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.bak");
        await using var old = File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var previous = await SHA256.HashDataAsync(old, ct);
        if (Convert.ToHexString(previous) != selected.Target.Digest)
            throw new ToolProblem("Исходный файл изменился во время проверки. Замену отменил.");
        // ReplaceFileW needs exclusive access to the replacement, not the original.
        await using (var updated = File.OpenRead(LocalDocument.Local(copy)))
        {
            var actual = await SHA256.HashDataAsync(updated, ct);
            if (updated.Length == 0 || !expected.SequenceEqual(actual))
                throw new ToolProblem("Рабочая копия изменилась. Исходный файл сохранён.");
        }
        ct.ThrowIfCancellationRequested();
        if (!allowed()) throw new ToolProblem("Изменились условия. Исходный файл сохранён.");
        try { File.Replace(copy, original, backup); }
        catch (IOException) when (File.Exists(backup))
        {
            throw new ToolProblem($"Не удалось завершить замену. Сверьте исходный файл и {Path.GetFileName(backup)}.");
        }
        try
        {
            await using var installed = File.Open(original, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var actual = await SHA256.HashDataAsync(installed, ct);
            if (!actual.SequenceEqual(expected) || (await LocalDocument.Inspect(backup, ct)).Digest != selected.Target.Digest)
                throw new IOException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ToolProblem("Файл заменён. Нужна ручная проверка файла и резервной копии.");
        }
        return Path.GetFileName(backup);
    }

    public void Dispose()
    {
        // Only this transaction's newly-created working directory is eligible.
        if (Path.GetDirectoryName(Path.GetFullPath(root)) != parent || !Path.GetFileName(root).StartsWith(".aeris-")) return;
        try { Directory.Delete(root, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CleanupFailed = true; }
    }

    internal bool CleanupFailed { get; private set; }
}
