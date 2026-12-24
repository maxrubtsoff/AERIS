using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Files;

internal sealed record CopyDocument(FileState Source, string Destination)
{
    internal static async Task<CopyDocument> Prepare(FileInfo file, LocalFolder output, CancellationToken token)
    {
        if (!output.AllowCopies) throw new ToolProblem("Эта папка не разрешена для новых копий.");
        string destination = Path.Combine(output.Directory, file.Name);
        if (Path.Exists(destination)) throw new ToolProblem("В папке уже есть такое имя. Замены не было.");
        var state = await LocalDocument.Inspect(file.FullName, token, requireContent: false);
        if (file.Length != state.Bytes || file.LastWriteTimeUtc != state.Written)
            throw new ToolProblem("Файл изменился при проверке. Повторите выбор.");
        return new(state, destination);
    }

    internal Operation Proposal(Surface surface, Consequence risk) => new(surface, Effect.CopyFile, Source.Path,
        Source.Digest, "Создание копии", $"Источник\n{Source.Preview}\nНовый файл\n{Destination}", "", risk);

    // Keep streams such as the Windows download zone. Never follow a link at
    // the destination or replace a file that appeared during the review.
    delegate uint CopyProgress(long size, long transferred, long streamSize, long streamTransferred,
        uint index, uint reason, nint source, nint target, nint data);

    [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern bool CopyFileExW(string source, string destination, CopyProgress progress, nint data, nint cancel, uint flags);

    internal async Task<bool> Copy(Func<bool> valid, CancellationToken token)
    {
        const uint failIfExists = 1, copySymlink = 0x800;
        const uint proceed = 0, cancel = 1;
        token.ThrowIfCancellationRequested();
        if (!valid()) return false;
        if (!CopyFileExW(Source.Path, Destination, (_, _, _, _, _, _, _, _, _) =>
            !token.IsCancellationRequested && valid() ? proceed : cancel, 0, 0, failIfExists | copySymlink))
        {
            if (Marshal.GetLastWin32Error() is 80 or 183)
                throw new ToolProblem("В папке уже есть такое имя. Замены не было.");
            return false;
        }
        token.ThrowIfCancellationRequested();
        return valid() && (await LocalDocument.Inspect(Destination, token, requireContent: false)).Digest == Source.Digest;
    }
}
