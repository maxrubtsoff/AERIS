using System.Runtime.InteropServices;
using Aeris.Core;
using Microsoft.Win32.SafeHandles;

namespace Aeris.Files;

// The alias is the only part of a registration that can appear in the model's tools.
internal sealed record LocalFolder(string Name, string Directory, string Identity, bool AllowCopies)
{
    internal string Key => Commands.Normalize(Name);

    // Stable tool identifiers. Local paths and registry values never leave Windows.
    static readonly Dictionary<string, Func<string>> known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["downloads"] = () => Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}", null) as string ?? "",
        ["desktop"] = () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        ["documents"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ["pictures"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        ["videos"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        ["music"] = () => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
    };

    internal static LocalFolder? Resolve(IReadOnlyList<LocalFolder> folders, string name, string request)
    {
        var key = Commands.Normalize(name);
        if (folders.SingleOrDefault(f => f.Key == key) is { } saved)
            return FolderQuery.Named(request, saved.Name) ? saved : null;
        return known.TryGetValue(key, out var locate) ? Register(key, locate(), false) : null;
    }

    internal static string Available(IReadOnlyList<LocalFolder> folders, string request) =>
        string.Join(" | ", folders.Where(f => FolderQuery.Named(request, f.Name))
            .Select(f => f.AllowCopies ? f.Name + " (копирование)" : f.Name)
            .Concat(known.Keys.Except(folders.Select(f => f.Key))));

    internal static LocalFolder Register(string name, string directory, bool allowCopies)
    {
        directory = LocalDocument.Local(directory);
        using var access = Acquire(directory, out var identity);
        var folder = new LocalFolder(name.Trim(), directory, identity, allowCopies);
        Validate([folder]);
        return folder;
    }

    internal static void Validate(IEnumerable<LocalFolder> folders)
    {
        var names = new HashSet<string>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in folders)
        {
            if (item == null || !Scope.RegistrationName(item.Name) || !names.Add(item.Key))
                throw new FormatException("Задайте папке уникальное короткое имя без пути.");
            if (item.Identity is not { Length: 48 } id || !id.All(char.IsAsciiHexDigit) || !ids.Add(id) ||
                string.IsNullOrEmpty(item.Directory) || !Path.IsPathFullyQualified(item.Directory) ||
                item.Directory.StartsWith('\\') || item.Directory.AsSpan(2).Contains(':') ||
                item.Directory.Any(char.IsControl) || Path.GetFullPath(item.Directory) != item.Directory)
                throw new FormatException("Выберите отдельную локальную папку.");
        }
    }

    // Keep the handle open without delete sharing for the full operation.
    internal SafeFileHandle Open()
    {
        var access = Acquire(LocalDocument.Local(Directory), out var id);
        if (id == Identity) return access;
        access.Dispose();
        throw new ToolProblem("По этому пути уже другая папка. Повторите поручение.");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FileId { public ulong Volume; public Guid Id; }

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileId id, uint size);

    static SafeFileHandle Acquire(string directory, out string identity)
    {
        const uint readAttributes = 0x80, openDirectory = 0x02000000, openReparsePoint = 0x00200000;
        const int fileIdInfo = 18;
        var file = CreateFileW(directory, readAttributes, FileShare.ReadWrite, 0,
            FileMode.Open, openDirectory | openReparsePoint, 0);
        try
        {
            if (file.IsInvalid ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
                !GetFileInformationByHandleEx(file, fileIdInfo, out var id, (uint)Marshal.SizeOf<FileId>()) || id.Id == Guid.Empty)
                throw new ToolProblem("Не удалось проверить локальную папку. Выберите другой каталог.");
            identity = $"{id.Volume:X16}{id.Id:N}";
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}
