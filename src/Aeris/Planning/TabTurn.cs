using Aeris.Core;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    async Task<AppWindow?> RevealTab(Job job, BrowserWindow browser, int index, BrowserWindow.Page target,
        Func<bool> sameWindow)
    {
        long version = browser.TabRevision + 1;
        browser.Select(target);
        bool StillSelected() => sameWindow() && browser.TabRevision == version && browser.Current == target &&
            browser.SelectedIndex == index && browser.AllowedPage(index) == target;
        long deadline = Environment.TickCount64 + 2000;
        while (StillSelected() && !browser.Ready && Environment.TickCount64 < deadline)
            await Task.Delay(20, job.Cancellation);
        if (!StillSelected() || Workspace.Tabs.Get(browser.Handle) is not { } current ||
            current.Surface.Tab != target.Id || !CanReadPage(current) ||
            current.PageBounds is not { Area: > 0 } area || !Screen.Bounds.Covers(area)) return null;
        return current;
    }

    sealed partial class AgentRun
    {
        sealed record TabSet(BrowserWindow Host, AppWindow Source, long Revision);

        TabSet? CurrentTabs(AppWindow? window)
        {
            if (window?.Surface.Tab == null || preparedSelection != null ||
                !desk.CanReadPage(window) || !desk.Workspace.Allows(window, true, Tool.Integration)) return null;
            var browser = desk.Browsers.FirstOrDefault(b => b.Handle == window.Handle);
            return browser?.Current?.Id == window.Surface.Tab && browser.SelectedIndex >= 0
                ? new(browser, window, browser.TabRevision) : null;
        }

        async Task<Report?> TabTurn(Step step, TabSet tabs, View view, Permit permit)
        {
            var browser = tabs.Host;
            bool SameWindow() => !desk.closed && desk.Active && !desk.moving && desk.Screen == view.Screen &&
                desk.Protection.Revision == view.Rules && desk.screenRevision == location && browser.IsVisible &&
                desk.Control.Valid(permit) && Native.GetForegroundWindow() == browser.Handle;
            bool Current() => SameWindow() && browser.TabRevision == tabs.Revision && desk.Matches(view) &&
                desk.Workspace.Allows(tabs.Source, true, Tool.Integration) && browser.Current?.Id == tabs.Source.Surface.Tab;
            if (!Current()) return new(Changed, true);
            int from = browser.SelectedIndex;
            if (TabPosition.Resolve(step.Target, from, browser.Count) is not { } index ||
                browser.AllowedPage(index) is not { } target)
                return new("Вкладка недоступна. Уточните её номер или выберите другую.", true);
            if (!progress.TryStart(step, tabs.Source.Surface.Tab!))
                return new("Мы уже возвращались к этой вкладке. Где остановиться?", true);

            var selected = tabs.Source;
            Report result;
            if (from == index) result = Report.Already($"Вкладка {index + 1} уже активна.");
            else
            {
                var operation = new Operation(tabs.Source.Surface, Effect.Select, target.Id,
                    $"{tabs.Revision}/{tabs.Source.Version}", $"Вкладка {index + 1}",
                    $"Перейти с вкладки {from + 1} на вкладку {index + 1}", "", step.Impact);
                if (RiskPolicy.Review(operation).RequiresConsent)
                {
                    var review = Review.Groups(job, [operation]).Single();
                    if (!await desk.Ask(job, review, "Переключить вкладку?")) return Report.Cancelled;
                    permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                    if (!Current() || !review.Consume(job, operation)) return new(Changed, true);
                }

                desk.Trace?.Invoke("tab-select");
                if (!Current() || browser.AllowedPage(index) != target) return new(Changed, true);
                if (await desk.RevealTab(job, browser, index, target, SameWindow) is not { } current) return Report.Unknown;
                selected = current;
                desk.Trace?.Invoke("tab-selected");
                result = Report.Confirmed($"Проверено. Активна вкладка {index + 1}.");
            }

            return FinishTool(step, result with { Destination = selected });
        }
    }
}
