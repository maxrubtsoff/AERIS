using System.Security.Cryptography;
using System.Text;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed record Attachment(string Name, string FullPath, string Text, string Digest, FileStream Lease)
    {
        internal string Overview => $"{Name} · SHA-256 {Digest[..12]}…\n{Text}";
        internal bool Dispatched { get; set; }
    }

    readonly List<Attachment> attachments = [];

    static bool LooksLikeSharePath(string line) => line.Contains("aeris-share", StringComparison.OrdinalIgnoreCase);
    string HideLocalPaths(string text)
    {
        foreach (var file in attachments) text = text.Replace(file.FullPath, file.Name, StringComparison.OrdinalIgnoreCase);
        return LooksLikeSharePath(text) ? string.Join("\n", text.Split('\n').Where(l => !LooksLikeSharePath(l))) : text;
    }

    void ClearAttachments()
    {
        foreach (var file in attachments)
        {
            file.Lease.Dispose();
            try
            {
                if (File.Exists(file.FullPath) && (File.GetAttributes(file.FullPath) & FileAttributes.ReparsePoint) == 0 &&
                    new FileInfo(file.FullPath).Length == Encoding.UTF8.GetByteCount(file.Text) &&
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullPath))) == file.Digest)
                    File.Delete(file.FullPath);
                Directory.Delete(Path.GetDirectoryName(file.FullPath)!, false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Panel.Mic.Text = "Проверьте папку временных вложений aeris-share в данных AERIS."; }
        }
        attachments.Clear();
    }

    Attachment? Attached(Inspection state)
    {
        var visible = state.Elements.Where(e => e.Kind is "Text" or "Document" or "Edit" or "ListItem")
            .SelectMany(e => new[] { e.Label, e.Value }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matches = attachments.Where(f => visible.Contains(f.FullPath)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    // A continuous random hex string can look like an IBAN or a card number to the privacy filter.
    // Keep the filter intact for the rest of the path, the recipient and the contents.
    internal static string ShareFolder(Guid id) => id.ToString("N")[..20].Insert(10, ".");

    Attachment Materialize(string name, string text, byte[] bytes, string digest)
    {
        string root = Path.Combine(DataDirectory, "aeris-share");
        Directory.CreateDirectory(root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Folder is linked.");
        string folder = Path.Combine(root, ShareFolder(Guid.NewGuid()));
        string path = Path.Combine(folder, name);
        if (Privacy.Clean(path) != path || path.Length >= 250 || Directory.Exists(folder)) throw new IOException("Unsafe path.");
        Directory.CreateDirectory(folder);
        try
        {
            using (var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(bytes);
            var lease = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(lease)) != digest)
            {
                lease.Dispose();
                throw new IOException("File changed.");
            }
            var item = new Attachment(name, path, text, digest, lease);
            attachments.Add(item);
            return item;
        }
        catch
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0 &&
                new FileInfo(path).Length == bytes.Length && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == digest)
                File.Delete(path);
            Directory.Delete(folder, false);
            throw;
        }
    }

    async Task<Report> Attach(Job job, Step step, View view)
    {
        var window = view.Window!;
        string text = step.Value;
        if (!Scope.FileField(step.Target) || !Scope.SafeFileName(step.FileName) || text.Contains(Privacy.Hidden) ||
            Privacy.Clean(text) != text || text.Length == 0 || !Workspace.Allows(window, true))
            return new("Нужны безопасный текст, имя TXT и поле выбора файла.", true);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        string digest = Convert.ToHexString(SHA256.HashData(bytes));
        var existing = attachments.FirstOrDefault(a => a.Name.Equals(step.FileName, StringComparison.OrdinalIgnoreCase));
        if (existing != null && (existing.Digest != digest || existing.Dispatched))
            return new("Это имя уже использовано. Уточните имя нового документа.", true);
        var ct = job.Cancellation;
        bool Live(Permit p) => Control.Valid(p) && Matches(view) && Workspace.Allows(window, true);
        Task<FieldState[]> FieldsNow() => Read(job, () => Fields.Read(window, Workspace, view.Screen, step.Target, ct));
        Task<Inspection> Status() => Read(job, () => Inspection.Read(window, view.Screen, ct));
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        if (!Live(permit)) return new(Changed, true);
        var fields = await FieldsNow();
        if (fields.Length != 1 || fields[0].ReadOnly) return new("Не нашёл доступного поля выбора файла.", true);
        var field = fields[0];
        if (existing?.FullPath == field.Value) return Report.Already("Уже выполнено. Имя и содержимое вложения совпадают.");
        var state = await Status();
        if (!Live(permit) || $"{window.Handle}/{state.Version}" != view.State) return new(Changed, true);
        Operation DescribeFile(Inspection latest, FieldState current) => new(window.Surface, Effect.Send,
            current.Key, $"{latest.Version}/{current.Tool}/{current.Bounds}/{digest}",
            $"{latest.Caption} — {current.Label}",
            $"{HideLocalPaths(latest.Relevant)}\nНовый файл {step.FileName} · SHA-256 {digest[..12]}…\n{text}",
            "Приложение может получить файл сразу.", step.Impact);
        var review = Review.Groups(job, [DescribeFile(state, field)]).Single();
        if (!await Ask(job, review, "Указать документ в поле файла? Приложение может сразу получить его содержимое."))
            return Report.Cancelled;

        permit = await Control.WaitAsync(job, waiting: Waiting);
        if (!Live(permit)) return new(Changed, true);
        var current = await FieldsNow();
        var live = await Status();
        if (current.Length != 1 || !current[0].Same(field) || !Live(permit) ||
            !review.Consume(job, DescribeFile(live, current[0]))) return new(Changed, true);
        var item = existing ?? Materialize(step.FileName, text, bytes, digest);
        bool applied = await Read(job, () => Fields.Write(window, Workspace, current[0], item.FullPath,
            () => Control.Valid(permit) && Workspace.Allows(window, true, field.Tool) && Native.GetForegroundWindow() == window.Handle));
        if (!applied || !Live(permit)) return Report.Unknown;
        var after = await FieldsNow();
        if (after.Length != 1 || after[0].Key != field.Key || after[0].Value != item.FullPath || !Live(permit))
            return Report.Unknown;
        Trace?.Invoke("file-selected");
        return Report.Confirmed($"Проверено. В поле выбора указан {item.Name}. Отправка требует отдельного согласия.");
    }
}
