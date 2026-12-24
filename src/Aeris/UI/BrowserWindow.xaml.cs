using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Aeris.Core;
using Aeris.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Aeris.UI;

public partial class BrowserWindow : Window
{
    internal sealed class Page(BrowserWindow owner, WebView2 web)
    {
        internal readonly string Id = Guid.NewGuid().ToString("N");
        internal readonly WebView2 Web = web;
        internal BrowserWindow Owner = owner;
        internal string Host = "blank.invalid";
        internal bool Busy, Initialized, Success = true;
        internal ulong Navigation;
        internal (Uri Address, Permit Pass)? Visit;
        internal HashSet<string> Frames { get; } = [];

        internal bool Permits(string address)
        {
            if (Visit is not { } visit) return true;
            var surface = TabRegistry.Identify(Owner.Handle, Id, visit.Address.IdnHost);
            return address == visit.Address.AbsoluteUri && Owner.Current == this &&
                Owner.desktop.Control.Valid(visit.Pass) && Owner.desktop.Protection.Allows(surface);
        }
    }

    readonly Desktop desktop;
    readonly List<Page> tabs = [];
    long transition;
    internal nint Handle { get; private set; }
    internal Page? Current { get; private set; }
    internal bool Ready => Handle != 0 && desktop.Workspace.Tabs.Get(Handle) != null;
    internal int Count => tabs.Count;
    internal int SelectedIndex => Current == null ? -1 : tabs.IndexOf(Current);
    internal long TabRevision { get; private set; }

    // Only routing metadata is consulted before switching. Never inspect a
    // hidden page's document or title to identify a tab.
    internal Page? AllowedPage(int index)
    {
        if (closed || index < 0 || index >= tabs.Count) return null;
        var page = tabs[index];
        if (!page.Initialized || page.Busy || !page.Success || page.Visit != null || page.Owner != this) return null;
        var surface = TabRegistry.Identify(Handle, page.Id, page.Host);
        return TabRegistry.Allowed(surface, page.Frames, desktop.Protection) ? page : null;
    }

    bool closed;

    internal BrowserWindow(Desktop desktop)
    {
        InitializeComponent();
        this.desktop = desktop;
        Title = AppLocale.T("AERIS • Браузер", "AERIS • Browser");
        RemoveTab.Content = AppLocale.T("Закрыть", "Close");
        RemoveTab.ToolTip = AppLocale.T("Закрыть вкладку", "Close tab");
        Detach.Content = AppLocale.T("В окно", "Pop out");
        Detach.ToolTip = AppLocale.T("Перенести вкладку в новое окно", "Move tab to a new window");
        AddTab.ToolTip = AppLocale.T("Новая вкладка", "New tab");
        Back.ToolTip = AppLocale.T("Назад", "Back");
        Forward.ToolTip = AppLocale.T("Вперёд", "Forward");
        Go.Content = AppLocale.T("Перейти", "Go");
        AutomationProperties.SetName(Address, AppLocale.T("Адрес или поиск", "Address or search"));
        EmptyHint.Text = AppLocale.T("Адрес страницы или поисковый запрос", "Enter a URL or search query");
        SourceInitialized += (_, _) => Handle = this.Hwnd();
        Closed += (_, _) =>
        {
            closed = true;
            HideIdentity();
            foreach (var page in tabs) page.Web.Dispose();
            tabs.Clear();
        };
        AddTab.Click += (_, _) => NewTab();
        RemoveTab.Click += (_, _) => Remove();
        Detach.Click += (_, _) => DetachPage();
        Back.Click += (_, _) => { if (Current?.Web.CanGoBack == true) Current.Web.GoBack(); };
        Forward.Click += (_, _) => { if (Current?.Web.CanGoForward == true) Current.Web.GoForward(); };
        Go.Click += (_, _) => Visit();
        Address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Visit(); } };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            switch (e.Key)
            {
                case Key.T: NewTab(); break;
                case Key.W: Remove(); break;
                case Key.L: Address.Focus(); Address.SelectAll(); break;
                case Key.Tab when Current != null: Select(tabs[(tabs.IndexOf(Current) + 1) % tabs.Count]); break;
                default: return;
            }
            e.Handled = true;
        };
    }

    async void NewTab()
    {
        try { await AddAsync(); Address.Focus(); }
        catch { StatusLine.Text = AppLocale.T("Не удалось создать вкладку. Проверьте WebView2.", "Failed to create tab. Check WebView2."); }
    }

    void HideIdentity()
    {
        transition++;
        desktop.Workspace.Tabs.Hide(Handle);
    }

    void RefreshHeader()
    {
        Headers.Children.Clear();
        foreach (var page in tabs)
        {
            var button = new Button { Content = AppLocale.T($"Вкладка {tabs.IndexOf(page) + 1}", $"Tab {tabs.IndexOf(page) + 1}"), Margin = new(0, 0, 5, 0) };
            if (page == Current)
            {
                button.Background = (Brush)FindResource("Accent");
                button.Foreground = (Brush)FindResource("Panel");
            }
            button.Click += (_, _) => Select(page);
            Headers.Children.Add(button);
        }
    }

    internal void Select(Page page)
    {
        if (closed || !tabs.Contains(page)) return;
        HideIdentity();
        foreach (var member in tabs)
            member.Web.Visibility = member == page ? Visibility.Visible : Visibility.Collapsed;
        Current = page;
        RefreshHeader();
        Display(page);
    }

    void Display(Page page)
    {
        // A hidden tab can navigate while a decision or an approval is pending.
        TabRevision++;
        if (closed || Current != page) return;
        HideIdentity();
        Address.Text = page.Web.Source?.GetLeftPart(UriPartial.Path) ?? "";
        Title = AppLocale.T("AERIS • Браузер", "AERIS • Browser");
        StatusLine.Text = AppLocale.T("Подготовка страницы…", "Loading page…");
        if (page.Busy || !page.Initialized) return;
        var id = transition;
        _ = Reveal(page, id);
    }

    async Task Reveal(Page page, long id)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        await Task.Delay(150);
        if (closed || transition != id || Current != page || page.Busy) return;
        if (page.Web.CoreWebView2 == null || !page.Success)
        {
            StatusLine.Text = AppLocale.T("Не удалось загрузить страницу.", "Failed to load page.");
            return;
        }
        // Only the active tab contributes metadata. Hide all transitions above, before rendering.
        desktop.Workspace.Tabs.Show(Handle, page.Id, page.Host, page.Frames.ToArray(), page.Web.Handle);
        var window = desktop.Workspace.Tabs.Get(Handle);
        bool visible = window != null && desktop.Workspace.Visible(window);
        StatusLine.Text = visible
            ? AppLocale.T("Приватная вкладка  ·  WebView2", "Private tab  ·  WebView2")
            : AppLocale.T("Вкладка недоступна помощнику", "Tab hidden from assistant");
        var caption = visible ? Privacy.Clean(page.Web.CoreWebView2.DocumentTitle) : "";
        Title = visible && caption.Length > 0 ? caption[..Math.Min(caption.Length, 110)] + " • AERIS" : AppLocale.T("AERIS • Браузер", "AERIS • Browser");
    }

    internal async Task<Page> AddAsync(Uri? uri = null)
    {
        var web = new WebView2
        {
            CreationProperties = new()
            {
                UserDataFolder = Path.Combine(desktop.DataDirectory, "web"),
                IsInPrivateModeEnabled = true, AreBrowserExtensionsEnabled = false
            }
        };
        var page = new Page(this, web);
        tabs.Add(page);
        Pages.Children.Add(web);
        Select(page);
        try { await web.EnsureCoreWebView2Async(); }
        catch { page.Success = false; throw; }
        if (closed || !tabs.Contains(page)) throw new OperationCanceledException();
        var core = web.CoreWebView2;
        // A redirected HTTP request may reach WebResourceRequested before
        // cancellation of the matching NavigationStarting event takes effect.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (page.Visit != null && e.ResourceContext == CoreWebView2WebResourceContext.Document &&
                (!page.Permits(e.Request.Uri) || e.Request.Method != "GET"))
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "Cache-Control: no-store\r\n");
        };
        desktop.PrepareBrowser(core);
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && TryWeb(e.Uri, out var link)) page.Owner.OpenInTab(link);
        };
        core.NavigationStarting += (_, e) =>
        {
            if (page.Visit != null && (e.IsRedirected || !page.Permits(e.Uri)))
            {
                e.Cancel = true;
                page.Navigation = e.NavigationId;
                page.Busy = page.Success = false;
                page.Owner.Display(page);
                return;
            }
            if (!TryWeb(e.Uri, out var url)) { e.Cancel = true; return; }
            page.Navigation = e.NavigationId;
            page.Host = url.IdnHost;
            page.Busy = true;
            page.Frames.Clear();
            page.Owner.Display(page);
        };
        core.SourceChanged += (_, _) =>
        {
            if (TryWeb(core.Source, out var url)) page.Host = url.IdnHost;
            page.Owner.Display(page);
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (TryWeb(e.Uri, out var target) && page.Frames.Add(target.IdnHost))
                page.Owner.Display(page);
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (e.NavigationId != page.Navigation) return;
            page.Visit = null;
            page.Busy = false;
            page.Success = e.IsSuccess && TryWeb(core.Source, out var _);
            page.Owner.Display(page);
        };
        core.ProcessFailed += (_, _) =>
        {
            page.Owner.TabRevision++;
            page.Busy = false;
            page.Success = false;
            if (page == page.Owner.Current) page.Owner.HideIdentity();
        };
        page.Initialized = true;
        if (uri != null) Navigate(page, uri);
        else Display(page);
        return page;
    }

    static bool TryWeb(string value, out Uri link)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" &&
            string.IsNullOrEmpty(url.UserInfo) && !string.IsNullOrWhiteSpace(url.IdnHost))
        { link = url; return true; }
        link = null!;
        return false;
    }

    internal void Navigate(Page page, Uri uri, Permit? visit = null)
    {
        if (closed || !page.Initialized || !tabs.Contains(page) || !TryWeb(uri.AbsoluteUri, out _)) return;
        page.Visit = visit is { } pass ? (uri, pass) : null;
        page.Busy = true;
        Display(page);
        page.Web.CoreWebView2.Navigate(uri.AbsoluteUri);
    }

    async void OpenInTab(Uri uri)
    {
        try { await AddAsync(uri); }
        catch { StatusLine.Text = AppLocale.T("Не удалось открыть ссылку.", "Failed to open link."); }
    }

    void Visit()
    {
        if (Current is not { Initialized: true } page) return;
        var value = Address.Text.Trim();
        if (value.Length == 0) return;
        if (!value.Contains("://") && value.Contains('.') && !value.Contains(' ')) value = "https://" + value;
        if (TryWeb(value, out var address)) Navigate(page, address);
        else if (!value.Contains("://"))
        {
            var service = desktop.Options.Search.General;
            if (WebSearch.Address(service, value) is { } result) Navigate(page, result);
            else StatusLine.Text = service.Length == 0
                ? AppLocale.T("Задайте поисковый адрес в дополнительных настройках или попросите AERIS найти в сети.", "Configure a search URL in settings or ask AERIS to search the web.")
                : AppLocale.T("Проверьте длину и содержание запроса. Защищённые сведения не отправляются.", "Check query length and content. Protected data is not sent.");
        }
        else StatusLine.Text = AppLocale.T("Доступны только HTTP и HTTPS.", "Only HTTP and HTTPS URLs are allowed.");
    }

    void Remove()
    {
        if (Current == null) return;
        var page = Current;
        HideIdentity();
        Current = null;
        tabs.Remove(page);
        Pages.Children.Remove(page.Web);
        page.Web.Dispose();
        if (tabs.Count == 0) Close(); else Select(tabs[^1]);
    }

    internal BrowserWindow? DetachPage()
    {
        if (Current is not { Initialized: true, Busy: false } page || tabs.Count < 2) return null;
        HideIdentity();
        Current = null;
        tabs.Remove(page);
        Pages.Children.Remove(page.Web);
        Select(tabs[^1]);
        var destination = desktop.CreateBrowser();
        page.Owner = destination;
        destination.tabs.Add(page);
        destination.Pages.Children.Add(page.Web);
        destination.Select(page);
        destination.Activate();
        return destination;
    }
}
