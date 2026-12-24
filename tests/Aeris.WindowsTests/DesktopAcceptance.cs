using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Aeris.Vision;
using Capture = Aeris.Vision.Capture;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void CheckWindowLayers()
    {
        var app = new AppWindow(1, 21, new("editor", "one"));
        var other = new AppWindow(2, 22, new("viewer", "two"));
        var source = new Layer(1, new(20, 20, 500, 300), app);
        var behind = new Layer(2, source.Box, other);
        var outside = new Layer(3, new(520, 20, 800, 200), null);
        var overlay = new Layer(4, new(400, 40, 700, 160), null);
        var masked = new Layer(4, new(400, 40, 500, 160), null);
        Assert(Capture.ForWindow([outside, source, behind], app).SequenceEqual([source]),
            "unrelated windows must not invalidate an observation");
        Assert(Capture.ForWindow([overlay, source, behind], app).SequenceEqual([masked, source]),
            "a covering window must mask the target");
        Assert(Capture.ForWindow([behind, source], app).SequenceEqual([behind with { Source = null }, source]),
            "only the requested application can contribute pixels");
        Assert(Capture.ForWindow([source], app with { Pid = 50 }).Length == 0,
            "a recycled handle must not grant access");
        Console.WriteLine("Window layers PASS");
    }

    // Only the test knows the expected process and result. The application must
    // resolve the actual Start registration, activate it and find its own target.
    sealed class CalculatorTrial(RegisteredApp registration, RegisteredApp[] catalog)
    {
        int launched, pid;

        internal static async Task<CalculatorTrial> Prepare()
        {
            var entries = await Task.Run(InstalledPrograms.Read);
            var app = entries.Single(a => Path.GetFileName(a.Executable).Equals("CalculatorApp.exe",
                StringComparison.OrdinalIgnoreCase) && a.Executable.Contains(@"\Microsoft.WindowsCalculator_",
                    StringComparison.OrdinalIgnoreCase));
            Assert(!app.Running(), "close Calculator before the trial");
            return new(app, entries);
        }

        internal void RestrictLaunch(Desktop desktop)
        {
            // Resolve names against the full catalog, but let the isolated host
            // launch only the executable under test.
            desktop.FixturePrograms = catalog;
            desktop.FixtureExecutable = registration.Executable;
            desktop.Trace += step =>
            {
                if (step == "launch") Interlocked.Increment(ref launched);
            };
        }

        internal bool Allowed(int id)
        {
            if (id <= 0 || Volatile.Read(ref launched) != 1) return false;
            if (Volatile.Read(ref pid) != 0) return id == pid;
            try
            {
                using var process = Process.GetProcessById(id);
                if (!string.Equals(process.MainModule?.FileName, registration.Executable,
                    StringComparison.OrdinalIgnoreCase)) return false;
                Interlocked.CompareExchange(ref pid, id, 0);
                return id == pid;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception) { return false; }
        }

        internal async Task Check(List<string> steps)
        {
            var windows = host.Workspace.Applications().Where(registration.Owns).ToArray();
            Assert(windows.Length == 1, "unique Calculator frame");
            var frame = windows.Single().Handle;
            bool background = steps.Contains("background-window");
            Assert(launched == 1 && steps.Count(s => s == "dispatch") == 1 &&
                steps.IndexOf("launch") < steps.IndexOf("dispatch"), "expected one launch followed by one press");
            Assert(host.Workspace.Identify(frame) is { } app && registration.Owns(app) &&
                app.Pid == pid, "wrong Calculator process");
            // Read the result display directly, never the keypad or AERIS text.
            var result = await Task.Run(() =>
            {
                var root = AutomationElement.FromHandle(frame);
                var display = root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "CalculatorResults"));
                return display?.Current.Name ?? "";
            }).WaitAsync(TimeSpan.FromSeconds(4));
            Assert(host.Workspace.Identify(frame)?.Pid == pid &&
                Regex.IsMatch(result, @"^[\p{L}\s:]*7\s*$"), "display does not show exactly seven");
            Console.WriteLine($"Calculator display = 7, one dispatch, background={background}, active={Native.GetForegroundWindow() == frame}");
        }
    }

    sealed class SquareTrial(nint window, Box canvas)
    {
        static async Task<LocalFrame> CaptureOwn(nint handle)
        {
            var display = host.Screen;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var frame = await Task.Run(() => host.Capture.Take(display, timeout.Token), timeout.Token);
                if (frame != null && frame.Contains(handle) && Native.GetForegroundWindow() == handle &&
                    display == host.Screen) return frame;
                frame?.Dispose();
                await Task.Delay(100, timeout.Token);
            }
        }

        // Find the largest solid white rectangle in the pristine client area.
        // This excludes the toolbar and palette without hardcoding monitor scale.
        internal static async Task<SquareTrial> Blank(nint handle)
        {
            using var frame = await CaptureOwn(handle);
            var area = Native.ClientArea(handle)!.Value.Clip(frame.Screen.Bounds);
            var heights = new int[area.Width + 1];
            var stack = new int[heights.Length];
            Box best = default;
            for (int y = area.Top; y < area.Bottom; y++)
            {
                int count = 0;
                for (int x = 0; x <= area.Width; x++)
                {
                    if (x != area.Width)
                    {
                        int i = Offset(frame, x + area.Left, y);
                        heights[x] = frame.Data[i] >= 248 && frame.Data[i + 1] >= 248 && frame.Data[i + 2] >= 248
                            ? heights[x] + 1 : 0;
                    }
                    while (count > 0 && heights[stack[count - 1]] > heights[x])
                    {
                        int height = heights[stack[--count]];
                        int left = count == 0 ? 0 : stack[count - 1] + 1;
                        if ((x - left) * height > best.Area)
                            best = new(area.Left + left, y + 1 - height, area.Left + x, y + 1);
                    }
                    stack[count++] = x;
                }
            }
            Assert(best.Width >= 150 && best.Height >= 150, "blank white canvas was not found");
            return new(handle, best);
        }

        static int Offset(LocalFrame frame, int x, int y) => (y - frame.Screen.Bounds.Top) * frame.Stride +
            4 * (x - frame.Screen.Bounds.Left);

        internal async Task Check()
        {
            using var frame = await CaptureOwn(window);
            Assert(frame.Screen.Bounds.Covers(canvas) && Native.ClientArea(window)?.Covers(canvas) == true,
                "canvas moved outside the original view");
            int left = canvas.Right, right = canvas.Left, top = canvas.Bottom, bottom = canvas.Top;
            bool Yellow(int x, int y)
            {
                int i = Offset(frame, x, y);
                int b = frame.Data[i], g = frame.Data[i + 1], r = frame.Data[i + 2];
                return r >= 190 && g >= 175 && Math.Abs(r - g) <= 70 && Math.Min(r, g) - b >= 100;
            }
            for (int y = canvas.Top; y < canvas.Bottom; y++)
                for (int x = canvas.Left; x < canvas.Right; x++)
                {
                    if (!Yellow(x, y)) continue;
                    left = Math.Min(x, left);
                    right = Math.Max(x, right);
                    top = Math.Min(y, top);
                    bottom = Math.Max(y, bottom);
                }
            int width = right - left + 1, height = bottom - top + 1;
            Console.WriteLine($"New yellow area {width} x {height} px");
            Assert(Math.Min(width, height) >= 30 && Math.Abs(width - height) <= .1 * Math.Max(width, height),
                "yellow bounds are not square");
            int band = Math.Max(2, Math.Min(width, height) / 20);
            bool Edge(int length, Func<int, int, bool> side)
            {
                int gap = 0, covered = 0;
                for (int i = 0; i < length; i++)
                {
                    bool hit = false;
                    for (int d = 0; d < band && !hit; d++) hit = side(i, d);
                    if (hit) { covered++; gap = 0; }
                    else if (++gap > 2) return false;
                }
                return covered >= .95 * length;
            }
            Assert(Edge(width, (i, d) => Yellow(left + i, top + d)) &&
                Edge(width, (i, d) => Yellow(left + i, bottom - d)) &&
                Edge(height, (i, d) => Yellow(left + d, top + i)) &&
                Edge(height, (i, d) => Yellow(right - d, top + i)),
                "missing yellow edges in the original blank area");
        }
    }
}
