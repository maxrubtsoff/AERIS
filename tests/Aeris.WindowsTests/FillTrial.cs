using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Test-only fixture and pixel oracle. No geometry is passed to the planner.
    static async Task FillTrial(string root, OptionsFile file, string mode)
    {
        const int width = 640, height = 400;
        var path = Path.Combine(root, $"Trial-{Guid.NewGuid():N}"[..14] + ".png");
        var data = Enumerable.Repeat(0xFFFFFF, width * height).ToArray();
        for (int y = 80; y < 320; y++)
            for (int x = 200; x < 440; x++)
                if (y < 90 || y >= 310 || x < 210 || x >= 430) data[y * width + x] = 0xfff200;
        var points = Enumerable.Range(0, 10).Select(i =>
        {
            double angle = i * Math.PI / 5, r = i % 2 == 0 ? 56 : 24;
            return new Pixel(110 + (int)(r * Math.Sin(angle)), 145 - (int)(r * Math.Cos(angle)));
        }).ToArray();
        for (int y = 80; y < 210; y++)
            for (int x = 50; x < 170; x++)
            {
                bool inside = false;
                for (int i = 0; i < points.Length; i++)
                {
                    var a = points[i];
                    var b = points[(i + 1) % points.Length];
                    if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (double)(b.Y - a.Y) + a.X)
                        inside = !inside;
                }
                if (inside) data[y * width + x] = 0x3f48cc;
            }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96,
            PixelFormats.Bgr32, null, data, width * 4)));
        using (var output = File.Create(path)) png.Save(output);
        var existing = Process.GetProcessesByName("mspaint").Select(p => p.Id).ToHashSet();
        using var launch = Process.Start(new ProcessStartInfo("mspaint.exe") { UseShellExecute = true, ArgumentList = { path } });
        bool Fresh(Process p) => !existing.Contains(p.Id) && p.MainWindowHandle != 0 &&
            p.MainWindowTitle.StartsWith(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
        await Until(() => Process.GetProcessesByName("mspaint").Any(Fresh), "test document", 15000);
        using var app = Process.GetProcessesByName("mspaint").Single(Fresh);
        var hwnd = app.MainWindowHandle;
        var pid = app.Id;
        bool OwnDocument() => Native.Pid(hwnd) == pid &&
            Native.Title(hwnd).TrimStart('*').StartsWith(Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase);
        bool Owned() => OwnDocument() && Native.GetForegroundWindow() == hwnd;
        host = new Desktop(file, () => { }, id => id == pid && Owned(), devices: false);
        var steps = new List<string>();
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
            Assert(Owned(), "test document lost focus");
            host.Activate();
            await Task.Delay(600);
            async Task<Vision.LocalFrame> Capture()
            {
                for (int i = 0; i < 10 && Owned(); i++)
                {
                    if (host.Workspace.Identify(hwnd) is { } window &&
                        host.Capture.Take(host.Screen, default, window) is { } frame) return frame;
                    await Task.Delay(150);
                }
                throw new InvalidOperationException("No visible test frame");
            }
            using var before = await Capture();
            var area = Native.ClientArea(hwnd)!.Value.Clip(before.Screen.Bounds);
            int Read(Aeris.Vision.LocalFrame frame, int x, int y)
            {
                int i = (y - frame.Screen.Bounds.Top) * frame.Stride + 4 * (x - frame.Screen.Bounds.Left);
                return frame.Data[i + 2] << 16 | frame.Data[i + 1] << 8 | frame.Data[i];
            }
            Box box = default;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                int start = -1;
                for (int x = area.Left; x < area.Right; x++)
                {
                    if (Read(before, x, y) != 0xfff200) { start = -1; continue; }
                    if (start < 0) start = x;
                    int side = x - start + 1;
                    if (side > Math.Max(box.Width, 90) && y + side < area.Bottom &&
                        Read(before, start, y + side - 1) == 0xfff200 && Read(before, x, y + side - 1) == 0xfff200 &&
                        Read(before, start + side / 2, y + side / 2) == 0xffffff)
                        box = new(start, y, x + 1, y + side);
                }
            }
            Assert(box.Width >= 90 && Owned(), "square unavailable");
            (int Count, double X, double Y) Star(Vision.LocalFrame frame)
            {
                long sx = 0, sy = 0;
                int count = 0;
                for (int y = box.Top; y < box.Bottom; y++)
                    for (int x = Math.Max(area.Left, box.Left - box.Width * 3 / 4); x < box.Left; x++)
                        if (Read(frame, x, y) == 0x3f48cc) { count++; sx += x; sy += y; }
                Assert(count > 200, "missing star");
                return (count, (double)sx / count, (double)sy / count);
            }
            var initial = Star(before);
            int sx = (int)initial.X, sy = (int)initial.Y, sr = box.Width * 27 / 100;
            string Point(int x, int y) => $"{(x - area.Left) * 1000 / area.Width},{(y - area.Top) * 1000 / area.Height}";
            Reply Act(string action, string target, string value = "", bool complete = false) =>
                PlanReply(new { action, target, value, expect = "visual", complete, risk = "low", effect = "local", reason = "Правка" });
            await Exercise(mode, Owned, ["Залей внутреннюю часть квадрата синим. Рамку и фон оставь как есть.",
                "Опусти синюю звезду чуть пониже. Если она останется выше нижнего края квадрата, оставь так. Иначе отмени перемещение."],
                [[Act("click", "Заливка"), Act("click", "Индиго"),
                    Act("tap", "#FFFFFF", Point(box.Center.X, box.Center.Y), true)],
                 [Act("select", "Выбрать"),
                    Act("drag", "выделение", $"{Point(sx - sr, sy - sr)} {Point(sx + sr, sy + sr)}"),
                    Act("drag", "звезда", $"{Point(sx, sy)} {Point(sx, sy + box.Width / 6)}"),
                    Act("tap", "холст", Point(box.Center.X, box.Center.Y)),
                    Act("key", "ctrl+z"),
                    Act("key", "ctrl+y", complete: true)]], steps.Add, compareSizes: true);
            if (mode == "probe") return;
            Assert(Owned(), "window changed");
            using var after = await Capture();
            Assert(before.Screen == after.Screen && Native.ClientArea(hwnd)!.Value.Clip(after.Screen.Bounds) == area, "moved");
            int blue = 0, inside = 0, changed = 0, outside = 0;
            int extra = box.Width / 10;
            for (int y = box.Top - extra; y < box.Bottom + extra; y++)
                for (int x = box.Left - extra; x < box.Right + extra; x++)
                {
                    if (!area.Contains(new Pixel(x,y))) continue;
                    int old = Read(before,x,y), now = Read(after,x,y);
                    if (x >= box.Left + extra && x < box.Right - extra && y >= box.Top + extra && y < box.Bottom - extra)
                    {
                        inside++;
                        if ((now & 255) > 125 && (now & 255) > (now >> 16) + 60 && (now & 255) > (now >> 8 & 255) + 25) blue++;
                    }
                    else if (old == 0xfff200 || !box.Contains(new Pixel(x,y)) && old == 0xffffff)
                    {
                        outside++;
                        if (old != now) changed++;
                    }
                }
            Console.WriteLine($"Blue {blue}/{inside}, frame and surroundings changed {changed}/{outside}");
            var actual = Star(after);
            bool filled = inside > 0 && blue > .96 * inside && outside > 0 && changed < .02 * outside;
            bool moved = actual.Y > initial.Y + 3 && Math.Abs(actual.X - initial.X) < 3 &&
                Math.Abs(actual.Count - initial.Count) < .02 * initial.Count;
            Console.WriteLine($"filled={filled} star={initial} -> {actual} moved={moved}");
            if (mode == "oracle" && !moved)
            {
                var window = host.Workspace.Identify(hwnd)!;
                var state = await Task.Run(() => Inspection.Read(window, host.Screen, default));
                var select = state.Elements.Single(e => e.Kind == "RadioButton" && e.Label == "Выбрать");
                var permit = await host.Control.WaitAsync(host.Control.Begin());
                bool Scope(Pixel p) => Owned() && area.Contains(p) && Native.TopAt(p) == hwnd;
                async Task Drag(Pixel start, Pixel end)
                {
                    // Same path as Input.Drag. Distinguish an untouched button from a partial drag.
                    async Task<Dispatch> Attempt(Pixel from)
                    {
                        var path = Enumerable.Range(0, 17).Select(i => new Pixel(
                            from.X + (end.X - from.X) * i / 16, from.Y + (end.Y - from.Y) * i / 16)).ToArray();
                        var sent = await host.Input.TracePath(permit, hwnd, path, Scope, drawing: false);
                        Console.WriteLine($"input drag {from} -> {end} cursor={Native.Cursor()} {sent}");
                        return sent;
                    }
                    var result = await Attempt(start);
                    var from = start;
                    for (int i = 0; i < 3 && result == Dispatch.Blocked; i++)
                    {
                        var p = Native.Cursor();
                        if (p == from || Math.Abs(p.X - from.X) > 1 || Math.Abs(p.Y - from.Y) > 1) break;
                        from = new(2 * from.X - p.X, 2 * from.Y - p.Y);
                        result = await Attempt(from);
                    }
                    Assert(result == Dispatch.Submitted, "drag failed");
                    await Task.Delay(350);
                }
                Console.WriteLine($"UIA selected {select.Selected}, " + string.Join(", ",
                    state.Elements.Where(f => f.Kind == "Group").Select(f => f.Label)));
                if (!state.Elements.Any(f => f.Label.Contains("Выделение на холсте")))
                {
                    var tool = new Pixel(select.Rect.Center.X, select.Rect.Top + 8);
                    Assert(host.Input.Click(permit, hwnd, tool, () => Scope(tool)) == Dispatch.Submitted, "selection");
                    await Task.Delay(350);
                }
                var updated = await Task.Run(() => Inspection.Read(window, host.Screen, default));
                Console.WriteLine(string.Join(", ", updated.Elements.Where(f => f.Selected == true || f.Kind == "Group").Select(f => f.Label)));
                Assert(updated.Elements.Any(f => f.Label.Contains("Выделение на холсте")), "selection inactive");
                int x = (int)initial.X, y = (int)initial.Y, r = box.Width * 27 / 100;
                await Drag(new(x - r, y - r), new(x + r, y + r));
                await Drag(new(x, y), new(x, y + box.Width / 6));
                Assert(host.Input.Click(permit, hwnd, box.Center, () => Scope(box.Center)) == Dispatch.Submitted, "deselect");
                var stop = Stopwatch.StartNew();
                host.Control.Stop();
                Assert(host.Input.Click(permit, hwnd, box.Center, () => Scope(box.Center)) == Dispatch.Blocked, "stale input");
                Console.WriteLine($"stop + stale click rejected {stop.Elapsed.TotalMilliseconds:F2}ms");
                await Task.Delay(400);
                using var shifted = await Capture();
                Console.WriteLine($"native move {Star(shifted)}");
                foreach (ushort key in new ushort[] { 0x5A, 0x59 })
                {
                    Assert(Owned(), "control keyboard");
                    fixture = app;
                    handle = hwnd;
                    try { Keys(0x11, key); }
                    finally { fixture = null!; }
                    await Task.Delay(400);
                    using var frame = await Capture();
                    Console.WriteLine($"native ctrl+{(char)key} {Star(frame)}");
                }
            }
            Assert(filled && moved && steps.Count(s => s == "task-verified") == 2, "drawing incomplete");
        }
        finally
        {
            host.Command(LocalCommand.End);
            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"Total {bill.Requests} USD {bill.Estimate:0.#########} held {bill.Held:0.#########}");
            if (OwnDocument())
                PostMessageW(hwnd, 0x10, 0, 0);
        }
    }
}
