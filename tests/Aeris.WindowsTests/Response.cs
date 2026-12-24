using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    [DllImport("dwmapi")] static extern int DwmFlush();

    static Reply? MeasuredStep(Query request)
    {
        var q = PromptSnapshot.Read(request);
        return Commands.Normalize(q.Request) switch
        {
            "включи фильтр" => NamedControl(q, "on", "Фильтр"),
            "выключи фильтр" => NamedControl(q, "off", "Фильтр"),
            "измени отбор тестовой таблицы на долги" => null,
            _ => throw new InvalidOperationException(q.Request)
        };
    }

    static Task<long>[] Stress(int workers, CancellationToken stop) =>
        Enumerable.Range(0, workers).Select(i => Task.Factory.StartNew(() =>
        {
            var data = new byte[2560 * 1440];
            new Random(104 + i).NextBytes(data);
            long total = 0;
            while (!stop.IsCancellationRequested)
            {
                for (int j = 0; j < data.Length; j += 4) total += Math.Abs(data[j] - data[j + 1]);
            }
            return total;
        }, TaskCreationOptions.LongRunning)).ToArray();

    static async Task Response()
    {
        Assert(host.HotkeyReady && host.Icon.Current == Pose.Idle, "initial state");
        await FocusFixture();
        PostMessageW(handle, 0x8066, 1, 0);
        await Until(() => Last == "measure True", "measurement mode");
        var profile = new float[Speakers.Dimension];
        profile[0] = 1;
        var id = host.Voices.Save("Проба", [profile, profile, profile]);
        int toggled = 0;
        var output = new List<object>();
        using var process = Process.GetCurrentProcess();
        var dispatcher = Dispatcher.CurrentDispatcher;
        var samples = new List<long>();
        void Frame(object? source, EventArgs e) => samples.Add(Stopwatch.GetTimestamp());

        async Task ActionSample(bool loaded, int number)
        {
            Assert(JournalLines().Count(l => l.StartsWith("effect ")) == toggled, "extra action");
            Assert(host.Icon.Current == Pose.Idle && Native.GetForegroundWindow() == handle, "pose or foreground");
            var displayed = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Listening(object? sender, EventArgs args)
            {
                if (host.Icon.Current != Pose.Hearing) return;
                displayed.TrySetResult(Stopwatch.GetTimestamp());
            }
            CompositionTarget.Rendering += Listening;
            long first = 0, accepted = 0;
            try
            {
                await Task.Run(() =>
                {
                    first = Stopwatch.GetTimestamp();
                    dispatcher.InvokeAsync(() =>
                    {
                        host.OnSpeech(new("onset", Start: Environment.TickCount64));
                        accepted = Stopwatch.GetTimestamp();
                    }, DispatcherPriority.Send);
                });
                await displayed.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            finally { CompositionTarget.Rendering -= Listening; }
            var paint = Stopwatch.GetElapsedTime(first, await displayed.Task).TotalMilliseconds;
            var pose = Stopwatch.GetElapsedTime(first, accepted).TotalMilliseconds;
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            int hr = await Task.Run(DwmFlush);
            var composed = Stopwatch.GetElapsedTime(first).TotalMilliseconds;
            Assert(hr == 0 && host.Icon.Current == Pose.Hearing, "DWM");
            await Task.Delay(55);
            int previous = events.Count;
            bool on = (toggled & 1) == 0;
            string command = on ? "Аэрис, включи фильтр" : "Аэрис, выключи фильтр";
            timer.Restart();
            long begin = Stopwatch.GetTimestamp();
            host.OnSpeech(new("utterance", Text: command, Start: Environment.TickCount64,
                Embedding: profile, Final: true, Words: []));
            await Until(() => !host.Control.Running, "ready", 8000);
            var logged = events.Skip(previous).ToArray();
            Assert(logged.Count(e => e.Event == "plan") == 1 && logged.Count(e => e.Event == "dispatch") == 1 &&
                logged.Any(e => e.Event == "verified"),
                "unexpected act " + host.LastMessage);
            var journal = JournalLines();
            string expected = $"{++toggled} " + (on ? "1 Маяк" : "5 Штиль");
            Assert(journal[^1] == expected && journal.Count(l => l.StartsWith("effect ")) == toggled, "filter change");
            double effect = Stopwatch.GetElapsedTime(begin, long.Parse(journal[^2].Split(' ')[1])).TotalMilliseconds;
            double At(string step) => logged.Single(e => e.Event == step).Ms;
            Assert(effect > 0 && effect <= At("end"), "fixture clock");
            output.Add(new { type = "action", loaded, number, on, pose, paint, composed,
                plan = At("plan"), marker = At("marker"), dispatch = At("dispatch"), effect, verified = At("verified"), end = At("end") });
            host.Command(LocalCommand.End);
            await Task.Delay(120);
        }

        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            if (MeasuredStep(request) is { } step) return Task.FromResult(step);
            Interlocked.Increment(ref requests);
            return pending.Task;
        });

        async Task CancelSample(bool loaded, bool stalledWindow, int number)
        {
            var next = requests + 1;
            var mark = events.Count;
            if (stalledWindow)
            {
                PostMessageW(handle, 0x8065, 0, 0);
                await Until(() => Last == "window stalled", "hang fixture");
                host.Submit((toggled & 1) == 0 ? "Включи фильтр" : "Выключи фильтр");
                await Task.Delay(105);
                Assert(Last == "window stalled" && requests < next, "no active delay");
            }
            else
            {
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                host.Submit("Измени отбор тестовой таблицы на долги");
                await Until(() => requests == next, "mock request");
            }
            Assert(host.Control.Running && !events.Skip(mark).Any(e => e.Event == "dispatch"), "nothing to cancel");
            long cancelled = 0;
            void Observe()
            {
                if (!host.Control.Running) Interlocked.CompareExchange(ref cancelled, Stopwatch.GetTimestamp(), 0);
            }
            host.Control.Release += Observe;
            var before = Stopwatch.GetTimestamp();
            try
            {
                Keys(0x11, 0x12, 0x78);
                await Until(() => Volatile.Read(ref cancelled) != 0 && events.Skip(mark).Any(e => e.Event == "stop"), "hotkey");
            }
            finally { host.Control.Release -= Observe; }
            double stop = Stopwatch.GetElapsedTime(before, cancelled).TotalMilliseconds;
            if (stalledWindow)
            {
                Assert(Last == "window stalled", "stop blocked by window");
                await Until(() => Last == "window responsive", "hang cleared");
            }
            else pending.TrySetResult(PlanReply(ActionRow((toggled & 1) == 0 ? "on" : "off", "Фильтр")));
            await Task.Delay(150);
            Assert(!host.Control.Running && host.Active && !events.Skip(mark).Any(e => e.Event == "dispatch") &&
                JournalLines().Count(l => l.StartsWith("effect ")) == toggled, "late input");
            output.Add(new { type = "cancel", loaded, stalledWindow, number, stop });
            host.Command(LocalCommand.End);
            await Task.Delay(90);
        }

        foreach (bool loaded in new[] { false, true })
        {
            var prior = await Task.Run(() => Gpu());
            using var cancel = new CancellationTokenSource();
            int workers = loaded ? Math.Clamp(Environment.ProcessorCount / 3, 1, 8) : 0;
            var load = Stress(workers, cancel.Token);
            samples.Clear();
            CompositionTarget.Rendering += Frame;
            var meter = Stopwatch.StartNew();
            double cpuStart = process.TotalProcessorTime.TotalMilliseconds;
            try
            {
                for (int i = 0; i < 13; i++) await ActionSample(loaded, i);
                Assert(requests == (loaded ? 8 : 0), "unexpected stalled request");
                for (int i = 0; i < 8; i++)
                {
                    await CancelSample(loaded, false, i);
                    await CancelSample(loaded, true, i);
                }
            }
            finally
            {
                CompositionTarget.Rendering -= Frame;
                cancel.Cancel();
                await Task.WhenAll(load);
            }
            process.Refresh();
            double cpu = (process.TotalProcessorTime.TotalMilliseconds - cpuStart) * 100 /
                (meter.Elapsed.TotalMilliseconds * Environment.ProcessorCount);
            var later = await Task.Run(() => Gpu());
            var dedicated = await Task.Run(() => Gpu("GPU Process Memory", "Dedicated Usage"));
            double gpu = later.Where(p => prior.ContainsKey(p.Key)).Select(p => (double)CounterSample.Calculate(prior[p.Key], p.Value))
                .DefaultIfEmpty(-1).Max();
            var intervals = samples.Zip(samples.Skip(1), (a, b) => Stopwatch.GetElapsedTime(a, b).TotalMilliseconds)
                .Where(x => x > 0).Order().ToArray();
            Assert(intervals.Length > 10, "render events");
            var stats = new { type = "load", loaded, workers, cpu, gpu, workingMiB = process.WorkingSet64 / 1048576d,
                dedicatedMiB = dedicated.Count == 0 ? -1 : dedicated.Values.Sum(v => v.RawValue) / 1048576d,
                frames = intervals.Length, median = intervals[intervals.Length / 2], p95 = intervals[(int)(.95 * intervals.Length)],
                worst = intervals[^1], longFrames = intervals.Count(d => d > 25) };
            output.Add(stats);
            Console.WriteLine("System " + JsonSerializer.Serialize(stats));
        }
        Assert(toggled == 26 && requests == 16 && JournalLines().Count(l => l.StartsWith("effect ")) == toggled, "effects");
        File.WriteAllText(Path.Combine(Output, "response.json"), JsonSerializer.Serialize(output,
            new JsonSerializerOptions { WriteIndented = true }));
        host.Voices.Delete(id);
        host.SimulatedProvider = null;
        Console.WriteLine("Response PASS: 26 changes, 16 delayed replies, 16 unresponsive windows, no input after stop");
    }
}
