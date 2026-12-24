using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Opt-in live Paint drawing verification on a fresh blank canvas.
    // Never sends any geometry hints or oracle criteria to the model.
    static async Task PaintDrawTrial(string prompt)
    {
        var root = Directory.CreateDirectory(Path.Combine(Output, "paint-draw")).FullName;
        var file = new OptionsFile(Path.Combine(root, "profile-" + Guid.NewGuid().ToString("N")[..8]));
        file.Save(new Options
        {
            Cloud = new(true, Model.Terra),
            Limits = new(Session: .40m, Month: 1.00m),
            Vision = new(),
            Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) }
        });
        const int width = 800, height = 560;
        var canvasPath = Path.Combine(root, $"Canvas-{Guid.NewGuid():N}"[..15] + ".png");
        var white = Enumerable.Repeat(0xFFFFFF, width * height).ToArray();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgr32, null, white, width * 4)));
        using (var fs = File.Create(canvasPath)) encoder.Save(fs);

        var existing = Process.GetProcessesByName("mspaint").Select(p => p.Id).ToHashSet();
        using var launch = Process.Start(new ProcessStartInfo("mspaint.exe") { UseShellExecute = true, ArgumentList = { canvasPath } });
        bool Fresh(Process p) => !existing.Contains(p.Id) && p.MainWindowHandle != 0 &&
            p.MainWindowTitle.StartsWith(Path.GetFileNameWithoutExtension(canvasPath), StringComparison.OrdinalIgnoreCase);
        await Until(() => Process.GetProcessesByName("mspaint").Any(Fresh), "paint canvas window", 15000);
        using var app = Process.GetProcessesByName("mspaint").Single(Fresh);
        var hwnd = app.MainWindowHandle;
        var pid = app.Id;
        bool OwnDocument() => Native.Pid(hwnd) == pid &&
            Native.Title(hwnd).TrimStart('*').StartsWith(Path.GetFileNameWithoutExtension(canvasPath), StringComparison.OrdinalIgnoreCase);
        bool Owned() => OwnDocument() && Native.GetForegroundWindow() == hwnd;

        host = new Desktop(file, () => { }, id => id == pid && Owned(), devices: false);
        var proxy = new OptionsFile(OptionsFile.Home).Load().Cloud.NetworkProxy();
        using var wire = new Wire();
        using var provider = new ProviderConnection(host.Book, proxy);
        var client = new SplitClient("live", provider, wire, Owned);
        host.SimulatedProvider = client;
        var sw = Stopwatch.StartNew();
        host.Trace += name => Console.WriteLine($"+{sw.ElapsedMilliseconds} {name}");
        try
        {
            host.Start();
            await Task.Delay(1500);
            var work = host.Screen.Work;
            if (OwnDocument()) Native.SetWindowPos(hwnd, 0, work.Left + 20, work.Top + 20,
                Math.Min(1280, work.Width - 40), Math.Min(940, work.Height - 40), 0x14);
            if (OwnDocument() && !Owned())
            {
                if (!Native.SetForegroundWindow(hwnd))
                    await Task.Run(() => Accessible.RequestFocus(hwnd, OwnDocument));
                await Task.Delay(250);
            }
            Assert(Owned(), "paint window lost focus");
            host.Activate();
            await Task.Delay(600);

            async Task<Vision.LocalFrame> CaptureFrame()
            {
                for (int i = 0; i < 10 && Owned(); i++)
                {
                    if (host.Workspace.Identify(hwnd) is { } w &&
                        host.Capture.Take(host.Screen, default, w) is { } frame) return frame;
                    await Task.Delay(150);
                }
                throw new InvalidOperationException("No visible paint frame");
            }

            using var before = await CaptureFrame();
            var area = Native.ClientArea(hwnd)!.Value.Clip(before.Screen.Bounds);
            Console.WriteLine($"task {prompt}");
            sw.Restart();
            host.Submit(prompt);
            await Until(() => !host.Control.Running || host.Pending != null, "paint draw completion", 90_000);
            Console.WriteLine($"Result ({sw.ElapsedMilliseconds} ms) {host.LastMessage}");
            Assert(host.Pending == null, "unexpected approval: " + host.LastMessage);

            using var after = await CaptureFrame();
            int changed = 0;
            // Measure changed pixels in the lower canvas area (below ribbon).
            int top = area.Top + area.Height / 4;
            for (int y = top; y < area.Bottom - 40; y += 2)
                for (int x = area.Left + 20; x < area.Right - 20; x += 2)
                {
                    int ib = (y - before.Screen.Bounds.Top) * before.Stride + 4 * (x - before.Screen.Bounds.Left);
                    int ia = (y - after.Screen.Bounds.Top) * after.Stride + 4 * (x - after.Screen.Bounds.Left);
                    int dr = Math.Abs(before.Data[ib + 2] - after.Data[ia + 2]);
                    int dg = Math.Abs(before.Data[ib + 1] - after.Data[ia + 1]);
                    int db = Math.Abs(before.Data[ib] - after.Data[ia]);
                    if (dr + dg + db >= 40) changed++;
                }
            var outPng = Path.Combine(root, "result.jpg");
            File.WriteAllBytes(outPng, after.Overview(1280));
            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"PAINT_DRAW changed_samples={changed} saved={outPng} calls={bill.Requests} usd={bill.Estimate} held={bill.Held}");
            Assert(changed >= 150, $"Too few painted pixels on canvas: {changed}");
        }
        finally
        {
            host.Command(LocalCommand.End);
            if (!app.HasExited) app.Kill();
        }
    }
}
