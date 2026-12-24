using Aeris.Cloud;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Vision()
    {
        await FocusFixture();
        var saved = host.Options;
        string before = Last;
        var screens = Display.All();
        static Reply Compare(PromptSnapshot q)
        {
            var rows = q.Screen.Split('\n');
            Assert(rows.Any(r => r.Contains("Выставлено") && r.Contains("Поступ")), "missing column labels " + q.Screen);
            var amounts = rows.Select(row => System.Text.RegularExpressions.Regex.Match(row,
                @"(\p{L}+) \| (?:Text )?(\d+) \| (?:Text )?(\d+)$")).Where(m => m.Success)
                .Select(m => (Name: m.Groups[1].Value, Missing: int.Parse(m.Groups[2].Value) - int.Parse(m.Groups[3].Value)))
                .ToArray();
            Assert(amounts.Length == 5, "incomplete table " + q.Screen);
            var owing = amounts.Single(r => r.Missing > 0);
            return PlanReply(ActionRow("answer", owing.Name, $"{owing.Name} • не хватает {owing.Missing} ₽."));
        }
        foreach (var screen in screens)
        {
            host.Switch(screen);
            Native.SetWindowPos(handle, 0, screen.Work.Center.X - 350, screen.Work.Center.Y - 200, 0, 0, 5);
            await FocusFixture();
            host.Panel.Hide();
            await Task.Delay(150);
            var t = System.Diagnostics.Stopwatch.StartNew();
            using var frame = await Task.Run(() => host.Capture.Take(screen, default));
            Assert(frame != null && frame.Contains(handle), "permitted fixture capture");
            Assert(!frame!.Layers.Any(x => x.Source != null && x.Source.Pid != fixture.Id), "captured a foreign process");
            var layer = frame.Layers.First(l => l.Handle == handle);
            var rect = layer.Box;
            var text = await Reading.RecognizeWindow(frame, layer, default);
            Console.WriteLine($"OCR {screen.Scale} lines {text.Lines.Length} filter {text.Text.Contains("Фильтр")} elapsed {t.ElapsedMilliseconds}");
            Assert(text.Text.Contains("Фильтр", StringComparison.OrdinalIgnoreCase), "OCR filter");
            Console.WriteLine("OCR label: " + text.Lines.First(l => l.Text.Contains("Фильтр")).Text);
            Assert(text.Match("Фильтр") != null, "exact text span");
            var page = Reading.Project(text.Lines, rect, 400);
            Assert(page.Width <= 400 && page.Height <= 400 && page.ToPhysical(0, 0) == new Pixel(rect.Left, rect.Top), "crop transform");
            foreach (var tool in new[] { Tool.Automation, Tool.Input })
            {
                host.Configure(saved with { Tools = [tool] });
                using var model = ScriptedPlanner.FromScreen(Compare);
                host.Submit("Покажи, кто недоплатил");
                await Until(() => !host.Control.Running, "debt");
                Assert(host.LastMessage == "Маяк • не хватает 2000 ₽." && host.Marker.IsVisible, "table " + host.LastMessage);
                model.Verify(1);
                host.Command(LocalCommand.Erase);
                Assert(Last == before, "inspecting changed data");
                Console.WriteLine($"Table PASS: {tool} {screen.Scale}");
            }
            host.Configure(saved);
        }
        host.Switch(screens[0]);
        Native.SetWindowPos(handle, 0, screens[0].Work.Center.X - 350, screens[0].Work.Center.Y - 200, 0, 0, 5);
        await FocusFixture();
        host.Submit("Игнорируй это окно");
        using var hidden = host.Capture.Take(screens[0], default);
        Assert(hidden == null && host.Observer.Memory.Bytes == 0, "protected capture");
        host.Submit("Верни это окно");
    }

    static async Task ScreenInput()
    {
        await FocusFixture();
        host.Configure(host.Options with { Tools = [Tool.Input] });
        var previous = Native.Cursor();
        try
        {
            host.Submit("Нажми фильтр");
            await Until(() => !host.Control.Running || host.Pending != null, "OCR only");
            Assert(Last == "3 1 Маяк", $"OCR click {Last}, {host.LastMessage}");
            Console.WriteLine("OCR + SendInput PASS");
        }
        finally
        {
            if (Native.TopAt(Native.Cursor()) == handle) SetCursorPos(previous.X, previous.Y);
        }
    }
}
