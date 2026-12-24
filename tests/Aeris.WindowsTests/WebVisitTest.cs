using Aeris.Cloud;
using Microsoft.Web.WebView2.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task WebVisitTest()
    {
        const string address = "https://timetable.test/";
        const string goal = "Открой " + address + " и покажи время окончания.";
        var requests = new List<string>();
        var blocked = new List<string>();
        var browser = await OpenSchedule(core =>
        {
            core.WebResourceRequested += (_, e) =>
            {
                if (e.ResourceContext != CoreWebView2WebResourceContext.Document) return;
                if (e.Response != null)
                {
                    Assert(e.Response.StatusCode == 403, "unexpected response");
                    blocked.Add(e.Request.Uri);
                    return;
                }
                requests.Add(e.Request.Uri);
                if (e.Request.Uri == address + "redirect")
                    e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(), 302,
                        "Found", "Location: https://unrequested.test/\r\n");
            };
            SchedulePage(core);
        });
        var original = browser.Current;
        Assert(requests.SequenceEqual(["https://calendar.test/"]), "setup");
        requests.Clear();

        static Reply Visit(PromptSnapshot prompt)
        {
            Assert(prompt.Available == "ask visit" && !prompt.Request.Contains("timetable.test") &&
                prompt.Screen.Length == 0 && prompt.History.Length == 0, "data before consent");
            return PlanReply(ActionRow("visit", "requested"));
        }
        async Task<Guid> Propose(string request = goal, string expected = address)
        {
            host.Submit(request);
            await Until(() => host.Pending != null || !host.Control.Running, "visit approval");
            Assert(host.Pending is { Risk: Risk.High } && host.LastMessage!.Contains(expected),
                "link missing " + host.LastMessage);
            return host.Pending!.Id;
        }
        static Task Finish() => Until(() => !host.Control.Running, "visit done", 14000);
        using (var plan = new ScriptedPlanner(Visit))
        {
            var id = await Propose();
            host.Respond(id, false);
            await Finish();
            host.Respond(id, true);
            plan.Verify(1);
        }
        using (var plan = new ScriptedPlanner(Visit))
        {
            var id = await Propose();
            host.Command(LocalCommand.Stop);
            host.Respond(id, true);
            await Finish();
            plan.Verify(1);
        }
        using (var plan = new ScriptedPlanner(_ => PlanReply(ActionRow("visit", "https://unrequested.test/"))))
        {
            host.Submit(goal);
            await Finish();
            plan.Verify(1);
        }
        host.Protection.Ignore(new(ExclusionType.Site, "timetable.test"));
        using (var plan = new ScriptedPlanner())
        {
            host.Submit(goal);
            await Finish();
            plan.Verify(0);
        }
        host.Protection.End();
        using (var plan = new ScriptedPlanner())
        {
            host.Submit("Открой http://internal.test/");
            await Finish();
            plan.Verify(0);
        }
        Assert(browser.Count == 1 && requests.Count == 0, "navigation without permission");

        using (var plan = new ScriptedPlanner(Visit, prompt =>
        {
            Assert(prompt.Screen.Contains("Расписание") && prompt.Screen.Contains("19:30"), "wrong page");
            return Answer("До 19:30.");
        }))
        {
            var id = await Propose();
            host.Respond(id, true);
            await Finish();
            Assert(host.LastMessage == "До 19:30." && browser.Count == 2 && browser.Current != original &&
                browser.Current?.Web.Source.AbsoluteUri == address && requests.SequenceEqual([address]),
                "visit " + host.LastMessage + " " + string.Join(" ", requests));
            plan.Verify(2);
        }

        using (var plan = new ScriptedPlanner(Visit))
        {
            var id = await Propose("Открой " + address + "redirect", address + "redirect");
            host.Respond(id, true);
            await Finish();
            await Task.Delay(180); // catch a late redirect attempt after the failed navigation
            Assert(requests.SequenceEqual([address, address + "redirect"]) && blocked.All(a => a == "https://unrequested.test/") &&
                host.LastMessage!.Contains("Не удалось проверить"), "redirect " + host.LastMessage + " " + string.Join(" ", requests));
            Console.WriteLine($"Redirect blocked, intercepted requests {blocked.Count}");
            plan.Verify(1);
        }
        host.Command(LocalCommand.End);
        Console.WriteLine("Web visit PASS: private first request, reject, stop, substitution, exclusion, new tab, verification, redirect blocked");
    }
}
