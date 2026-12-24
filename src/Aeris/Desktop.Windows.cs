using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    static string AppName(string name) => Commands.Normalize(name) switch
    {
        "браузер" or "browser" => TabRegistry.Browser,
        "документ" or "черновик" or "draft" => "aerisnotes",
        _ => Surface.ProcessKey(name)
    };

    const string WindowUnclear = "Не нашёл единственное доступное окно приложения на этом экране. Уточните окно.";

    AppWindow? FindWindow(string? app)
    {
        Track();
        if (app == null) return Workspace.Identify(target);
        var name = AppName(app);
        var open = Workspace.Applications(includeMinimized: true).Where(w => Protection.Allows(w.Surface)).ToArray();
        // First match by process name (must be unique).
        var byApp = open.Where(w => w.Surface.App == name).Take(2).ToArray();
        if (byApp.Length == 1) return byApp[0];
        if (byApp.Length > 1) return null;
        // Fallback: unique match by visible window title (supports localized app names and document titles).
        var query = Commands.Normalize(app);
        if (query.Length < 2) return null;
        var terms = Conversation.Terms(app);
        var byTitle = open.Where(w =>
        {
            var title = Privacy.Clean(Native.Title(w.Handle));
            if (title.Length == 0 || title.Contains(Privacy.Hidden)) return false;
            var norm = Commands.Normalize(title);
            return norm.Contains(query, StringComparison.Ordinal) ||
                terms.Count > 0 && terms.IsSubsetOf(Conversation.Terms(title));
        }).Take(2).ToArray();
        if (byTitle is [var only]) return only;
        if (byTitle.Length > 1 || terms.Count == 0) return null;
        // Second fallback: strictly unique highest token overlap against visible allowed titles and app names.
        AppWindow? best = null;
        int bestScore = 0;
        bool tie = false;
        foreach (var w in open)
        {
            var title = Privacy.Clean(Native.Title(w.Handle));
            if (title.Length == 0 || title.Contains(Privacy.Hidden)) continue;
            var candidate = Conversation.Terms(title + " " + w.Surface.App);
            int score = terms.Count(t => candidate.Contains(t));
            if (score == 0) continue;
            if (score > bestScore) { bestScore = score; best = w; tie = false; }
            else if (score == bestScore) tie = true;
        }
        return !tie && bestScore > 0 ? best : null;
    }

    string[] OpenWindowSummaries(nint exclude = 0) =>
        Workspace.Applications(includeMinimized: true)
            .Where(w => w.Handle != exclude && Protection.Allows(w.Surface))
            .Select(w => (w.Surface.App, Title: Privacy.Clean(Native.Title(w.Handle))))
            .Where(x => x.Title.Length > 0 && !x.Title.Contains(Privacy.Hidden))
            .Select(x => $"{x.App} · {(x.Title.Length <= 70 ? x.Title : x.Title[..70] + "…")}")
            .Distinct(StringComparer.Ordinal)
            .Take(6)
            .ToArray();

    // Move only a unique, newly created main window owned by the launch.
    // No image, title or accessibility content is read across displays.
    void PlaceNewWindow(Permit pass, Display display, IEnumerable<nint> candidates, Func<AppWindow, bool> fresh)
    {
        if (Screen != display || !Control.Valid(pass)) return;
        var added = candidates.Where(h => Native.IsWindowVisible(h) && !Native.IsIconic(h) &&
            Native.MainWindow(h, out _)).Select(Workspace.Identify).OfType<AppWindow>()
            .Where(fresh).Take(2).ToArray();
        if (added is not [var item] || !Protection.Allows(item.Surface)) return;
        var handle = item.Handle;
        if (Accessible.OnDisplay(handle, display) || !Native.GetWindowRect(handle, out var rect)) return;
        var work = display.Work;
        Control.Commit(pass, () =>
        {
            if (Workspace.Identify(handle) == item && fresh(item))
                Native.SetWindowPos(handle, 0, work.Left, work.Top, Math.Min(work.Width, rect.Width),
                    Math.Min(work.Height, rect.Height), 0x14);
        });
    }

    bool DirectedWindow(AppWindow window, out nint anchor)
    {
        anchor = window.Handle;
        if (Workspace.Directed(window, anchor, true))
        {
            Trace?.Invoke("background-window");
            return true;
        }
        anchor = 0;
        return false;
    }

    async Task<Permit?> Foreground(Job job, AppWindow window, Func<bool>? beforeActivation = null)
    {
        if (!Workspace.Visible(window)) return null;
        long screen = screenRevision, rules = Protection.Revision;
        bool Current() => screen == screenRevision && rules == Protection.Revision &&
            Workspace.Visible(window) && Workspace.Identify(window.Handle) == window;
        var pointer = Native.Cursor();
        bool Moved()
        {
            var before = pointer;
            pointer = Native.Cursor();
            return before != pointer;
        }
        if (Native.GetForegroundWindow() != window.Handle) Control.NeedForeground(job);
        var permit = await Control.WaitAsync(job, waiting: Waiting, pointerMoved: Moved);
        if (!Control.Valid(permit) || !Current()) return null;
        Panel.Choices.Children.Clear();
        Panel.Hide();
        if (Native.GetForegroundWindow() != window.Handle)
        {
            bool Allowed() => Control.Valid(permit) && Current();
            bool CanActivate() => Allowed() && beforeActivation?.Invoke() != false;
            long activity = InputEpoch;
            if (!CanActivate()) return null;
            Native.SetForegroundWindow(window.Handle);
            if (Native.GetForegroundWindow() != window.Handle && Options.Tools.Contains(Tool.Automation) && CanActivate())
            {
                Trace?.Invoke("focus-uia");
                await Read(job, () => Accessible.RequestFocus(window.Handle, CanActivate));
            }
            if (!Allowed())
            {
                // Activation can coincide with untagged input. Never ignore that
                // input or request focus twice. Reacquire control only if the
                // requested window is already active and still permitted.
                if (activity == InputEpoch || Native.GetForegroundWindow() != window.Handle || !Current()) return null;
                Trace?.Invoke("focus-interrupted");
                permit = await Control.WaitAsync(job, waiting: Waiting, pointerMoved: Moved);
                if (!Allowed() || Native.GetForegroundWindow() != window.Handle) return null;
            }
            if (Native.GetForegroundWindow() != window.Handle)
            {
                // Windows may complete a focus request asynchronously. A locked
                // foreground must never leave the voice task waiting for a click.
                for (int i = 0; i < 10 && CanActivate() && Native.GetForegroundWindow() != window.Handle; i++)
                    await Task.Delay(30, job.Cancellation);
                if (Native.GetForegroundWindow() != window.Handle) return null;
            }
            Track();
            if (Native.GetForegroundWindow() == window.Handle) Trace?.Invoke("foreground");
        }
        return Control.Valid(permit) && Current() && Native.GetForegroundWindow() == window.Handle ?
            permit : null;
    }

    async Task<Report> FocusApp(Job job, string app)
    {
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
        var window = FindWindow(app);
        if (window == null)
        {
            var list = OpenWindowSummaries();
            var hint = list.Length == 0 ? WindowUnclear : WindowUnclear + " Доступные окна: " + string.Join("; ", list);
            return Report.NotStarted(HideLocalPaths(hint)) with { Speak = true };
        }
        if (Native.GetForegroundWindow() == window.Handle)
            return Report.Already("Уже выполнено. Нужное окно активно.") with { Destination = window };
        if (await Foreground(job, window) == null) return new(Changed, true);
        return Report.Confirmed($"Проверено. Активно приложение {window.Surface.App}.") with { Destination = window };
    }
}
