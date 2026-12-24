using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task DomPlan()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Exclusions = [],
            Cloud = new(Primary: Model.Terra), Transfer = new(Transfer.Automatic, 110, 0) });
        host.Activate();
        host.BrowserFixture = TestWeb([], _ => """
            <!doctype html><meta charset="utf-8"><title>Контроль</title>
            <body style="padding:80px">
            <label><input id="toggle" type="checkbox" style="width:40px;height:40px"
             onchange="document.getElementById('events').textContent++">Фильтр</label>
            <p id="events">0</p></body>
            """);
        var browser = host.CreateBrowser();
        try
        {
            var page = await LocalPage(browser, "https://interaction.test/controls");
            await FocusOwned(browser.Handle, Environment.ProcessId);
            page.Web.Focus();
            await Until(() => host.Workspace.Identify(browser.Handle)?.Surface.Tab == page.Id, "bound tab");
            using var provider = new ScriptedPlanner(
                _ => PlanReply(new { action = "read", target = "act", observation = "controls",
                    risk = "low", confirm = false, reversible = true, others = false, reason = "Доступ" }),
                p => { Assert(p.Screen.Contains("Фильтр") && !p.HasMedia, "current tab");
                    return SingleControl("on", "Фильтр", ""); },
                _ => SingleControl("check", "lastResult", ""));
            host.Submit("Включи фильтр");
            await Until(() => !host.Control.Running || host.Pending != null, "DOM input", 10000);
            var outcome = await page.Web.ExecuteScriptAsync("document.getElementById('events').textContent");
            Assert(outcome == "\"1\"" && events.Count(e => e.Event == "dom-dispatch") == 1,
                "expected exactly one DOM input " + outcome + " " + host.LastMessage);
        }
        finally { browser.Close(); }
    }
}
