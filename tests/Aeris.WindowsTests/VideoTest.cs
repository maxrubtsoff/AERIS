using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows;
using Aeris.Cloud;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task VideoTest()
    {
        var (guard, _) = await SetCards();
        var live = new CloudSettings(Primary: Model.Luna, Video: true);
        bool refused = false;
        try { (host.Options with { Cloud = new CloudSettings(Enabled: false, Video: true) }).Validate(); }
        catch (FormatException) { refused = true; }
        Assert(refused && !host.VideoRunning, "incompatible video");
        (host.Options with { Cloud = new CloudSettings(Primary: Model.Luna, Video: true) }).Validate();
        var packets = new ConcurrentQueue<(long At, byte[] Frame)>();
        int requests = 0, answers = 0;
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, async (q, ct) =>
        {
            Interlocked.Increment(ref requests);
            if (q.Video == null || q.Model != Model.Live || q.Structured || q.Image != null || !CleanView(q.Text))
                throw new InvalidDataException("wrong receiver");
            await q.Video.Stream((packet, token) =>
            {
                token.ThrowIfCancellationRequested();
                using var json = JsonDocument.Parse(packet);
                var value = json.RootElement.GetProperty("realtimeInput").GetProperty("video");
                byte[] jpg = value.GetProperty("data").GetBytesFromBase64();
                if (value.GetProperty("mimeType").GetString() != "image/jpeg" || jpg[0] != 255 || jpg[1] != 216)
                    throw new InvalidDataException("bad live frame");
                packets.Enqueue((Environment.TickCount64, jpg));
                return Task.CompletedTask;
            }, ct);
            Interlocked.Increment(ref answers);
            return new Reply("Вижу учебный список.", new Usage(3090, 20, ImageInput: 3072, AudioOutput: 20));
        });
        int observed = 0;
        void Observe(string e) { if (e == "video-observation") observed++; }
        host.Trace += Observe;
        var local = host.Observer.Samples;
        await Until(() => host.Observer.Samples >= local + 3, "local capture");
        Assert(requests == 0 && !host.VideoRunning, "default screen streaming");
        host.Configure(host.Options with { Cloud = live, Vision = host.Options.Vision with { MaxPixels = 1920 } });
        await Until(() => packets.Count >= 2, "first video batch", 6500);
        Assert(host.VideoRunning && host.Icon.Live.Visibility == Visibility.Visible && !host.Icon.Recording.IsVisible, "indicators");
        Render(host.Icon, "live");
        await Until(() => observed == 1, "live description", 24000);
        Assert(answers == 1 && packets.Count >= Video.Frames, "missing screen input");
        var complete = packets.Take(Video.Frames).ToArray();
        Assert(complete.Zip(complete.Skip(1), (a, b) => b.At - a.At).All(ms => ms >= 975), "too many frames");
        host.Submit("Что было на видео?");
        Assert(host.LastMessage!.Contains("учебный список"), "missing model summary");
        var stats = await host.StatementAsync(Period.Session);
        Assert(stats.Items.Single().Model == Model.Live && stats.Estimate > 0, "missing video charge");
        string raw = await RawOcr(complete[0].Frame);
        Assert(raw.Contains("Harbor") && raw.Contains("24680") && CleanView(raw), "stream privacy " + raw);
        host.Panel.Hide();
        if (Display.All().Length > 1)
        {
            var next = Display.All()[1];
            Native.SetWindowPos(guard, 0, next.Work.Right - 710, next.Work.Top + 80, 0, 0, 5);
            host.Switch(next);
            int before = packets.Count;
            await Until(() => packets.Count >= before + 2, "second display video", 8000);
            foreach (var p in packets.Skip(before).ToArray())
            {
                string screen = await RawOcr(p.Frame);
                Assert(screen.Contains("OtherDisplay") && CleanView(screen, true), "wrong display " + screen);
            }
            host.Switch(Display.All()[0]);
        }
        host.Configure(host.Options with { Cloud = new() });
        await host.VideoFinished.WaitAsync(TimeSpan.FromSeconds(4));
        int frozen = packets.Count;
        local = host.Observer.Samples;
        await Task.Delay(1500);
        Assert(!host.VideoRunning && !host.Icon.Live.IsVisible && packets.Count == frozen && host.Observer.Samples > local,
            "stream continued or local capture stopped");
        var folder = Path.Combine(host.DataDirectory, "Archive");
        Assert(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder).Any(), "stream started video recording");
        await FocusFixture();
        int calls = requests;
        host.Configure(host.Options with { Cloud = live, Limits = new(Day: .000001m) });
        await Until(() => host.Pending != null, "limit before video");
        Assert(host.LastMessage!.Contains("кадров") && calls == requests && frozen == packets.Count, "limit charged early");
        host.Respond(host.Pending!.Id, false);
        await Until(() => !host.VideoRunning, "video refusal");
        Assert(calls == requests && !host.Control.Running, "paid after refusal");
        host.Configure(host.Options with { Cloud = new() });
        host.Configure(host.Options with { Cloud = live });
        await Until(() => host.Pending != null, "second limit prompt");
        long start = Environment.TickCount64;
        host.OnSpeech(new("onset", Start: start));
        host.Respond(host.Pending!.Id, true);
        await Task.Delay(350);
        Assert(host.Control.Reviewed && requests == calls && packets.Count == frozen, "video approved during speech");
        host.OnSpeech(new("noise", Start: start));
        await Until(() => packets.Count > frozen, "single video consent");
        Assert(requests == calls + 1, "video permission replay");
        host.Command(LocalCommand.Stop);
        await host.VideoFinished.WaitAsync(TimeSpan.FromSeconds(4));
        frozen = packets.Count;
        await Task.Delay(1400);
        Assert(host.Active && !host.VideoRunning && packets.Count == frozen && host.Observer.Running, "late video after stop");
        host.Trace -= Observe;
        host.Configure(host.Options with { Cloud = new(), Limits = new(), Vision = new() });
        await ClearCards();
        Console.WriteLine($"Video PASS: {complete.Length} frames over {complete[^1].At - complete[0].At} ms, mock Gemini, on/off, no mic, both monitors, limit, stop");
    }
}
