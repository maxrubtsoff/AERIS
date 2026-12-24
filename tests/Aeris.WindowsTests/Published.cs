using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    delegate bool EachWindow(nint hwnd, nint state);
    [DllImport("user32")] static extern bool EnumWindows(EachWindow callback, nint state);

    static async Task ClickTestWindow(nint handle, int pid, Pixel center, bool menu = false)
    {
        // Send a real move over the virtual desktop before the click. Warping the
        // pointer alone can leave it above a window without a mouse enter event.
        bool Ready() => Input.Free() && !Native.ButtonsSwapped && Native.TopAt(center) == handle &&
            Native.Pid(handle) == pid && Native.FreePointer(Native.GetForegroundWindow());
        Assert(Ready(), "wrong click target");
        static int Absolute(int coordinate, int origin, int extent) =>
            (int)(((long)(coordinate - Native.GetSystemMetrics(origin)) * 65536 + 32768) / Native.GetSystemMetrics(extent));
        var move = new Key { Mouse = 0xC001, Dx = Absolute(center.X, 76, 78), Dy = Absolute(center.Y, 77, 79) };
        Assert(SendInput(1, [move], Marshal.SizeOf<Key>()) == 1, "move to overlay");
        await Task.Delay(150);
        var actual = Native.Cursor();
        // Absolute virtual-desktop motion can land one physical pixel off.
        // Correct rounding only inside our window, then require an exact hit.
        if (actual != center && Math.Abs(actual.X - center.X) <= 1 && Math.Abs(actual.Y - center.Y) <= 1 &&
            Native.TopAt(actual) == handle && Ready() && Native.Cursor() == actual)
            SetCursorPos(center.X, center.Y);
        Assert(Ready() && Native.Cursor() == center, "pointer busy");
        var clicks = new Key[] { new() { Mouse = menu ? 8u : 2u }, new() { Mouse = menu ? 16u : 4u } };
        Assert(SendInput(2, clicks, Marshal.SizeOf<Key>()) == 2, "launch click");
    }

    static async Task Published(string path)
    {
        path = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(path)!;
        Assert(Path.GetFileName(path) == "Aeris.exe" && File.Exists(Path.Combine(folder, "Aeris.runtimeconfig.json")) &&
            File.Exists(Path.Combine(folder, "coreclr.dll")), "expected self-contained publish");
        string scratch = Path.Combine(Output, $"package-{Guid.NewGuid():N}");
        Directory.CreateDirectory(scratch);
        var settings = new ProcessStartInfo(path)
        {
            WorkingDirectory = scratch, UseShellExecute = false, ArgumentList = { "--practice" }
        };
        foreach (var key in settings.Environment.Keys.ToArray())
            if (key.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("AERIS_", StringComparison.OrdinalIgnoreCase))
                settings.Environment.Remove(key);
        settings.Environment["TEMP"] = settings.Environment["TMP"] = scratch;
        settings.Environment["PATH"] = Environment.SystemDirectory + ";" + Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var clock = Stopwatch.StartNew();
        using var child = Process.Start(settings) ?? throw new Exception("package did not start");
        async Task Duplicate()
        {
            // A silent exit could lead someone to try practice tasks in a real session.
            var shortcut = new ProcessStartInfo(Path.Combine(folder, "Учебный режим.lnk"))
            {
                UseShellExecute = true, WorkingDirectory = folder
            };
            using var second = Process.Start(shortcut) ?? throw new Exception("shortcut launch failed");
            try
            {
                await Until(() =>
                {
                    second.Refresh();
                    return second.HasExited || second.MainWindowHandle != 0;
                }, "duplicate launch", 8000);
                Assert(!second.HasExited && second.MainWindowTitle == "AERIS • Учебный режим не запущен",
                    "practice launch did not explain conflicting instance");
                var warning = second.MainWindowHandle;
                Assert(Native.Pid(warning) == second.Id && PostMessageW(warning, 0x10, 0, 0), "close duplicate warning");
                await Until(() => second.HasExited, "second exit", 8000);
                Assert(second.ExitCode != 0 && !child.HasExited, "incorrect duplicate exit");
            }
            finally { if (!second.HasExited) second.Kill(true); }
        }

        nint WindowOf(string title)
        {
            if (child.HasExited) throw new Exception("unexpected exit " + child.ExitCode);
            nint selected = 0;
            EnumWindows((h, _) =>
            {
                if (Native.Pid(h) == child.Id && Native.IsWindowVisible(h) && Native.Title(h) == title) selected = h;
                return selected == 0;
            }, 0);
            return selected;
        }
        var original = Native.Cursor();
        nint drop = 0, prompt = 0;
        var center = original;
        AutomationElement? Find(nint h, string name, bool byCaption = false)
        {
            Assert(!child.HasExited && Native.Pid(h) == child.Id, "wrong window");
            return AutomationElement.FromHandle(h).FindFirst(TreeScope.Descendants,
                new PropertyCondition(byCaption ? AutomationElement.NameProperty : AutomationElement.AutomationIdProperty, name));
        }
        AutomationElement Item(nint h, string id, bool byCaption = false) => Find(h, id, byCaption) ??
            throw new Exception("missing control " + id);
        AutomationElement? EndSession()
        {
            AutomationElement? end = null;
            EnumWindows((h, _) =>
            {
                if (Native.Pid(h) == child.Id && Native.IsWindowVisible(h) && h != drop && h != prompt)
                    end = Find(h, "Завершить сеанс", true);
                return end == null;
            }, 0);
            return end;
        }
        try
        {
            await Until(() => (drop = WindowOf("AERIS • Капля")) != 0, "package startup", 20000);
            var startup = clock.ElapsedMilliseconds;
            var clr = child.Modules.Cast<ProcessModule>().Single(m => m.ModuleName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase));
            Assert(Path.GetDirectoryName(clr.FileName)!.Equals(folder, StringComparison.OrdinalIgnoreCase), "runtime outside package");
            Console.WriteLine($"Package: visible window +{startup} ms, coreclr from win-x64 folder");
            await Task.Delay(350);
            Assert(Native.GetWindowRect(drop, out var bounds), "missing overlay");
            center = bounds.Center;
            await ClickTestWindow(drop, child.Id, center);
            await Until(() => (prompt = WindowOf("AERIS • Надпись")) != 0, "passive notification");
            Assert(Item(prompt, "Mic").Current.Name.Contains("Учебный режим"), "not isolated");
            await Duplicate();
            Assert(Native.IsWindowVisible(prompt) && Item(prompt, "Mic").Current.Name.Contains("Учебный режим"),
                "duplicate launch altered original session");
            Assert(Find(prompt, "Input") == null && Find(prompt, "Submit") == null, "unexpected chat");
            Assert(Item(prompt, "Reply").Current.Name.Contains("Завершить сеанс"), "missing practice notification");
            Assert(Native.GetForegroundWindow() != prompt, "notification took focus");
            await ClickTestWindow(drop, child.Id, center, menu: true);
            AutomationElement? end = null;
            await Until(() => (end = EndSession()) != null, "end command in drop menu");
            ((InvokePattern)end!.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            await Until(() => !Native.IsWindowVisible(prompt), "end");
            Assert(Native.Pid(drop) == child.Id && PostMessageW(drop, 0x10, 0, 0), "close");
            await Until(() => child.HasExited, "cleanup", 8000);
            Assert(child.ExitCode == 0, "exit code " + child.ExitCode);
            Console.WriteLine("Package PASS: click, shortcut, duplicate warning, passive notification, no chat, End, normal exit");
        }
        finally
        {
            if (Native.Cursor() == center && original != center) SetCursorPos(original.X, original.Y);
            if (!child.HasExited) child.Kill(true);
        }
    }
}
