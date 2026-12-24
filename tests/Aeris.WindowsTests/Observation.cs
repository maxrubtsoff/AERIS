using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Activity(int mode)
    {
        int n = JournalLines().Length;
        PostMessageW(handle, 0x8063, mode, 0);
        await Until(() => JournalLines().Skip(n).Contains("activity " + mode), "activity " + mode);
    }

    static Dictionary<string, CounterSample> Gpu(string category = "GPU Engine", string counter = "Utilization Percentage",
        int? process = null)
    {
        var result = new Dictionary<string, CounterSample>();
        try
        {
            var data = new PerformanceCounterCategory(category).ReadCategory()[counter];
            if (data != null)
                foreach (InstanceData instance in data.Values)
                    if (instance.InstanceName.StartsWith($"pid_{process ?? Environment.ProcessId}_"))
                        result[instance.InstanceName] = instance.Sample;
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Console.WriteLine("No GPU counters available"); }
        return result;
    }

    static async Task ObserveProfiles()
    {
        using var process = Process.GetCurrentProcess();
        host.Switch(Display.All()[0]);
        int cloud = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            Interlocked.Increment(ref cloud);
            throw new InvalidOperationException("unexpected model");
        });
        var measurements = new List<object>();
        foreach (var mode in Enum.GetValues<ObservationMode>())
        {
            var options = new VisionSettings(mode, MaxFps: 7, DurationSeconds: 20, MemoryMiB: 12);
            host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
                Vision = options, Cloud = new CloudSettings(), Recording = new(), Exclusions = [] });
            await Scene(0x8063, 0, "activity 0");
            var log = new ConcurrentQueue<(long At, ulong Stamp, long Finished)>();
            void Sample(long at, ulong stamp) => log.Enqueue((at, stamp, Environment.TickCount64));
            host.Observer.Sample += Sample;
            host.Activate();
            await Until(() => log.Count >= 3, "observer warm up");
            await Task.Delay(1800);
            var prior = await Task.Run(() => Gpu());
            process.Refresh();
            double cpuStart = process.TotalProcessorTime.TotalMilliseconds;
            long idle = Environment.TickCount64;
            await Task.Delay(2450);
            long idleEnd = Environment.TickCount64;
            var notices = new List<object>();
            async Task Pulse(int id)
            {
                var old = log.Last().Stamp;
                long begin = Environment.TickCount64;
                await Activity(id);
                await Task.Delay(330);
                long until = Environment.TickCount64;
                await Activity(5);
                await Task.Delay(450);
                string digits = (id + 18).ToString();
                var hit = log.FirstOrDefault(e => e.At >= begin && e.At < until && e.Stamp != old);
                bool read = host.Observer.Memory.Recall("уведомление " + digits, host.Screen.Handle)?.Summary.Contains(digits + " мест") == true;
                notices.Add(new { id, duration = until - begin, seen = hit.At > 0, read,
                    ms = hit.At > 0 ? hit.At - begin : -1, finished = hit.At > 0 ? hit.Finished - begin : -1 });
            }
            await Pulse(10);
            long motion = Environment.TickCount64;
            await Activity(2);
            await Task.Delay(1840);
            await Activity(3);
            await Task.Delay(1830);
            await Activity(4);
            long motionEnd = Environment.TickCount64;
            await Task.Delay(350);
            await Pulse(11);
            await Task.Delay(1650);
            long quiet = Environment.TickCount64;
            await Task.Delay(2340);
            long quietEnd = Environment.TickCount64;
            await Pulse(12);
            long end = Environment.TickCount64;
            process.Refresh();
            double cpu = (process.TotalProcessorTime.TotalMilliseconds - cpuStart) * 100 / (Environment.ProcessorCount * (end - idle));
            var samples = log.ToArray();
            var later = await Task.Run(() => Gpu());
            var dedicated = await Task.Run(() => Gpu("GPU Process Memory", "Dedicated Usage"));
            double gpu = later.Where(p => prior.ContainsKey(p.Key)).Select(p => (double)CounterSample.Calculate(prior[p.Key], p.Value))
                .DefaultIfEmpty(-1).Max();
            double Fps(long from, long to) => samples.Count(e => e.At >= from && e.At < to) * 1000d / (to - from);
            var changes = samples.Where(e => e.At >= motion && e.At < motionEnd).Select(e => e.Stamp).Distinct().Count();
            var data = new { mode = mode.ToString(), idle = Fps(idle, idleEnd), active = Fps(motion, motionEnd), quiet = Fps(quiet, quietEnd),
                changes, notices, cpu, gpu, workingMiB = process.WorkingSet64 / 1048576d,
                dedicatedMiB = dedicated.Count == 0 ? -1 : dedicated.Values.Sum(v => v.RawValue) / 1048576d,
                memoryBytes = host.Observer.Memory.Bytes, cloud };
            measurements.Add(data);
            Console.WriteLine("Observation " + JsonSerializer.Serialize(data));
            Assert(data.active > 0 && data.idle > 0 && data.quiet > 0 && cloud == 0 && data.memoryBytes <= 12 * 1048576, "profile bounds");
            if (mode == ObservationMode.Manual) Assert(data.active <= options.MaxFps + .5, "manual limit");
            else Assert(data.active > data.idle && data.active > data.quiet, "adaptive fps");
            host.Command(LocalCommand.End);
            host.Observer.Sample -= Sample;
            long stopped = host.Observer.Samples;
            await Task.Delay(250);
            Assert(stopped == host.Observer.Samples && host.Observer.Memory.Bytes == 0, "capture after end");
        }
        host.SimulatedProvider = null;
        File.WriteAllText(Path.Combine(Output, "observation.json"), JsonSerializer.Serialize(measurements, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("Observation PASS: profiles, no cloud, bounded memory and end");
    }
}
