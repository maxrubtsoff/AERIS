using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ProgramChoices(RegisteredApp source, string folder, Func<int> launches)
    {
        var app = source with { Name = $"Сосна {Random.Shared.Next(100, 999)}", Purpose = "Архив заказов" };
        var other = new RegisteredApp("Кедр", Path.Combine(folder, "Neighbor.exe"), "Сканирование этикеток");
        var settings = host.Options with { Programs = [app, other], Exclusions = [] };
        int before = launches();
        await FocusFixture();
        host.Configure(settings);

        Reply Catalog(PromptSnapshot q)
        {
            Assert(q.Available.Split(' ').Contains("programs") && !q.Available.Contains(app.Key) &&
                !q.Available.Contains(other.Key) && !q.HasMedia && !q.Screen.Contains(app.Purpose), "unrequested catalog");
            return PlanReply(ActionRow("programs", ""));
        }
        Reply Choose(PromptSnapshot q)
        {
            Assert(q.Available == "answer ask open" && q.LastResult == "" && q.History == "" &&
                !q.HasMedia && q.Screen == $"p1 {app.Description}\np2 {other.Description}", "scope of app selection");
            return SingleControl("open", "p1", "");
        }
        static async Task<string> Done()
        {
            await Until(() => !host.Control.Running || host.Pending != null, "selection result", 14000);
            Assert(host.Pending == null, "unexpected program launch " + host.LastMessage);
            return host.LastMessage ?? "";
        }
        const string goal = "Мне нужен архив заказов.";
        foreach (var target in new[] { "p0", "p3", "P1", "p01", "browser", "draft", app.Key, app.Executable })
        {
            using var invalid = new ScriptedPlanner(Catalog, _ => SingleControl("open", target, ""));
            host.Submit(goal);
            string refusal = await Done();
            Assert((refusal.Contains("однозначно") || refusal.Contains("Разрешён только")) &&
                launches() == before && Native.GetForegroundWindow() == handle && host.Drafts.Count == 0,
                "unexpected outcome for unlisted ID " + refusal);
            invalid.Verify(2);
        }
        using (var read = new ScriptedPlanner(Catalog, q =>
        {
            Assert(q.Available == "answer ask", "mutating choice on information request");
            return SingleControl("open", "p1", "");
        }))
        {
            host.Submit("Какой инструмент умеет читать штрихкоды?");
            Assert((await Done()).Contains("Разрешён только"), "opened instead of answering");
            read.Verify(2);
        }
        using (var answer = new ScriptedPlanner(Catalog, q =>
        {
            Assert(q.Screen.Contains(other.Purpose) && !q.Available.Contains("open"), "insufficient choice data");
            return Answer(other.Name);
        }))
        {
            host.Submit("Какое приложение у меня для этикеток?");
            Assert(await Done() == other.Name, "incorrect catalog answer");
            answer.Verify(2);
        }
        using (var quote = new ScriptedPlanner(q =>
        {
            Assert(!q.Available.Split(' ').Contains("programs"), "catalog granted for quote");
            return PlanReply(ActionRow("programs", ""));
        }))
        {
            host.Submit("Объясни фразу «Пора сверять заявки».");
            Assert(await Done() == Desktop.NoTools, "opened from quotation");
            quote.Verify(1);
        }

        host.Configure(settings with { Programs = [app, other with { Purpose = "АРХИВ заказов." }] });
        using (var ambiguous = new ScriptedPlanner(Catalog, _ => SingleControl("open", "p1", "")))
        {
            host.Submit(goal);
            Assert((await Done()).Contains("однозначно"), "duplicate purpose accepted");
            ambiguous.Verify(2);
        }

        foreach (var change in new[] { "stop", "exclude", "settings" })
        {
            host.Configure(settings);
            using var wait = new ManualResetEventSlim();
            using var test = new ScriptedPlanner(Catalog, q =>
            {
                Assert(wait.Wait(TimeSpan.FromSeconds(4)), "catalog delay");
                return Choose(q);
            });
            host.Submit(goal);
            await Until(() => test.Requests.Count == 2, "catalog requested");
            if (change == "stop") host.Command(LocalCommand.Stop);
            if (change == "exclude") host.Protection.Ignore(new(ExclusionType.Application, app.ProcessName));
            if (change == "settings") host.Configure(settings with { Programs = [other, app] });
            wait.Set();
            await Done();
            await Task.Delay(120);
            test.Verify(2);
            host.Protection.End();
        }
        host.Configure(settings);
        Assert(launches() == before && Native.GetForegroundWindow() == handle, "stale catalog changed foreground");

        foreach (var (request, allow) in new[] { ("Пора сверить заявки с архивом.", false), (goal, true) })
        {
            using var test = new ScriptedPlanner(Catalog, Choose);
            host.Submit(request);
            await Until(() => host.Pending != null || !host.Control.Running, "program by purpose");
            Assert(host.Pending is { Risk: >= Risk.Significant } && host.LastMessage!.Contains(app.Name) &&
                host.LastMessage.Contains(app.Purpose) && host.LastMessage.Contains(app.Executable) &&
                launches() == before, "missing or wrong launch review " + host.LastMessage);
            host.Respond(host.Pending!.Id, allow);
            await Until(() => !host.Control.Running, "program activation", 14500);
            test.Verify(2);
            Assert(launches() == before + (allow ? 1 : 0), "launch count");
            if (allow)
                Assert(host.LastMessage!.Contains(app.Name) && Native.Pid(Native.GetForegroundWindow()) == secondaryPid,
                    "program not activated " + host.LastMessage);
            else Assert(Native.GetForegroundWindow() == handle, "focus moved on refusal");
        }
        Console.WriteLine("Program selection PASS: 17 tasks, unlisted IDs, duplicates, delays, stop, permission and 1 launch");
    }
}
