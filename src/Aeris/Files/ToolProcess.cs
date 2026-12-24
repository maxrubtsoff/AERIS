using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aeris.Files;

// The tool is owner-approved local software, not sandboxed code. No shell, model
// content, original filenames on the command line, or access to the speech pipe.
internal static class ToolProcess
{
    internal sealed record Receipt(bool Ok, string Digest, string Summary);

    // Keep the images open without write or delete sharing through process exit.
    // Include .NET's adjacent entry assembly, not just its apphost.
    sealed class Images : IDisposable
    {
        readonly List<FileStream> streams = [];

        internal async Task<string> Identify(string executable, CancellationToken ct)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var suffix in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
            {
                string path = suffix == ".exe" ? executable : Path.ChangeExtension(executable, suffix);
                if (suffix != ".exe" && !File.Exists(path)) continue;
                var stream = File.Open(LocalDocument.Local(path), FileMode.Open, FileAccess.Read, FileShare.Read);
                streams.Add(stream);
                if (suffix == ".exe")
                {
                    using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
                    if (pe.PEHeaders.IsDll || pe.PEHeaders.PEHeader?.Subsystem != Subsystem.WindowsCui)
                        throw new ToolProblem("Выберите консольный инструмент с файловым протоколом AERIS.");
                    stream.Position = 0;
                }
                hash.AppendData(Encoding.ASCII.GetBytes(suffix));
                hash.AppendData(await SHA256.HashDataAsync(stream, ct));
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }

        public void Dispose()
        {
            foreach (var stream in streams) stream.Dispose();
        }
    }

    internal static async Task<string> Fingerprint(string executable, CancellationToken ct)
    {
        using var images = new Images();
        return await images.Identify(executable, ct);
    }

    internal static async Task<Receipt> Run(FileTool tool, string directory, string phase, string copy,
        string? input, CancellationToken ct)
    {
        using var images = new Images();
        if (await images.Identify(tool.Executable, ct) != tool.Fingerprint)
            throw new ToolProblem("Программа изменилась после согласования.");
        var start = new ProcessStartInfo(tool.Executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        // Do not hand over ambient API credentials, application settings or startup hooks.
        start.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "windir", "SystemDrive", "ProgramData", "ProgramFiles",
            "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles", "CommonProgramFiles(x86)", "ComSpec",
            "USERPROFILE", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP", "PATH", "DOTNET_ROOT" })
            if (Environment.GetEnvironmentVariable(key) is { } value) start.Environment[key] = value;
        ct.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new ToolProblem("Инструмент не запустился.");
        try
        {
            var diagnostics = child.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            var command = JsonSerializer.Serialize(new { protocol = 1, phase, copy, input });
            await child.StandardInput.WriteLineAsync(command.AsMemory(), ct);
            child.StandardInput.Close();
            var buffer = new char[4097];
            int length = await child.StandardOutput.ReadBlockAsync(buffer, ct);
            if (length == buffer.Length) throw new ToolProblem("Слишком длинный ответ инструмента.");
            await child.WaitForExitAsync(ct);
            await diagnostics;
            ct.ThrowIfCancellationRequested();
            var result = JsonSerializer.Deserialize<Receipt>(new string(buffer, 0, length), new JsonSerializerOptions
            {
                AllowDuplicateProperties = false, RespectNullableAnnotations = true, MaxDepth = 2
            });
            if (child.ExitCode != 0 || result is not { Ok: true, Digest.Length: 64, Summary.Length: > 0 and <= 200 } ||
                result.Summary.Any(char.IsControl))
                throw new ToolProblem("Инструмент не подтвердил обработку копии. Оригинал сохранён.");
            return result;
        }
        finally
        {
            if (!child.HasExited)
            {
                try { child.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (child.HasExited) { }
                await child.WaitForExitAsync();
            }
        }
    }
}
