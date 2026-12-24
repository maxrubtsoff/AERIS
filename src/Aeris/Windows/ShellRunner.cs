using System.Diagnostics;
using System.Text;
using Aeris.Core;

namespace Aeris.Windows;

internal sealed record ShellResult(int ExitCode, string Output, bool TimedOut);

internal static class ShellRunner
{
    const int MaxOutputChars = 14_000;

    internal static async Task<ShellResult> RunAsync(string command, int timeoutSeconds, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(command))
            return new(-1, "Пустая команда.", false);

        int seconds = Math.Clamp(timeoutSeconds <= 0 ? 25 : timeoutSeconds, 1, 120);
        string script = "$ProgressPreference = 'SilentlyContinue'\n" +
            "[Console]::InputEncoding = [Console]::OutputEncoding = $OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n" + command;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}",
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONIOENCODING"] = "utf-8";

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                return new(-1, "Не удалось запустить PowerShell.", false);
        }
        catch (Exception ex)
        {
            return new(-1, $"Ошибка запуска PowerShell: {ex.Message}", false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var killReg = timeoutCts.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
        });

        var stdoutTask = ReadBoundedAsync(process.StandardOutput, MaxOutputChars, timeoutCts.Token);
        var stderrTask = ReadBoundedAsync(process.StandardError, MaxOutputChars / 2, timeoutCts.Token);

        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch { }
        }

        ct.ThrowIfCancellationRequested();

        string stdout = "", stderr = "";
        try { stdout = await stdoutTask.ConfigureAwait(false); } catch { }
        try { stderr = await stderrTask.ConfigureAwait(false); } catch { }

        int exitCode = timedOut ? -1 : (process.HasExited ? process.ExitCode : -1);
        var sb = new StringBuilder();
        if (timedOut) sb.AppendLine($"[таймаут после {seconds} с]");
        if (stdout.Length > 0) sb.AppendLine(stdout.TrimEnd());
        if (stderr.Length > 0)
        {
            if (sb.Length > 0) sb.AppendLine("--- stderr ---");
            sb.AppendLine(stderr.TrimEnd());
        }
        if (sb.Length == 0) sb.Append($"(нет вывода, exit={exitCode})");
        var cleaned = Privacy.CleanPreservingUrls(sb.ToString());
        if (cleaned.Length > MaxOutputChars) cleaned = cleaned[..MaxOutputChars] + "\n...[обрезано]";
        return new(exitCode, cleaned, timedOut);
    }

    static async Task<string> ReadBoundedAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[2048];
        while (true)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
            if (read == 0) break;
            if (sb.Length < maxChars)
            {
                int take = Math.Min(read, maxChars - sb.Length);
                sb.Append(buffer, 0, take);
            }
        }
        return sb.ToString();
    }
}
