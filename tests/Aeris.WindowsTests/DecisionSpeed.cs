using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Fix the planner and vary only the execution path. The local language
    // model is evaluated independently in LocalAgent with the same window.
    static async Task DecisionSpeed(bool expectStatus)
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0), Exclusions = [] });
        using var process = Process.GetCurrentProcess();
        foreach (bool loaded in new[] { false, true })
        {
            using var cancel = new CancellationTokenSource();
            int workers = loaded ? Math.Clamp(Environment.ProcessorCount / 3, 1, 8) : 0;
            var load = Stress(workers, cancel.Token);
            var prior = await Task.Run(() => Gpu());
            var cpuAt = process.TotalProcessorTime;
            var meter = Stopwatch.StartNew();
            try
            {
                foreach (var screen in Display.All())
                {
                    host.Switch(screen);
                    // Finish any per-monitor DPI change before creating the timed controls.
                    await Scene(0x8071, 1199, "itinerary 1199");
                    for (int i = 0; i < 4; i++)
                    {
                        await TimeDecisions(loaded, screen.Scale, i, false, expectStatus);
                        await TimeDecisions(loaded, screen.Scale, i, true, expectStatus);
                    }
                }
            }
            finally
            {
                cancel.Cancel();
                await Task.WhenAll(load);
            }
            process.Refresh();
            double cpu = (process.TotalProcessorTime - cpuAt).TotalMilliseconds * 100 /
                (meter.Elapsed.TotalMilliseconds * Environment.ProcessorCount);
            var later = await Task.Run(() => Gpu());
            double gpu = later.Where(p => prior.ContainsKey(p.Key)).Select(p => (double)CounterSample.Calculate(prior[p.Key], p.Value))
                .DefaultIfEmpty(-1).Max();
            Console.WriteLine("Decision load " + JsonSerializer.Serialize(new
                { loaded, workers, cpu, gpu, workingMiB = process.WorkingSet64 / 1048576d }));
        }
    }

    static async Task TimeDecisions(bool loaded, double scale, int round, bool stop, bool expectStatus)
    {
        const string goal = "В этом окне на каждом участке открой вариант с наименьшим временем в пути. " +
            "Продолжай, пока не увидишь «Маршрут составлен».";
        int seed = 1200 + round;
        await Scene(0x8071, seed, "itinerary " + seed);
        int start = JournalLines().Length;
        int progress = 0;
        Reply Choose(PromptSnapshot q)
        {
            var labels = q.Choices.Where(c => c.Action == "click").ToArray();
            Assert(labels.Length == 3, $"expected three visible controls, found {labels.Length}");
            string target = labels.MinBy(c => int.Parse(Regex.Match(c.Target, @"\d+").Value))!.Target;
            if (!expectStatus) return PlanReply(ActionRow("click", target));
            Assert(q.Screen.Contains($"Участок {++progress} из 4"), "wrong stage");
            string expected = progress == 4 ? "Маршрут составлен" : $"Участок {progress + 1} из 4";
            return PlanReply(ActionRow("click", target, confirm: true, expect: expected));
        }
        Reply Check(PromptSnapshot q)
        {
            Assert(q.Screen.Contains("Маршрут составлен"), "no final marker");
            return SingleControl("check", "Маршрут составлен", "");
        }
        using var provider = stop ? new ScriptedPlanner(Choose) : new ScriptedPlanner(Choose, Choose, Choose, Choose, Check);
        var painted = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Paint(object? _, EventArgs args)
        {
            if (host.Icon.Current == Pose.Work) painted.TrySetResult(Stopwatch.GetTimestamp());
        }
        int trace = events.Count;
        var grants = new List<double>();
        var frames = new List<double>();
        void Frame(object? _, EventArgs args) => frames.Add(timer.Elapsed.TotalMilliseconds);
        CompositionTarget.Rendering += Frame;
        CompositionTarget.Rendering += Paint;
        long cancelled = 0;
        void Observe()
        {
            if (!host.Control.Running) Interlocked.CompareExchange(ref cancelled, Stopwatch.GetTimestamp(), 0);
        }
        try
        {
            long begin = Stopwatch.GetTimestamp();
            timer.Restart();
            host.Submit(goal);
            double render = Stopwatch.GetElapsedTime(begin, await painted.Task.WaitAsync(TimeSpan.FromSeconds(4))).TotalMilliseconds;
            Guid? review = null;
            while (host.Control.Running && timer.ElapsedMilliseconds < 15000)
            {
                if (host.Pending is { } pending && pending.Id != review)
                {
                    Assert(pending.Items is [{ Surface.App: "invoices" } item] &&
                        item.Effect == (expectStatus ? Effect.Open : Effect.Press), "unexpected review " + pending.Items[0].Effect);
                    review = pending.Id;
                    grants.Add(timer.Elapsed.TotalMilliseconds);
                    host.Respond(pending.Id, true);
                }
                if (stop && events.Skip(trace).Any(e => e.Event == "marker"))
                {
                    Assert(Native.GetForegroundWindow() == handle, "foreign foreground");
                    Assert(host.Control.Running && !events.Skip(trace).Any(e => e.Event == "dispatch"), "late stop");
                    host.Control.Release += Observe;
                    long key = Stopwatch.GetTimestamp();
                    Keys(0x11, 0x12, 0x78);
                    await Until(() => Volatile.Read(ref cancelled) != 0 && events.Skip(trace).Any(e => e.Event == "stop"), "emergency stop");
                    await Task.Delay(180);
                    Assert(!events.Skip(trace).Any(e => e.Event == "dispatch") && JournalLines().Length == start,
                        "input after cancellation");
                    provider.Verify(1);
                    Console.WriteLine("Decision stop " + JsonSerializer.Serialize(new
                        { loaded, scale, round, ms = Stopwatch.GetElapsedTime(key, cancelled).TotalMilliseconds }));
                    return;
                }
                await Task.Delay(4);
            }
            Assert(!stop && !host.Control.Running && grants.Count == 4, "incomplete task " + host.LastMessage);
            provider.Verify(5);
            var log = JournalLines().Skip(start).ToArray();
            var routes = log.Where(l => l.StartsWith("route ")).Select(l => l.Split(' ')).ToArray();
            var effects = routes.Select(r => Stopwatch.GetElapsedTime(begin, long.Parse(r[5])).TotalMilliseconds).ToArray();
            var sequence = events.Skip(trace).ToArray();
            double[] Times(string key) => sequence.Where(e => e.Event == key).Select(e => e.Ms).ToArray();
            var dispatch = Times("dispatch");
            var decisions = Times("plan");
            var markedAt = Times("marker");
            Assert(markedAt.Length == 4 && markedAt.Zip(dispatch).All(p => frames.Any(ms =>
                ms > p.First && ms < p.Second)), "no marker frame before input");
            var checkedAt = Times("task-verified").Single();
            if (expectStatus) Assert(Times("verified").Length == 4, "unverified intermediate steps");
            Assert(log.Length == 5 && log[^1] == "itinerary complete" && effects.Length == 4 && routes.All(r => r[2] == r[3]) &&
                dispatch.Length == 4 && decisions.Length == 5 && checkedAt > effects.Last(), "incorrect or extra input");
            var intervals = frames.Zip(frames.Skip(1), (a, b) => b - a).ToArray();
            Console.WriteLine("Decision timing " + JsonSerializer.Serialize(new
            {
                loaded, scale, round, expectStatus, render, grants, markedAt, dispatch, effects, decisions, checkedAt,
                inspections = Times("inspect-controls").Length, results = Times("result-as-view").Length, frames = intervals.Length,
                longFrames = intervals.Count(d => d > 25), worst = intervals.DefaultIfEmpty().Max()
            }));
        }
        finally
        {
            host.Control.Release -= Observe;
            CompositionTarget.Rendering -= Frame;
            CompositionTarget.Rendering -= Paint;
            host.Command(LocalCommand.End);
            await Task.Delay(120);
        }
    }
}
