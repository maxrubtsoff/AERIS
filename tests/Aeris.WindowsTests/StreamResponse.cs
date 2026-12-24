using System.Diagnostics;
using System.Text.Json;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task StreamResponse()
    {
        await FocusFixture();
        PostMessageW(handle, 0x8066, 1, 0);
        await Until(() => Last == "measure True", "measurement mode");
        var profile = new float[Speakers.Dimension];
        profile[0] = 1;
        var unknown = new float[Speakers.Dimension];
        unknown[1] = 1;
        var id = host.Voices.Save("Проба", [profile, profile, profile]);
        using var process = Process.GetCurrentProcess();
        var rows = new List<object>();
        int changes = 0;
        int Effects() => JournalLines().Count(l => l.StartsWith("effect "));
        long Start()
        {
            long t = Environment.TickCount64;
            host.OnSpeech(new("onset", Start: t));
            Assert(host.Icon.Current == Pose.Hearing, "listening");
            return t;
        }
        void Say(long start, bool final, string command, bool foreign = false) =>
            host.OnSpeech(new("utterance", Text: command, Start: start, Final: final,
                Embedding: foreign ? unknown : profile, Words: []));
        bool Seen(int offset, string signal) => events.Skip(offset).Any(e => e.Event == signal);

        // Counterbalance starting state and order. The only difference is whether ASR
        // supplied a usable intermediate transcript 450 ms before the final one.
        for (int i = 0; i < 28; i++)
        {
            bool early = i % 4 is 1 or 2;
            bool on = (changes & 1) == 0;
            string prefix = on ? "Аэрис, включи" : "Аэрис, выключи";
            Assert(Native.GetForegroundWindow() == handle && !host.Active, "initial window");
            host.Activate();
            int mark = events.Count;
            var samples = host.Observer.Samples;
            long allocated = GC.GetTotalAllocatedBytes();
            var cpuAt = process.TotalProcessorTime;
            timer.Restart();
            long start = Start();
            if (early) Say(start, false, prefix);
            await Task.Delay(450);
            bool prepared = Seen(mark, "read-ahead");
            bool observed = host.Observer.Samples > samples;
            Assert(changes == Effects() && !host.Control.Running && !Seen(mark, "dispatch"), "premature action");
            var first = Stopwatch.GetTimestamp();
            double finalAt = timer.Elapsed.TotalMilliseconds;
            Say(start, true, prefix + " фильтр");
            await Until(() => !host.Control.Running, "finish", 6500);
            var cpu = (process.TotalProcessorTime - cpuAt).TotalMilliseconds;
            double mib = (GC.GetTotalAllocatedBytes() - allocated) / 1048576d;
            var journal = JournalLines();
            var expected = $"{++changes} " + (on ? "1 Маяк" : "5 Штиль");
            Assert(journal[^1] == expected && Effects() == changes, "unexpected change " + host.LastMessage);
            double At(string step) => events.Skip(mark).Single(e => e.Event == step).Ms - finalAt;
            var effect = Stopwatch.GetElapsedTime(first, long.Parse(journal[^2].Split(' ')[1])).TotalMilliseconds;
            Assert(effect > 0 && effect <= At("end"), "effect clock");
            var used = Seen(mark, "used-early-read");
            Assert(!used || prepared && early, "preparation source");
            rows.Add(new { i, early, on, observed, prepared, used, cpu, mib, finalAt, effect,
                ready = prepared ? At("read-ahead") + finalAt : 0, dispatch = At("dispatch"),
                verified = At("verified"), end = At("end") });
            host.Command(LocalCommand.End);
            await Task.Delay(105);
        }
        File.WriteAllText(Path.Combine(Output, "stream.json"), JsonSerializer.Serialize(rows));
        Assert(events.Count(e => e.Event == "used-early-read") >= 10, "missing preparation");

        int step = events.Count;
        var when = Start();
        Say(when, false, "Аэрис, включи", true);
        Say(when, true, "Аэрис, включи фильтр", true);
        await Task.Delay(260);
        Assert(!host.Active && !Seen(step, "read-ahead") && changes == Effects(), "unknown speaker");
        async Task<long> Prepare(string text = "Аэрис, включи")
        {
            step = events.Count;
            long stamp = Start();
            Say(stamp, false, text);
            await Until(() => Seen(step, "read-ahead"), "missing early scan");
            Assert(!host.Control.Running && changes == Effects(), "step on partial");
            return stamp;
        }
        async Task Finish(long stamp, string final, bool manual = false)
        {
            Say(stamp, true, final);
            await Until(() => !host.Control.Running, "end of changed task");
            Assert(!Seen(step, "used-early-read"), "stale preparation");
            if (final.Contains("не включай")) Assert(!Seen(step, "begin"), "negation sent to planner");
            Assert(Effects() == changes && (manual || !Seen(step, "dispatch")), "unexpected duplicate");
            host.Command(LocalCommand.End);
            await Task.Delay(100);
        }

        when = await Prepare();
        await Finish(when, "Аэрис, не включай фильтр");
        when = await Prepare();
        PostMessageW(handle, 0x8051, 0, 0);
        await Until(() => Effects() == changes + 1, "manual completion");
        changes++;
        await Finish(when, "Аэрис, включи фильтр");
        when = await Prepare("Аэрис, выключи");
        Assert(Native.GetForegroundWindow() == handle, "fixture only");
        Keys(0x87);
        await Task.Delay(75);
        changes++;
        await Finish(when, "Аэрис, выключи фильтр", true);
        when = await Prepare();
        // Deliver an old result while the dispatcher still cannot run the queued Stop handler.
        using var release = new ManualResetEventSlim();
        long cancelled = 0;
        void Observe()
        {
            Interlocked.CompareExchange(ref cancelled, Stopwatch.GetTimestamp(), 0);
            release.Set();
        }
        host.Control.Release += Observe;
        long stop = Stopwatch.GetTimestamp();
        try
        {
            Keys(0x11, 0x12, 0x78);
            Assert(release.Wait(1000), "independent input pump");
        }
        finally { host.Control.Release -= Observe; }
        Say(when, true, "Аэрис, включи фильтр");
        Assert(!Seen(step, "begin") && !host.Control.Running, "late phrase revived stopped task");
        await Until(() => Seen(step, "stop"), "hotkey between transcripts");
        double reaction = Stopwatch.GetElapsedTime(stop, cancelled).TotalMilliseconds;
        await Finish(when, "Аэрис, включи фильтр");
        when = await Prepare();
        host.Command(LocalCommand.End);
        await Finish(when, "Аэрис, включи фильтр");
        Assert(!host.Active && host.History.Count == 0, "ended session");
        when = await Prepare();
        PostMessageW(handle, 0x8052, 0, 0);
        await Task.Delay(130);
        Say(when, true, "Аэрис, включи фильтр");
        await Until(() => !host.Control.Running, "refresh after changed data");
        Assert(Seen(step, "read-replaced") && events.Skip(step).Count(e => e.Event == "dispatch") == 1 &&
            Effects() == ++changes && Last == changes + " 1 Маяк", "outdated context used or step duplicated");
        host.Command(LocalCommand.End);
        await Task.Delay(100);
        var settings = host.Options;
        host.Configure(settings with { Tools = [Tool.Input] });
        step = events.Count;
        when = Start();
        Say(when, false, "Аэрис, включи");
        await Task.Delay(480);
        Assert(host.Active && !Seen(step, "read-ahead") && changes == Effects(), "automation disabled");
        host.Command(LocalCommand.End);
        host.Configure(settings);
        host.Voices.Delete(id);
        Console.WriteLine($"Stream PASS: 28 switched, stale speech blocked, manual, rights, stop observed {reaction:F2} ms");
    }
}
