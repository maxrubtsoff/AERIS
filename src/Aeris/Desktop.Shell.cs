using System.Runtime.InteropServices;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal bool FixtureShell { get; set; }

    async Task<Report?> OpenShellFolder(Job job, string key, Consequence impact)
    {
        if (!impact.LowRiskEstimate || isolated && !FixtureShell) return null;
        var display = Screen;
        var revision = Protection.Revision;
        int pid = ShellFolder.Owner;
        if (pid <= 0) return null;
        using var process = System.Diagnostics.Process.GetProcessById(pid);
        var scope = WebHandlers.Current.Describe(process.ProcessName.ToLowerInvariant(), "launch");
        if (!Protection.Allows(scope)) return new(Excluded);
        try
        {
            var entry = await Task.Run(() => ShellFolder.Resolve(key), job.Cancellation);
            if (entry == null) return null;
            var pass = await Control.WaitAsync(job, waiting: Waiting);
            bool Valid() => Control.Valid(pass) && display == Screen && revision == Protection.Revision &&
                Options.Tools.Contains(Tool.Integration) && Protection.Allows(scope) && ShellFolder.Owner == pid;
            var prior = ShellFolder.OpenWindows();
            if (!Valid() || Control.StartAttempt(pass, scope, key) is not { } attempt) return new(Changed);
            VoiceTrace.Dispatch(job);
            if (!entry.Open()) return Report.Unknown;
            Trace?.Invoke("shell-open");
            long end = Environment.TickCount64 + 6000;
            while (Valid() && Environment.TickCount64 < end)
            {
                await Task.Delay(120, job.Cancellation);
                if (ShellFolder.OpenWindows().Except(prior).ToArray() is not [var handle] ||
                    Workspace.Identify(handle) is not { } opened || opened.Pid != pid || !Valid()) continue;
                PlaceNewWindow(pass, display, [handle], w => w == opened);
                if (!Workspace.Visible(opened)) continue;
                if (!DirectedWindow(opened, out var anchor) && Native.GetForegroundWindow() != handle) continue;
                Track();
                job.Work.Settle(attempt, confirmed: true);
                return Report.Confirmed($"Открыто окно «{entry.Name}».") with { Destination = opened, Anchor = anchor };
            }
            return Report.Unknown;
        }
        catch (Exception ex) when (ex is COMException or System.ComponentModel.Win32Exception or
            UnauthorizedAccessException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return new("Не удалось проверить запуск через оболочку Windows.");
        }
    }
}
