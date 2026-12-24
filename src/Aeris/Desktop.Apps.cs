using System.Diagnostics;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal string? FixtureExecutable { get; set; }
    internal event Action<int>? FixtureStarted;

    Task<RegisteredApp[]>? installed;
    internal RegisteredApp[] FixturePrograms { get; set; } = [];

    static Surface LaunchSurface(RegisteredApp app) => WebHandlers.Current.Describe(app.ProcessName, "launch");

    bool IsInstalled(RegisteredApp app) => isolated ? FixturePrograms.Contains(app) :
        installed is { IsCompletedSuccessfully: true } && installed.Result.Contains(app);

    async Task<Report> DefaultBrowser(Job job, Consequence? forecast = null, bool newWindow = false)
    {
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
        const string missing = "Не удалось определить доступный браузер по умолчанию. Назовите программу.";
        if (isolated) return new(missing, true);
        var screen = screenRevision;
        var rules = Protection.Revision;
        var path = await Task.Run(WebHandlers.DefaultBrowserPath, job.Cancellation);
        if (path == null) return new(missing, true);
        var catalog = await (installed ??= Task.Run(InstalledPrograms.Read)).WaitAsync(job.Cancellation);
        var browser = catalog.FirstOrDefault(app => string.Equals(path, app.Executable, StringComparison.OrdinalIgnoreCase));
        if (browser == null || !LaunchSurface(browser).Browser) return new(missing, true);
        if (screen != screenRevision || rules != Protection.Revision) return new(Changed, true);
        return await OpenRegistered(job, browser, forecast, discovered: true, defaultBrowser: true, newWindow: newWindow);
    }

    async Task<Report?> NamedProgram(Job job, string name, Consequence forecast, bool newWindow, bool freshBrowser)
    {
        var registered = Options.Programs.FirstOrDefault(a => a.Key == name);
        if (registered != null) return await OpenRegistered(job, registered, forecast, newWindow: newWindow, freshBrowser: freshBrowser);
        if (!Options.Tools.Contains(Tool.Integration)) return null;

        var screen = screenRevision;
        var rules = Protection.Revision;
        var catalog = isolated ? FixturePrograms :
            await (installed ??= Task.Run(InstalledPrograms.Read)).WaitAsync(job.Cancellation);
        if (screen != screenRevision || rules != Protection.Revision) return new(Changed, true);
        var (app, match) = InstalledPrograms.Find(catalog, name);
        if (match == NameMatch.None) return await OpenShellFolder(job, name, forecast);
        if (app == null) return Unrestricted ? null : new("Подходят несколько программ. Уточните полное название.", true);
        // The model already chose Open. Find returns an app only for a unique
        // highest-ranked registration, including aliases of the same executable.
        return await OpenRegistered(job, app, forecast, discovered: true, newWindow: newWindow, freshBrowser: freshBrowser);
    }

    async Task<Report> OpenRegistered(Job job, RegisteredApp app, Consequence? forecast = null,
        bool confirmChoice = false, bool discovered = false, bool defaultBrowser = false, bool newWindow = false, bool freshBrowser = false)
    {
        var scope = LaunchSurface(app);
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
        if (!Protection.Allows(scope) || isolated && app.Executable != FixtureExecutable) return new(Excluded, true);
        var display = Screen;
        var revision = Protection.Revision;
        var pass = await Control.WaitAsync(job, waiting: Waiting);
        bool Allowed() => Control.Valid(pass) && display == Screen && revision == Protection.Revision &&
            LaunchSurface(app) == scope && Protection.Allows(scope) && Options.Tools.Contains(Tool.Integration) &&
            (discovered ? IsInstalled(app) : Options.Programs.Contains(app));
        if (!Allowed()) return new(Changed, true);
        bool SameAssociation() => !defaultBrowser ||
            string.Equals(WebHandlers.DefaultBrowserPath(), app.Executable, StringComparison.OrdinalIgnoreCase);
        if (!SameAssociation()) return new(Changed, true);
        bool requireReview = !Unrestricted && (confirmChoice || forecast is { LowRiskEstimate: false });
        var candidates = Workspace.Applications(includeMinimized: true).Where(app.Owns).ToArray();
        var existing = candidates.FirstOrDefault(w => w.Handle == Native.GetForegroundWindow());
        // Open a fresh browsing surface for a standalone launch. A different
        // profile's existing window is not evidence that the request is done.
        if (freshBrowser && WebHandlers.Current.Contains(app.ProcessName)) newWindow = true;
        if (newWindow && existing != null && !requireReview && NativeBrowser(existing))
            return await NewBrowserWindow(job, app, existing, pass);
        if (!newWindow && existing != null) return Report.Already($"Уже выполнено. Активно приложение «{app.Name}».") with { Destination = existing };
        if (!newWindow && !Unrestricted && candidates.Length > 1) return new("Есть несколько окон. Какое открыть?", true);

        if (!newWindow && (candidates.Length == 1 || Unrestricted && candidates.Length > 1))
        {
            var current = candidates[0];
            bool minimized = Native.IsIconic(current.Handle);
            if (requireReview)
            {
                var focus = new Operation(current.Surface, Effect.Open, app.Key, current.Handle.ToString(),
                    app.Name, app.Purpose, "Переход к окну", forecast);
                var consent = Review.Groups(job, [focus]).Single();
                if (!await Ask(job, consent, $"Перейти в окно «{app.Name}» для этого поручения?")) return Report.Cancelled with { Speak = true };
                pass = await Control.WaitAsync(job, waiting: Waiting);
                if (!consent.Consume(job, focus)) return new(Changed, true);
            }
            if (!Allowed() || !SameAssociation() || !app.Owns(current) || Workspace.Identify(current.Handle) != current ||
                !Workspace.Visible(current, minimized) || minimized != Native.IsIconic(current.Handle)) return new(Changed, true);
            if (minimized)
            {
                if (!Allowed() || !Native.ShowWindowAsync(current.Handle, 9)) return new(Changed, true);
                long end = Environment.TickCount64 + 1500;
                while (Allowed() && Native.IsIconic(current.Handle) && Environment.TickCount64 < end)
                    await Task.Delay(30, job.Cancellation);
                if (!Allowed() || !app.Owns(current)) return new(Changed, true);
            }
            if (DirectedWindow(current, out var anchor))
                return Report.Already($"Окно «{app.Name}» открыто.") with { Destination = current, Anchor = anchor };
            return await Foreground(job, current) != null && display == Screen && app.Owns(current)
                ? Report.Confirmed($"Проверено. Активно приложение «{app.Name}».") with { Destination = current }
                : new(Changed, true);
        }

        // A running process is not an available window. Launch a verified
        // registration once. A broker may hand the new HWND to an older PID.
        bool running = app.Running();
        if (isolated && running) return Report.NotStarted("Тестовый процесс уже запущен.");
        try
        {
            var activation = app.AppId == null ? null :
                await Task.Run(() => InstalledPrograms.Activation(app, job.Cancellation), job.Cancellation);
            if (app.AppId != null && activation == null)
                return new("Регистрация программы изменилась. Не удалось сверить её с меню «Пуск».");
            string hash = await app.Fingerprint(job.Cancellation);
            if (!Allowed()) return new(Changed, true);
            string title = confirmChoice && app.Purpose.Length > 0 ? $"{app.Name} — {app.Purpose}" : app.Name;
            var operation = new Operation(scope, Effect.Open, app.Key, hash, title,
                $"{app.Executable}\nSHA-256 {hash[..12]}…", "Запуск программы", forecast);
            var review = requireReview ? Review.Groups(job, [operation]).Single() : null;
            Trace?.Invoke("launch-ready");
            job.Cancellation.ThrowIfCancellationRequested();
            if (review != null && !await Ask(job, review, $"Запустить «{app.Name}» без параметров? Программа может восстановить прошлые окна."))
                return Report.Cancelled with { Speak = true };
            pass = await Control.WaitAsync(job, waiting: Waiting);
            if (!Allowed()) return new(Changed, true);
            var prior = Workspace.WindowHandles();
            int pid;
            long attempt;
            using (var guard = new FileStream(app.Executable, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (await app.Fingerprint(job.Cancellation) != hash)
                    return new("Программа изменилась перед запуском. Запуск отменён.", true);
                if (!Allowed() || !SameAssociation() || app.Running() != running || review?.Consume(job, operation) == false || !Allowed()) return new(Changed, true);
                if (Control.StartAttempt(pass, scope, app.Key) is not { } startedAttempt)
                    return Report.Unknown;
                attempt = startedAttempt;
                VoiceTrace.Dispatch(job);
                if (activation != null)
                {
                    if (!await activation.LaunchAsync().AsTask(job.Cancellation)) return Report.Unknown;
                    pid = 0; // Activation is brokered. Verify the resulting process by its registered image.
                }
                else
                {
                    using var process = Process.Start(new ProcessStartInfo(app.Executable)
                    {
                        UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(app.Executable)!
                    });
                    if (process == null) return new("Не удалось запустить программу.", true);
                    pid = process.Id;
                    if (isolated) FixtureStarted?.Invoke(pid);
                }
            }
            Trace?.Invoke("launch");
            long started = Environment.TickCount64;
            while (true)
            {
                job.Cancellation.ThrowIfCancellationRequested();
                if (!Control.Valid(pass)) pass = await Control.WaitAsync(job, waiting: Waiting);
                if (!Allowed()) return new("Запуск уже передан. Рабочий экран изменился.", true);
                bool Fresh(AppWindow w) => !prior.Contains(w.Handle) && (running || pid == 0 || w.Pid == pid) && app.Owns(w);
                PlaceNewWindow(pass, display, Workspace.WindowHandles().Except(prior), Fresh);
                var windows = Workspace.Applications().Where(Fresh).ToArray();
                var opened = windows.FirstOrDefault(x => x.Handle == Native.GetForegroundWindow()) ??
                    (windows.Length == 1 ? windows[0] : null);
                if (opened != null && (DirectedWindow(opened, out var anchor) || await Foreground(job, opened) != null) &&
                    app.Owns(opened) && Screen == display && Workspace.Identify(opened.Handle) == opened)
                {
                    Track();
                    if (anchor != 0 ? Workspace.Directed(opened, anchor, true) : target == opened.Handle)
                    {
                        job.Work.Settle(attempt, confirmed: true);
                        return Report.Confirmed($"Проверено. Открыта программа «{app.Name}».") with { Destination = opened, Anchor = anchor };
                    }
                }
                if (Environment.TickCount64 - started > 12000 || pid != 0 && !app.Running())
                    return new("Запуск передан. Не вижу доступного окна на этом мониторе. Повторять запуск не буду.", true);
                await Task.Delay(130, job.Cancellation);
            }
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or FormatException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException or System.Xml.XmlException)
        {
            return new("Не удалось проверить программу по её регистрации в Windows.", true);
        }
    }
}
