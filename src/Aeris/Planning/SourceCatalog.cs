using Aeris.Core;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // A window can be read in place only while its background policy allows
    // it. For inactive tabs even a document title is out of scope.
    sealed record ReadSource(string Id, string Label, ListedWindow? Window = null,
        int Index = -1, BrowserWindow.Page? Tab = null)
    {
        // A grant for one window must never disclose another window's title.
        internal SourceNote Offer(bool singleView) => new(Id,
            singleView && Window is { Active: false } ? "Фоновое окно" : Label);
        internal string Identity => Tab?.Id ?? Window!.App.Surface.Window;
    }

    sealed record SourceCatalog(WindowLayout Layout, ListedWindow Anchor, BrowserWindow? Browser,
        long TabRevision, ReadSource[] Entries)
    {
        internal static SourceCatalog? Open(Desktop desk, ListedWindow active)
        {
            var layout = WindowLayout.Read(desk.Workspace, desk.Screen, desk.Protection.Revision);
            if (layout.Entries.SingleOrDefault(w => w.Active) is not { } front ||
                front.App != active.App || front.Frame != active.Frame || front.Title != active.Title) return null;
            var browser = desk.Browsers.FirstOrDefault(b => b.Handle == front.App.Handle);
            var entries = new List<ReadSource>();
            if (browser != null && desk.CanReadPage(front.App) && desk.Workspace.Allows(front.App, true, Tool.Integration))
            {
                for (int i = 0; i < browser.Count; i++)
                {
                    if (browser.AllowedPage(i) is not { } page) continue;
                    entries.Add(new($"t{i + 1}", $"Вкладка {i + 1}" + (page == browser.Current ? " (активна)" : ""),
                        Index: i, Tab: page));
                }
            }
            foreach (var item in layout.Entries)
            {
                if (item.App.Surface.Browser || item.Frame.State == FrameState.Minimized || layout.Ambiguous(item) ||
                    !desk.Workspace.Allows(item.App) || !desk.Workspace.Allows(item.App, tool: Tool.Integration)) continue;
                string label = desk.HideLocalPaths(item.Label);
                if (string.IsNullOrWhiteSpace(label) || label.Contains(Privacy.Hidden)) continue;
                entries.Add(new(item.Number, $"Окно «{label}»" + (item.Active ? " (активно)" : ""), item));
            }
            return new(layout, front, browser, browser?.TabRevision ?? 0, [.. entries]);
        }

        internal bool Unchanged(Desktop desk) => desk.Current(Layout) &&
            (Browser == null || Browser.TabRevision == TabRevision) && Entries.All(s => Available(desk, s));

        internal bool Available(Desktop desk, ReadSource source)
        {
            if (source.Window is { } window)
                return desk.Workspace.Allows(window.App) && desk.Workspace.Allows(window.App, tool: Tool.Integration) &&
                    Layout.Matches(desk.Workspace, window, window.Frame);
            return source.Tab != null && Browser?.AllowedPage(source.Index) == source.Tab;
        }

        internal ReadSource[]? Choose(Plan plan)
        {
            if (plan.Steps is not [{ Action: ActionKind.Source, SourceIds: { Length: >= 2 } ids } step] ||
                !CanObserve(step)) return null;
            var available = Entries.ToDictionary(s => s.Id);
            var selection = new List<ReadSource>(ids.Length);
            foreach (var id in ids)
            {
                if (!available.Remove(id, out var source)) return null;
                selection.Add(source);
            }
            return [.. selection];
        }

        internal static bool CanObserve(Step step) =>
            step.Impact is { Risk: not Risk.High, Reversible: true, OthersAffected: false };

        internal Operation Proposal(ReadSource[] chosen, string goal)
        {
            var identity = string.Join("/", chosen.Select(s => s.Identity));
            var list = string.Join("\n", chosen.Select(s => $"{s.Id} · {s.Label}"));
            string tabs = chosen.Any(s => s.Tab != null)
                ? "\nПерейду по вкладкам для чтения и повторной проверки. Вернусь к исходной, если доступ сохранится." : "";
            return new(Anchor.App.Surface, Effect.Observe, identity, $"{Layout.Revision}/{TabRevision}",
                $"Источников для сверки — {chosen.Length}",
                $"Поручение\n{Short(goal, 400)}\n{list}\nПередам модели доступные подписи из этих источников.{tabs}",
                "", new(Risk.Significant, true, true, false, "Чтение и передача подписей модели."));
        }
    }
}
