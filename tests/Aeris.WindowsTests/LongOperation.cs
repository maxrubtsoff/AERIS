using System.Diagnostics;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task LongOperations()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Cloud = new(), Transfer = new(Transfer.Automatic, 110, 0) });
        var screens = Display.All();
        foreach (var screen in screens)
        {
            host.Switch(screen);
            await LongOperation("expected");
            await LongOperation("inspect");
        }
        foreach (string mode in new[] { "stop", "pause", "offline", "existing", "stalled", "stopped", "slow", "two", "old-proof",
            "loop", "no-proof", "failure", "excluded" }) await LongOperation(mode);
    }

    static async Task LongOperation(string mode)
    {
        const string label = "Открыть диаграмму", ready = "Диаграмма готова";
        int kind = mode switch
        {
            "existing" => 1, "stalled" => 2, "two" => 3, "old-proof" => 4, "loop" => 5, "no-proof" => 6,
            "failure" => 7, "stopped" => 8, "slow" => 9, _ => 0
        };
        await Scene(0x8075, kind, "long operation " + kind);
        int offset = JournalLines().Length, start = events.Count;
        int Count(string name) => events.Skip(start).Count(e => e.Event == name);
        using var provider = mode == "inspect" ? new ScriptedPlanner(
            _ => SingleControl("click", label, ""),
            q =>
            {
                Assert(q.Changes.Contains(ready) && q.Available.Split(' ').All(a => a is "check" or "ask"),
                    "planning resumed before a result or offered a repeated action");
                return SingleControl("check", ready, "");
            }) : new ScriptedPlanner(_ => SingleControl("click", label, ready));
        try
        {
            host.Submit($"В этом окне открой диаграмму и дождись отметки «{ready}».");
            await Until(() => !host.Control.Running || host.Pending != null || Count("invoked") > 0, "diagram action");
            if (host.Pending != null) host.Respond(host.Pending.Id, true);

            if (mode is "stop" or "pause" or "offline" or "excluded")
            {
                await Until(() => Count("result-progress") > 0 || !host.Control.Running, "advancing indicator");
                Assert(Count("result-progress") > 0, "operation not followed " + host.LastMessage);
                switch (mode)
                {
                    case "stop": host.Command(LocalCommand.Stop); break;
                    case "pause":
                        host.Command(LocalCommand.Pause);
                        int before = Count("result-progress");
                        await Task.Delay(750);
                        Assert(host.Control.Running && Count("result-progress") == before && Count("verified") == 0,
                            "acted while paused");
                        host.Command(LocalCommand.Resume);
                        break;
                    case "offline": host.SimulatedOnline = () => false; break;
                    case "excluded": host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName)); break;
                }
            }

            await Until(() => !host.Control.Running, "waiting for diagram with " + mode, 14000);
            var log = JournalLines().Skip(offset).ToArray();
            Assert(Count("dispatch") == 1 && log.Count(l => l.StartsWith("started ")) == 1,
                "unexpected action count " + mode + " " + host.LastMessage);
            provider.Verify(mode == "inspect" ? 2 : 1);
            bool success = mode is "expected" or "inspect" or "pause" or "offline" or "slow";
            Assert((Count("task-verified") == 1) == success && (!success || host.LastMessage!.Contains(ready)),
                "wrong outcome " + mode + " " + host.LastMessage);
            int advances = Count("result-progress");
            if (mode is "existing" or "two" or "stalled") Assert(advances == 0, "ambiguous indicator extended verification");
            if (mode == "stopped") Assert(advances == 1, "stationary value counted as progress");
            if (mode == "loop") Assert(advances < 3, "repeated progress");
            if (success || mode is "no-proof" or "old-proof" or "failure")
            {
                Assert(log[^1].StartsWith("finished "), "missing independent completion " + mode);
                Assert(advances >= 2, $"observed only {advances} increments in {mode}");
                if (mode == "slow")
                    Assert(log.Count(entry => entry == "running 33") == 7 &&
                        log.Count(entry => entry == "running 66") == 7, "incorrect slow plateaus");
                var tick = long.Parse(log[^1].Split(' ')[2]);
                Console.WriteLine($"Completion {mode} {Stopwatch.GetElapsedTime(tick).TotalMilliseconds:F2} ms");
            }
            Console.WriteLine($"Long operation {mode} increments {advances} PASS");
        }
        finally
        {
            host.SimulatedOnline = null;
            host.Command(LocalCommand.End);
        }
    }
}
