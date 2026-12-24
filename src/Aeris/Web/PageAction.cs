using Aeris.Core;
using Aeris.Windows;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Aeris.Web;

internal sealed partial record Viewport
{
    // Null means the transport was not applicable and no call reached WebView.
    // Once submitted, even an invalid reply must never trigger a second click.
    internal static async Task<Dispatch?> Activate(Desktop desk, AppWindow window, Target control,
        Permit permit, CancellationToken token)
    {
        if (window.Surface.Tab == null || !desk.Workspace.Allows(window, true, Tool.Integration)) return null;
        var browser = desk.Browsers.FirstOrDefault(b => b.Handle == window.Handle);
        var page = browser?.Current;
        if (browser == null || page == null || !browser.Ready || page.Id != window.Surface.Tab ||
            page.Frames.Count != 0 || page.Web.Source is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } address ||
            address.IdnHost != window.Surface.Site) return null;
        var area = Region(page);
        if (!area.Covers(control.Rect) || !desk.Screen.Bounds.Covers(area) || area.Area == 0) return null;
        var args = JsonSerializer.Serialize(new
        {
            host = address.IdnHost, label = control.Name, state = control.Checked,
            x = (control.Rect.Center.X - area.Left) / (double)area.Width,
            y = (control.Rect.Center.Y - area.Top) / (double)area.Height
        });
        // Only native controls. No form submission, links, frame traversal,
        // caller-supplied scripts, selectors or arbitrary JavaScript from a model.
        const string activate = """
            a => {
                if (window !== top || location.protocol !== 'https:' || location.hostname !== a.host ||
                    !document.hasFocus() || document.visibilityState !== 'visible') return 'blocked';
                const hit = document.elementFromPoint(a.x * innerWidth, a.y * innerHeight);
                const el = hit?.closest('input[type=checkbox],button');
                if (!el || el.matches(':disabled') || el.closest('a,form,[inert],[aria-disabled=true],[contenteditable]') ||
                    el.form || el.hasAttribute('formaction')) return 'blocked';
                const toggle = el instanceof HTMLInputElement;
                if (toggle !== (a.state !== null) || (toggle && (el.checked !== a.state || el.indeterminate)))
                    return 'blocked';
                const name = el.getAttribute('aria-label') ||
                    (toggle ? el.labels?.[0]?.innerText : el.innerText);
                if (!name || name.trim().replace(/\s+/g,' ') !== a.label) return 'blocked';
                el.click();
                return 'sent';
            }
            """;
        token.ThrowIfCancellationRequested();
        if (!desk.Control.Valid(permit) || !desk.Workspace.At(window, control.Rect) ||
            desk.Workspace.Tabs.Get(window.Handle) != window || page.Web.CoreWebView2.Source != address.AbsoluteUri ||
            browser.Current != page || !desk.Workspace.Allows(window, true, Tool.Integration)) return Dispatch.Blocked;
        try
        {
            string result = await page.Web.ExecuteScriptAsync($"({activate})({args})").WaitAsync(TimeSpan.FromSeconds(2), token);
            return result switch
            {
                "\"sent\"" => Dispatch.Submitted,
                "\"blocked\"" => Dispatch.Blocked,
                _ => Dispatch.Partial
            };
        }
        catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException)
        {
            return Dispatch.Partial;
        }
    }
}
