using System.Security.Cryptography;

namespace Aeris.Recording;

internal enum Retention { Delete, Ask, Archive }
internal sealed record RecordingOptions(bool Enabled = false, Retention After = Retention.Ask, string Folder = "",
    bool Encrypt = true, bool Microphone = false, bool SystemAudio = false, int Days = 7, int MaxMiB = 2048, int Rate = 4,
    bool Illustrations = false)
{
    internal string Location(string root) => Path.GetFullPath(Folder.Length == 0 ? Path.Combine(root, "Archive") : Folder);
    internal void Validate()
    {
        if (Folder.Length > 0 && (!Path.IsPathFullyQualified(Folder) || Folder.StartsWith(@"\\") ||
            Path.GetFullPath(Folder).IndexOfAny(Path.GetInvalidPathChars()) >= 0))
            throw new FormatException("Выберите локальную папку для видеозаписей.");
        if (!Enum.IsDefined(After) || Days is < 1 or > 3650 || MaxMiB is < 1 or > 1_000_000 || Rate is < 1 or > 12)
            throw new FormatException("Проверьте срок, размер архива и частоту записи.");
    }
}

[Flags]
internal enum Tracks : byte { Video = 1, Microphone = 2, System = 4, Encrypted = 8 }
internal enum Track : byte { End = 0, Video = 1, Microphone = 2, System = 4 }

internal sealed record Clip(Guid Id, DateTimeOffset Started, Tracks Flags, string Path, long Bytes)
{
    internal bool Encrypted => Flags.HasFlag(Tracks.Encrypted);
    internal bool Allows(Track track) => Enum.IsDefined(track) && (track == Track.End || Flags.HasFlag((Tracks)track));
    internal string Name => $"AERIS-{Id:N}";
    internal byte[] Identity => [.. "AERIS.Recording.1"u8, .. Id.ToByteArray(),
        .. BitConverter.GetBytes(Started.ToUnixTimeMilliseconds()), (byte)Flags];

    internal void WriteHeader(BinaryWriter writer)
    {
        writer.Write("AERISREC1"u8);
        writer.Write(Id.ToByteArray());
        writer.Write(Started.ToUnixTimeMilliseconds());
        writer.Write((byte)Flags);
        // Even a plaintext movie needs an ownership check for unattended cleanup.
        var proof = ProtectedData.Protect(Identity, "AERIS.clip.owner"u8.ToArray(), DataProtectionScope.CurrentUser);
        writer.Write(proof.Length);
        writer.Write(proof);
    }

    internal static Clip Header(BinaryReader reader, string path)
    {
        if (!reader.ReadBytes(9).AsSpan().SequenceEqual("AERISREC1"u8)) throw new InvalidDataException();
        var id = new Guid(reader.ReadBytes(16));
        var started = DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64());
        var flags = (Tracks)reader.ReadByte();
        var clip = new Clip(id, started, flags, path, reader.BaseStream.Length);
        int n = reader.ReadInt32();
        if (n is < 1 or > 8192 || !flags.HasFlag(Tracks.Video) || (int)flags > 15 ||
            System.IO.Path.GetFileNameWithoutExtension(path) != clip.Name) throw new InvalidDataException();
        var owner = ProtectedData.Unprotect(reader.ReadBytes(n), "AERIS.clip.owner"u8.ToArray(), DataProtectionScope.CurrentUser);
        if (!owner.AsSpan().SequenceEqual(clip.Identity)) throw new InvalidDataException();
        return clip;
    }

    internal byte[] Entropy(Track type, long ms, long offset) =>
        [.. Identity, (byte)type, .. BitConverter.GetBytes(ms), .. BitConverter.GetBytes(offset)];
}

internal sealed class Archive(string root, RecordingOptions settings)
{
    internal string Folder { get; } = settings.Location(root);
    internal RecordingOptions Settings => settings;

    internal static bool FileError(Exception ex) => ex is IOException or InvalidDataException or CryptographicException
        or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    static bool Regular(string path) => (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    static Clip? Inspect(string path)
    {
        try
        {
            if (!Regular(path)) return null;
            using var reader = new BinaryReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            return Clip.Header(reader, path);
        }
        catch (Exception ex) when (FileError(ex)) { return null; }
    }

    IEnumerable<Clip> Scan(string extension)
    {
        if (!Directory.Exists(Folder)) yield break;
        foreach (var path in Directory.EnumerateFiles(Folder, "AERIS-*" + extension))
            if (Path.GetExtension(path) == extension && Inspect(path) is { } clip) yield return clip;
    }

    internal List<Clip> Items() => Scan(".aerclip").OrderByDescending(c => c.Started).ToList();

    internal ClipWriter Start(DateTimeOffset? at = null)
    {
        settings.Validate();
        Directory.CreateDirectory(Folder);
        if (File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Папка архива является ссылкой.");
        var flags = Tracks.Video | (settings.Encrypt ? Tracks.Encrypted : 0) |
            (settings.Microphone ? Tracks.Microphone : 0) | (settings.SystemAudio ? Tracks.System : 0);
        var clip = new Clip(Guid.NewGuid(), DateTimeOffset.FromUnixTimeMilliseconds(
            (at ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds()), flags, "", 0);
        return new(clip with { Path = Path.Combine(Folder, clip.Name + ".partial") });
    }

    bool Current(Clip clip, string extension) =>
        clip.Path == Path.Combine(Folder, clip.Name + extension) && Inspect(clip.Path) == clip;

    internal bool Delete(Clip clip)
    {
        if (!Current(clip, ".aerclip") && !Current(clip, ".partial")) return false;
        File.Delete(clip.Path);
        return true;
    }

    internal Clip? Decide(Clip closed, bool? keep)
    {
        if (!Current(closed, ".partial")) throw new IOException("Файл записи изменился.");
        bool save = settings.After switch
        {
            Retention.Delete => false,
            Retention.Archive => true,
            _ => keep ?? throw new InvalidOperationException("Нужно решение о сохранении.")
        };
        if (!save)
        {
            if (!Delete(closed)) throw new IOException("Не удалось удалить запись.");
            return null;
        }
        string path = Path.ChangeExtension(closed.Path, ".aerclip");
        File.Move(closed.Path, path);
        Prune();
        return Inspect(path);
    }

    internal void Prune(DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        var all = Items();
        long total = all.Sum(f => f.Bytes);
        all.Reverse();
        foreach (var file in all)
        {
            if (file.Started >= now.AddDays(-settings.Days) && total <= settings.MaxMiB * 1024L * 1024) break;
            if (Delete(file)) total -= file.Bytes;
        }
    }

    // An open writer holds an exclusive handle. Only recover abandoned partial files at startup.
    internal void DiscardUnfinished(DateTimeOffset? before = null)
    {
        foreach (var file in Scan(".partial"))
            if (before == null || file.Started < before) Delete(file);
    }

    internal void Clear()
    {
        foreach (var file in Items()) Delete(file);
    }
}
