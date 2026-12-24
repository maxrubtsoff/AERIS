using Aeris.Core;

namespace Aeris.Windows;

internal sealed record ListedWindow(string Number, AppWindow App, WindowFrame Frame, string Title, bool Active)
{
    internal string Label => Title.Length == 0 ? App.Surface.App : Title;
    internal string Describe(Box work)
    {
        var box = Frame.Visible;
        string location = Frame.State == FrameState.Minimized ? "" :
            $" x={box.Left - work.Left}, y={box.Top - work.Top}, {box.Width}×{box.Height}";
        return $"{Number} {App.Surface.App} {(Active ? "active " : "")}{Frame.State}{location} {Title}".TrimEnd();
    }
}

internal sealed record WindowLayout(Display Display, long Revision, ListedWindow[] Entries)
{
    internal static WindowLayout Read(Workspace workspace, Display screen, long revision)
    {
        var items = new List<ListedWindow>();
        foreach (var app in workspace.Applications(includeMinimized: true))
        {
            if (WindowFrame.Read(app.Handle, screen) is not { } frame ||
                Privacy.Clean(app.Surface.App) != app.Surface.App ||
                !workspace.Visible(app, includeMinimized: true)) continue;
            // A foreground-only background window can be routed by process and
            // placement. Neither its title nor its contents are inspected.
            string title = Caption(workspace, app);
            items.Add(new($"w{items.Count + 1}", app, frame, title, Native.GetForegroundWindow() == app.Handle));
        }
        return new(screen, revision, items.ToArray());
    }

    internal static string Caption(Workspace workspace, AppWindow app)
    {
        if (!workspace.Allows(app, tool: Tool.Integration)) return "";
        string title = Privacy.Clean(Native.Title(app.Handle));
        if (title.Contains(Privacy.Hidden) || title.Any(char.IsControl) || title.Length > 160) return "";
        return title;
    }

    internal string Describe() =>
        $"Рабочая область {Display.Work.Width}×{Display.Work.Height}. Порядок от переднего к заднему.\n" +
        string.Join("\n", Entries.Select(w => w.Describe(Display.Work)));

    internal ListedWindow? Find(string? number) => Entries.FirstOrDefault(e => e.Number == number);

    internal bool Ambiguous(ListedWindow item) => Entries.Any(w => w != item &&
        w.App.Surface.App == item.App.Surface.App && (w.Title.Length == 0 || item.Title.Length == 0 ||
            Commands.Normalize(w.Title) == Commands.Normalize(item.Title)));

    internal bool Matches(Workspace workspace, ListedWindow item, WindowFrame expected)
    {
        var app = item.App;
        return workspace.Visible(app, includeMinimized: true) && workspace.Identify(app.Handle) == app &&
            WindowFrame.Read(app.Handle, Display) == expected &&
            (item.Title.Length == 0 || expected.State == FrameState.Minimized ||
             !workspace.Allows(app, tool: Tool.Integration) || Caption(workspace, app) == item.Title);
    }
}
