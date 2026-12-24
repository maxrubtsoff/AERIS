using Aeris.Core;
using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // One approved survey. Inactive pages are never read. Keep the foreground
    // window, list of sources, user permissions and the input permit fixed.
    sealed class SourceReader(Desktop desk, Job job, SourceCatalog catalog, ReadSource[] sources, Permit permit)
    {
        readonly long monitor = desk.screenRevision;
        long revision = catalog.TabRevision;
        readonly int original = catalog.Browser?.SelectedIndex ?? -1;
        readonly BrowserWindow.Page? initial = catalog.Browser?.Current;
        BrowserWindow.Page? page = catalog.Browser?.Current;

        bool SameWindow()
        {
            var anchor = catalog.Anchor;
            return !desk.closed && desk.Active && !desk.moving && desk.screenRevision == monitor &&
                desk.Screen == catalog.Layout.Display && desk.Protection.Revision == catalog.Layout.Revision &&
                desk.Control.Valid(permit) && Native.GetForegroundWindow() == anchor.App.Handle &&
                WindowFrame.Read(anchor.App.Handle, desk.Screen) == anchor.Frame;
        }

        internal bool Current()
        {
            if (!SameWindow() || !sources.All(s => catalog.Available(desk, s))) return false;
            if (catalog.Browser is not { } browser)
                return catalog.Layout.Matches(desk.Workspace, catalog.Anchor, catalog.Anchor.Frame);
            return page != null && browser.IsVisible && browser.TabRevision == revision &&
                browser.Current == page && browser.AllowedPage(browser.SelectedIndex) == page &&
                desk.Workspace.Tabs.Get(browser.Handle) is { } app && app.Surface.Tab == page.Id &&
                desk.CanReadPage(app) && desk.Workspace.Allows(app, true, Tool.Integration);
        }

        async Task<AppWindow?> Show(int index, BrowserWindow.Page target)
        {
            if (catalog.Browser is not { } browser || !Current() || browser.AllowedPage(index) != target) return null;
            if (target == page) return desk.Workspace.Tabs.Get(browser.Handle);
            desk.Trace?.Invoke("source-switch");
            if (!Current() || browser.AllowedPage(index) != target) return null;
            var shown = await desk.RevealTab(job, browser, index, target, SameWindow);
            revision++;
            page = target;
            return shown != null && Current() ? shown : null;
        }

        async Task<string?> Labels(AppWindow window)
        {
            bool Allowed() => desk.Workspace.Allows(window) && desk.Workspace.Identify(window.Handle) == window;
            if (!Current() || !Allowed()) return null;
            var display = catalog.Layout.Display;
            desk.Trace?.Invoke("source-read");
            var state = await Read(job, () => desk.Control.Valid(permit) && Allowed()
                ? Inspection.Read(window, display, job.Cancellation) : null);
            if (state == null || !Current() || !Allowed() || state.Caption != Privacy.Clean(Native.Title(window.Handle)))
                return null;

            // Do not export the document value, the contents of an edit box,
            // link destinations or control help. Retain the visible order of data cells.
            var labels = new List<Caption>();
            foreach (var item in state.Elements)
            {
                if (item.Protected || item.Kind is not ("Text" or "HeaderItem" or "ListItem" or "DataItem" or
                    "StatusBar" or "Hyperlink") || Privacy.SensitiveField(item.Help)) continue;
                string label = ProtectedScreen.Clean(item.Label);
                if (label.Length == 0 || label == Privacy.Hidden) continue;
                labels.Add(new(label, item.Rect, item.Kind));
            }
            var lines = ScreenRow.Arrange(labels).Select(r => r.Text);
            string text = desk.HideLocalPaths(Privacy.Clean(string.Join("\n", lines)));
            return string.IsNullOrWhiteSpace(text) || text.Contains(Privacy.Hidden) ? null : text;
        }

        internal async Task<SourceNote[]?> Collect()
        {
            var notes = new List<SourceNote>();
            foreach (var source in sources)
            {
                job.Cancellation.ThrowIfCancellationRequested();
                if (!Current()) return null;
                var app = source.Window?.App ?? await Show(source.Index, source.Tab!);
                if (app == null) return null;
                if (await Labels(app) is not { } text) break;
                notes.Add(new(source.Id, text));
            }
            if (initial != null && initial != page && await Show(original, initial) == null) return null;
            return notes.Count == sources.Length && Current() ? [.. notes] : null;
        }
    }
}
