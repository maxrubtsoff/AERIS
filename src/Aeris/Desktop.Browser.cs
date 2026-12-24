using System.Text.RegularExpressions;
using Aeris.Core;
using Aeris.UI;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;

namespace Aeris;

internal sealed partial class Desktop
{
    internal string DataDirectory => file.Root;
    internal Action<CoreWebView2>? BrowserFixture { get; set; }
    internal List<BrowserWindow> Browsers { get; } = [];

    internal void PrepareBrowser(CoreWebView2 web)
    {
        if (isolated) (BrowserFixture ?? throw new InvalidOperationException())(web);
    }

    internal BrowserWindow CreateBrowser()
    {
        if (isolated && BrowserFixture == null) throw new InvalidOperationException();
        var browser = new BrowserWindow(this);
        Browsers.Add(browser);
        browser.Closed += (_, _) => Browsers.Remove(browser);
        var work = Screen.Work;
        int w = Math.Min((int)(1080 * Screen.Scale), work.Width - 40);
        int h = Math.Min((int)(740 * Screen.Scale), work.Height - 40);
        browser.Left = work.Center.X / Screen.Scale - browser.Width / 2;
        browser.Top = work.Center.Y / Screen.Scale - browser.Height / 2;
        browser.Show();
        Native.SetWindowPos(browser.Handle, 0, work.Center.X - w / 2, work.Center.Y - h / 2, w, h, 0x10);
        return browser;
    }

    sealed record Destination(Uri Address, string? Search = null, int? Speech = null)
    {
        internal bool IsVisit => Search == null;
        internal string Question => IsVisit ? "Открыть ссылку в новой вкладке?" : "Отправить поисковый запрос?";
        internal string Title => IsVisit ? "Переход по вашей ссылке" : $"Поиск через {Address.IdnHost}";
        internal string Details => IsVisit ? Address.AbsoluteUri : $"{Address.GetLeftPart(UriPartial.Path)}\n{Search}";
        internal bool Verified(Uri? actual) => IsVisit ? actual?.AbsoluteUri == Address.AbsoluteUri :
            WebSearch.Verified(Address, actual);
    }

    async Task<Report> SearchBrowser(Job job, string query, string service, Consequence? forecast, int? generation)
    {
        string configured = service == "images" ? Options.Search.Images : Options.Search.General;
        if (service is not ("browser" or "images") && configured.Length > 0)
            return new("Предложенный адрес отличается от выбранной службы поиска. Запрос не отправлен.", true);
        var address = WebSearch.Address(service is "browser" or "images" ? configured : service, query);
        if (address == null) return new("Проверьте поисковый адрес и текст запроса. Запрос не отправлен.", true);
        return await Browser(job, forecast: forecast, destination: new(address, query, generation));
    }

    async Task<Report> Browser(Job job, bool newTab = false,
        Consequence? forecast = null, Destination? destination = null)
    {
        var ct = job.Cancellation;
        if (!Options.Tools.Contains(Tool.Integration) || isolated && BrowserFixture == null) return new(NoTools);
        var settings = Options.Search;
        var permit = await Control.WaitAsync(job, waiting: Waiting);
        var display = Screen;
        var available = Browsers.Where(b => Accessible.OnDisplay(b.Handle, display)).ToArray();
        var browser = available.FirstOrDefault(b => b.Handle == target) ?? available.FirstOrDefault();
        var surface = new Surface(TabRegistry.Browser, "new", destination?.Address.IdnHost ?? "blank.invalid",
            Guid.NewGuid().ToString("N"), true);
        if (!Protection.Allows(surface)) return new(Excluded);
        if (browser != null)
        {
            if (!browser.Ready && browser.Current?.Host != "blank.invalid") return new(Changed);
            var current = Workspace.Identify(browser.Handle);
            if (browser.Ready && (current == null || !Workspace.Visible(current))) return new(Excluded);
        }
        var originalTab = browser?.Current;
        if (forecast != null || destination is { IsVisit: true })
        {
            var op = new Operation(surface, Effect.Open,
                "browser", job.Id.ToString(), destination?.Title ?? "Открыть браузер", destination?.Details ?? "", "", forecast);
            if (RiskPolicy.Review(op).RequiresConsent)
            {
                var approval = Review.Groups(job, [op]).Single();
                if (!await Ask(job, approval, destination?.Question ?? "Открыть браузер?") ||
                    !approval.Consume(job, op)) return Report.Cancelled;
                permit = await Control.WaitAsync(job, waiting: Waiting);
            }
        }
        if (!Control.Valid(permit) || display != Screen || !Protection.Allows(surface) ||
            browser?.Current != originalTab || browser is { IsVisible: false }) return new(Changed);
        if (browser == null)
        {
            browser = CreateBrowser();
            Trace?.Invoke("browser-open");
        }
        if (!Control.Valid(permit)) return new(Changed);
        browser.Activate();
        if (browser.Count == 0 || newTab)
        {
            var created = await browser.AddAsync().WaitAsync(ct);
            if (browser.Current != created) return new(Changed);
        }
        var activeTab = browser.Current;
        while (browser.IsVisible && browser.Current is { } tab && (!tab.Initialized || !browser.Ready))
        {
            if (tab != activeTab || !tab.Success && !tab.Busy) return new("Страницу загрузить не удалось.", true);
            await Task.Delay(60, ct);
        }
        if (browser.Current == null || browser.Current != activeTab || !browser.IsVisible || !Control.Valid(permit) || Screen != display)
            return new(Changed);
        var window = Workspace.Identify(browser.Handle);
        if (destination == null) return Report.Confirmed("Проверено. Браузер открыт.") with { Destination = window };
        if (window != null && Workspace.Visible(window) && Native.GetForegroundWindow() != browser.Handle &&
            Options.Mode(TabRegistry.Browser) != Access.Background)
        {
            Message("Сделайте окно браузера активным, чтобы продолжить переход.");
            while (Native.GetForegroundWindow() != browser.Handle)
            {
                if (!Workspace.Visible(window) || Screen != display) return new(Changed);
                await Task.Delay(100, ct);
            }
            permit = await Control.WaitAsync(job, waiting: Waiting);
        }
        if (destination.Speech is int generation)
        {
            while (hearing) await Task.Delay(50, ct);
            if (inputGeneration != generation) return new(InterruptedSearch, true);
            if (browser.Current != activeTab || !browser.Ready || Screen != display) return new(Changed);
        }
        if (window == null || !Workspace.Allows(window, true, Tool.Integration) || !Protection.Allows(surface))
            return new(Excluded, true);
        if (Options.Search != settings) return new(Changed);
        var page = browser.Current;
        if (!Control.Valid(permit) || !Workspace.Allows(window, true, Tool.Integration)) return new(Changed);
        browser.Navigate(page, destination.Address, destination.IsVisit ? permit : null);
        Trace?.Invoke(destination.IsVisit ? "visit" : "search");
        while (browser.IsVisible && browser.Current == page && (page.Busy || page.Success && !browser.Ready))
            await Task.Delay(55, ct);
        if (!browser.IsVisible || browser.Current != page || !page.Success || !browser.Ready || Screen != display ||
            Workspace.Identify(browser.Handle) is not { } currentPage || !Workspace.Visible(currentPage) ||
            !destination.Verified(page.Web.Source))
            return new("Не удалось проверить открытую страницу. Повторять запрос не буду.", true);
        var status = destination.IsVisit ? $"Проверено. Открыта страница {destination.Address.IdnHost}." :
            $"Проверено. Открыта страница поиска «{destination.Search}».";
        return Report.Confirmed(status) with { Destination = currentPage };
    }

    const string InterruptedSearch = "Распознавание прервалось. Запрос не отправлен. Повторите его целиком.";
}
