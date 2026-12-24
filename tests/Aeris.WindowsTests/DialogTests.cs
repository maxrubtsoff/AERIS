using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task DialogTests()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration],
            Cloud = new(), Transfer = new(Transfer.Automatic, 110, 0), Exclusions = [] });
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            foreach (var test in new[] { "return", "choose", "implicit", "modeless", "decline", "stop",
                "exclude", "renamed", "owner", "closed", "wrong", "deny-change", "gone", "old", "missing", "extra",
                "late-owner", "discover", "repeat" })
                await DialogTask(test);
            Console.WriteLine($"Dialog transitions {screen.Scale} PASS");
        }
    }

    static async Task DialogTask(string test)
    {
        int mode = test switch { "modeless" => 1, "old" => 2, "missing" => 3, _ => 0 };
        await Scene(0x8076, mode, "palette " + mode);
        int start = JournalLines().Length;
        int offset = events.Count;
        bool verify = test is "discover" or "repeat";
        bool success = test is "return" or "choose" or "implicit" or "discover";
        bool send = success || test is "old" or "missing" or "repeat";
        bool second = send || test is "deny-change" or "gone" or "extra" or "late-owner";
        bool Done() => JournalLines().Skip(start).Contains("palette closed");
        async Task Signal(int code, string caption)
        {
            PostMessageW(handle, 0x8077, code, 0);
            await Until(() => JournalLines().Skip(start).Contains(caption), caption);
        }
        Reply First(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Открыть палитру") && !q.Screen.Contains("Область 73"), "not the main view");
            string expected = test switch { "implicit" => "", "wrong" => "Область 99", _ => "Область 73" };
            return PlanReply(ActionRow("click", "Открыть палитру", expect: expected, confirm: false));
        }
        Reply Next(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Область 73") && q.Available.Contains("click") &&
                !q.Available.Contains("device") && !q.Available.Contains("window") && !q.Available.Contains("write"),
                "incorrect dialog or tools " + q.Available);
            Assert(q.LastResult.Contains("Параметры палитры") && !q.LastResult.Contains("Открыть палитру"),
                "missing current dialog or previous window label in result " + q.LastResult);
            if (test == "extra") return ArrangePlan("minimize");
            return test == "choose" ? SingleControl("on", "Мягкий свет", "") :
                SingleControl("click", "Показать образец", verify ? "" : "Готов фрагмент 73");
        }
        Reply Check(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Готов фрагмент 73") && !q.Screen.Contains("Область 73") &&
                q.Available.Contains("check") && !q.Available.Contains("click"), "wrong return view");
            return test == "repeat" ? SingleControl("click", "Открыть палитру", "") :
                SingleControl("check", "Готов фрагмент 73", "");
        }
        var script = new List<Func<PromptSnapshot, Reply>> { First };
        if (second) script.Add(Next);
        if (verify) script.Add(Check);
        using var provider = new ScriptedPlanner([.. script]);
        Guid? consent = null;
        int views = 0, changes = 0;
        var began = Environment.TickCount64;
        try
        {
            host.Submit("В этом окне открой палитру и " + (test == "choose"
                ? "включи мягкий свет." : "нажми «Показать образец»."));
            while (host.Control.Running)
            {
                Assert(Environment.TickCount64 - began < 12000, "stalled " + test);
                if (host.Pending is { } review && review.Id != consent)
                {
                    consent = review.Id;
                    Assert(review.Items.Count == 1, "unexpected group");
                    var item = review.Items[0];
                    if (item.Effect == Effect.Observe)
                    {
                        views++;
                        Assert(Native.Pid(Native.GetForegroundWindow()) == fixture.Id &&
                            item.Target.Contains("Параметры палитры") && provider.Requests.Count == 1, "wrong dialog read");
                        if (test == "stop") host.Command(LocalCommand.Stop);
                        if (test == "exclude") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
                        if (test == "renamed") await Signal(1, "palette renamed");
                        if (test == "owner") await Signal(2, "owner renamed");
                        if (test == "closed") await Signal(0, "palette closed");
                        host.Respond(review.Id, test != "decline");
                    }
                    else if (item.Target.Contains("Открыть палитру"))
                        host.Respond(review.Id, true);
                    else
                    {
                        changes++;
                        Assert(second && views == 1 && provider.Requests.Count == 2, "no read before change");
                        if (test == "gone") await Signal(0, "palette closed");
                        if (test == "late-owner") await Signal(2, "owner renamed");
                        host.Respond(review.Id, test != "deny-change");
                    }
                }
                await Task.Delay(15);
            }
            var log = JournalLines().Skip(start).ToArray();
            Assert(views == (test == "modeless" ? 0 : 1) && changes == (second && test != "extra" ? 1 : 0),
                $"dialog reviews {test} {views}/{changes}: {host.LastMessage}");
            provider.Verify(script.Count);
            Assert(log.Count(x => x == "palette opened") == 1 && log.Contains("palette shown") &&
                log.Count(x => x is "palette selected" or "palette light True") == (send ? 1 : 0) && !Native.IsIconic(handle),
                $"dialog input {test}: {string.Join(", ", log)}");
            Assert(events.Skip(offset).Count(e => e.Event == "task-verified") == (success ? 1 : 0) &&
                (!success || host.LastMessage!.Contains(test == "choose" ? "Мягкий свет" : "Готов фрагмент 73")),
                $"dialog evidence {test}: {host.LastMessage}");
            Console.WriteLine($"Dialog {test} PASS");
        }
        finally
        {
            host.Command(LocalCommand.End);
            if (!Done() && JournalLines().Skip(start).Contains("palette shown")) await Signal(0, "palette closed");
            await FocusFixture();
        }
    }
}
