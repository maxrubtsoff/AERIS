using System.Diagnostics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Threading;
using Aeris.Cloud;
using Aeris.Speech;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task VoiceResponse(Dictation audio, int rounds, bool warm, bool active)
    {
        Assert(rounds > 0 && host.HotkeyReady && !host.Active, "initial state");
        audio.EnablePlanner();
        bool accelerated = host.Options.Voice.Recognizer == "auto";
        Assert(host.SpeechStatus.Contains("GigaAM") == accelerated, "requested speech path unavailable");
        await FocusFixture();
        PostMessageW(handle, 0x8066, 1, 0);
        await Until(() => Last == "measure True", "measurement mode");
        int toggled = 0, requests = 0;
        var pending = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            if (MeasuredStep(request) is { } step) return Task.FromResult(step);
            Interlocked.Increment(ref requests);
            return pending.Task;
        });
        host.SimulatedOnline = () => true;
        using var main = Process.GetCurrentProcess();
        using var worker = Process.GetProcessById(await audio.Meter());
        var destination = Path.Combine(Output, "voice-response.jsonl");
        File.WriteAllText(destination, "");
        static double Millis(long counter) => counter * (1000d / Stopwatch.Frequency);
        static double Now() => Millis(Stopwatch.GetTimestamp());
        void Log(object value)
        {
            string json = JsonSerializer.Serialize(value);
            File.AppendAllText(destination, json + "\n");
            Console.WriteLine("Voice timing " + json);
        }

        async Task Probe(string type, int number, bool loaded)
        {
            bool action = type == "filter", stop = type == "stop", on = toggled % 2 == 0;
            if (stop)
            {
                int next = requests + 1;
                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                host.Submit("Измени отбор тестовой таблицы на долги");
                await Until(() => requests == next, "no model request");
                Assert(host.Control.Running && host.Icon.Current == Pose.Work, "no work to cancel");
            }
            else
            {
                Assert(host.Icon.Current == Pose.Idle, "expected idle " + type);
                if (active) host.Activate();
            }
            string words = stop ? "Стоп." : active
                ? (!action ? "Который час?" : on ? "Включи фильтр." : "Выключи фильтр.")
                : (!action ? "Аэрис, который час?" : on ? "Аэрис, включи фильтр." : "Аэрис, выключи фильтр.");
            double stopCommand = 0, preview = 0;
            double first = 0, last = 0, onset = 0, paint = 0, vad = 0, final = 0, released = 0, spoken = 0;
            var flush = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            var milestones = new List<(string Label, double At)>();
            void Trace(string label) => milestones.Add((label, Now()));
            void Heard(SpeechEvent e)
            {
                switch (e.Event)
                {
                    case "signal": first = e.Start / 1000d; last = first + e.Position; break;
                    case "onset": onset = Now(); break;
                    case "vad-end": vad = e.Start / 1000d; break;
                    case "utterance":
                        var now = Now();
                        if (e.Final) final = now;
                        else if (e.Kind == "interrupt") preview = now;
                        if (stop && released == 0 && Commands.Normalize(e.Text ?? "") == "стоп") stopCommand = now;
                        break;
                    case "first-sample": spoken = e.Start / 1000d; break;
                }
            }
            async Task Flush()
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                var result = await Task.Run(DwmFlush);
                flush.TrySetResult(result == 0 ? Now() : -1);
            }
            void Rendered(object? sender, EventArgs args)
            {
                if (paint > 0 || onset <= 0 || host.Icon.Current != Pose.Hearing) return;
                paint = Now();
                _ = Flush();
            }
            void Released()
            {
                if (stop && !host.Control.Running && released == 0)
                {
                    released = Now();
                    Assert(stopCommand > 0, "cancel before stop recognition");
                }
            }
            host.VoiceEvent += Heard;
            host.Trace += Trace;
            host.Control.Release += Released;
            CompositionTarget.Rendering += Rendered;
            try
            {
                var response = await audio.Say(words, pace: true, measure: true, answer: !action && !stop);
                Assert(Commands.Normalize(response.Text ?? "") == Commands.Normalize(words), "transcript " + words);
                await Until(() => !host.Control.Running, "finish " + words, 4000);
                double composed = await flush.Task.WaitAsync(TimeSpan.FromSeconds(2));
                Assert(host.Active && first > 0 && onset >= first - 32 && onset < last && vad > last &&
                    final > vad && paint >= onset && composed >= paint, "speech or rendering clock");
                double? At(string name) => milestones.Where(m => m.Label == name).Select(m => (double?)(m.At - last)).FirstOrDefault();
                double? effect = null;
                if (action)
                {
                    var lines = JournalLines();
                    var expected = $"{++toggled} " + (on ? "1 Маяк" : "5 Штиль");
                    Assert(lines[^1] == expected && lines[^2].StartsWith("effect ") && At("verified") != null &&
                        milestones.Count(m => m.Label == "plan") == 1 && milestones.Count(m => m.Label == "dispatch") == 1,
                        "wrong or repeated effect " + host.LastMessage);
                    effect = Millis(long.Parse(lines[^2].Split(' ')[1])) - last;
                    Assert(effect >= At("dispatch") && effect <= At("verified"), "fixture timeline");
                }
                else if (stop)
                {
                    Assert(released >= stopCommand && At("stop") != null && !host.Input.Held &&
                        milestones.Count(m => m.Label == "stop") == 1, "missed or duplicate voice stop");
                    pending.TrySetResult(PlanReply(ActionRow(on ? "on" : "off", "Фильтр")));
                    await Task.Delay(170);
                    Assert(!host.Control.Running && At("dispatch") == null, "late input");
                }
                else Assert(spoken > final && host.LastMessage!.StartsWith("Сейчас "), "no first sample " + host.LastMessage);
                Assert(JournalLines().Count(l => l.StartsWith("effect ")) == toggled, "unrequested action");
                Log(new { type, loaded, number, accelerated, active,
                    preview = preview == 0 ? (double?)null : preview - last,
                    length = last - first, detect = onset - first, paint = paint - onset,
                    composed = composed - onset, segment = vad - last, decode = final - vad, final = final - last,
                    prepare = At("read-ahead"), plan = At("plan"), marker = At("marker"),
                    dispatch = At("dispatch"), effect, verified = At("verified"),
                    firstSample = spoken > 0 ? spoken - last : (double?)null,
                    cancel = stop ? released - last : (double?)null, localStop = stop ? released - stopCommand : (double?)null });
            }
            finally
            {
                host.VoiceEvent -= Heard;
                host.Trace -= Trace;
                host.Control.Release -= Released;
                CompositionTarget.Rendering -= Rendered;
                host.Command(LocalCommand.End);
                await Task.Delay(150);
            }
        }

        async Task Measure(string stage, int threads, Func<Task> run)
        {
            var samples = new List<double>();
            void Rendered(object? sender, EventArgs args) => samples.Add(Now());
            bool frames = stage is "steady" or "busy";
            var before = await Task.Run(() => Gpu(process: worker.Id));
            double cpu0 = main.TotalProcessorTime.TotalMilliseconds;
            double cpu1 = worker.TotalProcessorTime.TotalMilliseconds;
            var meter = Stopwatch.StartNew();
            using var cancel = new CancellationTokenSource();
            var load = Stress(threads, cancel.Token);
            if (frames) CompositionTarget.Rendering += Rendered;
            try { await run(); }
            finally
            {
                if (frames) CompositionTarget.Rendering -= Rendered;
                cancel.Cancel();
                await Task.WhenAll(load);
            }
            meter.Stop();
            main.Refresh();
            worker.Refresh();
            double divisor = meter.Elapsed.TotalMilliseconds * Environment.ProcessorCount / 100;
            var appCpu = (main.TotalProcessorTime.TotalMilliseconds - cpu0) / divisor;
            var speechCpu = (worker.TotalProcessorTime.TotalMilliseconds - cpu1) / divisor;
            var after = await Task.Run(() => Gpu(process: worker.Id));
            var dedicated = await Task.Run(() => Gpu("GPU Process Memory", "Dedicated Usage", worker.Id));
            var usage = after.Where(p => before.ContainsKey(p.Key)).Select(p => (double)CounterSample.Calculate(before[p.Key], p.Value))
                .DefaultIfEmpty(-1).Max();
            var gaps = samples.Zip(samples.Skip(1), (a, b) => b - a).Order().ToArray();
            Log(new { type = "load", stage, warm, threads, seconds = meter.Elapsed.TotalSeconds, appCpu, speechCpu,
                appMiB = main.WorkingSet64 / 1048576d, speechMiB = worker.WorkingSet64 / 1048576d,
                speechGpu = usage, speechVideoMiB = dedicated.Count == 0 ? -1 : dedicated.Values.Sum(v => v.RawValue) / 1048576d,
                intervals = gaps.Length, over25ms = gaps.Count(d => d > 25), p95 = gaps.Length == 0 ? 0 : gaps[(int)(.95 * gaps.Length)],
                worst = gaps.LastOrDefault() });
        }

        await Measure("idle", 0, () => audio.Silent(400));
        Assert(!host.Active && !host.Observer.Running && requests == 0, "idle work");
        host.Activate();
        await Measure("watch", 0, () => audio.Silent(400));
        Assert(host.Observer.Running && requests == 0, "observing triggered a request");
        host.Command(LocalCommand.End);
        await Task.Delay(200);
        foreach (var phase in new[] { "steady", "busy" })
        {
            bool loaded = phase == "busy";
            await Measure(phase, loaded ? Math.Clamp(Environment.ProcessorCount / 3, 1, 8) : 0, async () =>
            {
                for (int i = 0; i < rounds; i++)
                {
                    await Probe("filter", i, loaded);
                    await Probe("stop", i, loaded);
                    await Probe("time", i, loaded);
                }
            });
        }
        Assert(toggled == 2 * rounds && requests == toggled, "unexpected call or action counts");
        Console.WriteLine($"Voice response PASS: {toggled} verified, {requests} cancelled, {2 * rounds} first samples");
    }
}
