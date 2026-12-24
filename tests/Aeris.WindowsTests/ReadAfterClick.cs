using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ReadAfterClick(string test)
    {
        await Scene(0x8071, 3476, "itinerary 3476");
        int trace = events.Count, offset = JournalLines().Length;
        using var release = new ManualResetEventSlim();
        bool ends = test is "stop" or "excluded";
        Reply Start(PromptSnapshot q)
        {
            var button = q.Choices.Single(c => c.Rank == "minimum");
            return PlanReply(ActionRow("click", button.Target, expect: "Участок 2 из 4"));
        }

        Reply Next(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Участок 2 из 4"), "missing result in next request");
            if (test != "replacement") return Answer("Готов к следующему выбору.");
            Assert(release.Wait(5000), "model wait");
            var old = q.Choices.Single(c => c.Rank == "minimum");
            return SingleControl("click", old.Target, "Участок 3 из 4");
        }

        var steps = new List<Func<PromptSnapshot, Reply>> { Start };
        if (!ends) steps.Add(Next);
        if (test == "replacement") steps.Add(_ => Answer("Расписание изменилось."));
        using var provider = new ScriptedPlanner([.. steps]);
        bool intercepted = false;
        void Observe(string message)
        {
            if (message != "verified" || intercepted) return;
            intercepted = true;
            switch (test)
            {
                case "pause":
                    host.Control.Pause();
                    host.Control.Continue();
                    break;
                case "takeover":
                    host.Control.HumanInput();
                    host.Control.TransferNow();
                    break;
                case "stop": host.Command(LocalCommand.Stop); break;
                case "excluded": host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName)); break;
                case "delayed": Thread.Sleep(100); break;
            }
        }

        host.Trace += Observe;
        try
        {
            host.Submit("В этом окне открой самые короткие варианты на двух участках.");
            await Until(() => host.Pending != null || intercepted || !host.Control.Running, "first step " + test);
            if (host.Pending != null) host.Respond(host.Pending.Id, true);
            await Until(() => intercepted || !host.Control.Running, "interception " + test);
            Assert(intercepted, "first click unverified " + host.LastMessage);

            if (test == "replacement")
            {
                await Until(() => provider.Requests.Count == 2, "response pending");
                PostMessageW(handle, 0x8072, 0, 0);
                await Until(() => Last == "timetable changed", "changed window");
                release.Set();
            }
            await Until(() => !host.Control.Running || host.Pending != null, "verification " + test);
            Assert(host.Pending == null, "unexpected second dispatch");
            provider.Verify(steps.Count);
            var markers = events.Skip(trace).Select(e => e.Event).ToArray();
            Assert(!markers.Contains("task-verified") && markers.Count(e => e == "dispatch") == 1 &&
                JournalLines().Skip(offset).Count(l => l.StartsWith("route ")) == 1, "unexpected input or result");
            bool reused = markers.Contains("result-as-view");
            if (test is not ("normal" or "replacement")) Assert(!reused, "stale result shared " + test);
            if (test == "replacement") Assert(provider.Requests[1].Screen != provider.Requests[2].Screen &&
                host.LastMessage == "Расписание изменилось.", "stale choice " + host.LastMessage);
            Console.WriteLine($"Read after click {test}, reused {reused} PASS");
        }
        finally
        {
            release.Set();
            host.Trace -= Observe;
            host.Command(LocalCommand.End);
        }
    }
}
