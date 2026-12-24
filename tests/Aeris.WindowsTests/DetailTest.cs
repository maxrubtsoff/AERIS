using System.Windows.Media.Imaging;
using Aeris.Cloud;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Details()
    {
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation], Cloud = new(), Limits = new(),
            Consent = new(), Recording = new(), Exclusions = [], Background = [] });
        host.Activate();
        var cursor = Native.Cursor();
        var prompts = new List<Query>();
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            var current = PromptSnapshot.Read(request);
            if (current.Request.Contains("накладную"))
            {
                NoSecrets(request.Text);
                if (current.CanRead)
                {
                    Assert(!current.Screen.Contains("7630"), "unsolicited row");
                    return Task.FromResult(PlanReply(ActionRow("read", "view")));
                }
                var rows = current.Screen.Split('\n').Where(s => ScreenQuote.Contains(s, "4821")).ToArray();
                Console.WriteLine("Cited rows: " + string.Join("; ", rows));
                Assert(rows.Length == (current.Request.StartsWith("Найди") ? 2 : 1), "number missing " + current.Screen);
                Assert(rows.Any(r => r.Contains("7630")), "amount not on the same row");
                // Deliberately cite the same number even when the window contains two matching rows.
                string amount = current.Request.Contains("повторно") ? "9170" : "7630";
                var result = PlanReply(ActionRow("answer", "4821", $"Документ 4821. Сумма {amount}.", expect: amount));
                return Task.FromResult(result);
            }
            prompts.Add(request);
            if (current.Request.StartsWith("Рассмотри"))
                return Task.FromResult(prompts.Count switch
                {
                    1 => PlanReply(ActionRow("look", "")),
                    2 => PlanReply(ActionRow("look", "4821")),
                    _ => Answer("Проверено.")
                });
            return Task.FromResult(prompts.Count == 1 ? PlanReply(ActionRow("look", "4821")) : Answer("Проверено."));
        });
        static void NoSecrets(string text)
        {
            var clean = text.Replace(" ", "").ToUpperInvariant();
            foreach (var marker in new[] { "SENTINEL", "SECRETDEMO", "61234587", "45870000" })
                Assert(!clean.Contains(marker), "sensitive label in detail");
        }

        foreach (var display in Display.All())
        {
            host.Switch(display);
            await Scene(0x8064, 0, "details 0");
            var app = host.Workspace.Identify(handle)!;
            var correct = await Task.Run(() => Inspection.Read(app, display, default));
            var amount = correct.Elements.Single(e => e.Label == "Сумма 7630").Rect;
            var number = correct.Elements.Single(e => e.Label == "Накладная 4821").Rect;
            var center = new Pixel((amount.Center.X + number.Center.X) / 2, number.Center.Y);
            Assert(Native.TopAt(center) == handle && SetCursorPos(center.X, center.Y), "detail cursor");
            await Task.Delay(150);
            foreach (var tool in new[] { Tool.Automation, Tool.Input })
            {
                host.Configure(host.Options with { Tools = [tool] });
                var time = Environment.TickCount64;
                host.Submit("Покажи накладную 4821 и сумму");
                await Until(() => !host.Control.Running, "row");
                var elapsed = Environment.TickCount64 - time;
                await Task.Delay(90);
                Assert(host.Marker.IsVisible && host.LastMessage == "Документ 4821. Сумма 7630." && Last == "details 0",
                    "wrong document " + tool + " " + host.LastMessage);
                var ring = host.Marker.Ring;
                var origin = ring.PointToScreen(new(0, 0));
                var end = ring.PointToScreen(new(ring.ActualWidth, ring.ActualHeight));
                var highlighted = new Box((int)origin.X, (int)origin.Y, (int)end.X, (int)end.Y);
                Assert(highlighted.Contains(center) && highlighted.Right > amount.Left + 70 && highlighted.Left < number.Right - 80 &&
                    !correct.Elements.Where(e => e.Label.Contains("48210") || e.Label.Contains("4281")).Any(e => highlighted.Overlaps(e.Rect)),
                    "wrong ring " + highlighted + " expected " + center);
                Console.WriteLine($"Details {display.Scale} {tool} row y={center.Y} actual={highlighted.Center.Y} verified in {elapsed} ms");
                host.Command(LocalCommand.Erase);
                host.Submit("Проверь повторно накладную 4821 на экране");
                await Until(() => !host.Control.Running, "wrong cell");
                Assert(!host.Marker.IsVisible && host.LastMessage!.Contains("Не удалось сверить") &&
                    !host.LastMessage.Contains("9170") && Last == "details 0", "value from another row");
                foreach (var quality in new[] { Detail.Overview, Detail.CloseUp, Detail.Adaptive })
                {
                    int limit = quality == Detail.Overview ? 800 : 840;
                    var settings = new VisionSettings(Quality: quality, MaxPixels: limit);
                    host.Configure(host.Options with { Vision = settings });
                    prompts.Clear();
                    host.Submit("Сверь название компании в строке 4821 на экране");
                    await Until(() => !host.Control.Running, "protected detail", 9000);
                    Assert(prompts.Count == 2 && prompts[0].Image == null && prompts[1].Image != null &&
                        prompts.All(q => q.Text.Contains("7630") && q.Text.Contains("4821")) && Last == "details 0",
                        $"prompt {tool} {quality} {prompts.Count} " + host.LastMessage);
                    foreach (var q in prompts) NoSecrets(q.Text);
                    var data = prompts[1].Image!;
                    var bitmap = BitmapFrame.Create(new MemoryStream(data), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    var raw = await RawOcr(data);
                    NoSecrets(raw);
                    Assert(bitmap.PixelWidth <= limit && bitmap.PixelHeight <= limit && raw.Contains("7630") &&
                        raw.Contains("4821"), $"projection {quality} {tool} {raw}");
                    Assert(prompts[1].Text.Contains(quality == Detail.Overview ? "Обзор окна." : "Фрагмент окна."),
                        $"detail metadata {quality}");
                    if (quality == Detail.Adaptive) Assert(!raw.Contains("9170") && bitmap.PixelHeight < 360, "excess crop " + raw);
                    if (quality == Detail.Overview) Assert(raw.Contains("9170") && bitmap.PixelHeight > 380, "missing overview " + raw);
                    Console.WriteLine($"Image {quality} {tool} {bitmap.PixelWidth}×{bitmap.PixelHeight} bytes={data.Length}");
                }
                prompts.Clear();
                host.Submit("Рассмотри на экране всю таблицу, затем строку 4821.");
                await Until(() => !host.Control.Running, "overview then detail", 9000);
                Assert(prompts.Count == 3 && prompts[0].Image == null &&
                    prompts[1].Image != null && prompts[1].Text.Contains("Обзор окна.") &&
                    prompts[2].Image != null && prompts[2].Text.Contains("Фрагмент окна.") &&
                    host.LastMessage == "Проверено.", "lost distinct area " + host.LastMessage);
                foreach (var q in prompts) NoSecrets(q.Text);
                Console.WriteLine($"Distinct images {tool} {display.Scale} PASS");
                Assert(Native.GetWindowRect(handle, out var bounds), "window bounds");
                var projection = Reading.DecisionImage(correct.Elements.Select(e => new WordLine(e.Label, e.Rect)).ToArray(),
                    bounds, new VisionSettings(MaxPixels: 480), center, "4821");
                var pixel = projection.ToPhysical(
                    (int)Math.Round((center.X - projection.Area.Left) * projection.Width / (double)projection.Area.Width),
                    (int)Math.Round((center.Y - projection.Area.Top) * projection.Height / (double)projection.Area.Height));
                Assert(Math.Abs(pixel.X - center.X) <= 2 && Math.Abs(pixel.Y - center.Y) <= 2 &&
                    projection.Area.Top > bounds.Top, "wrong offset");
            }
            await Scene(0x8064, 1, "details 1");
            foreach (var tool in new[] { Tool.Automation, Tool.Input })
            {
                host.Configure(host.Options with { Tools = [tool] });
                host.Submit("Найди накладную 4821");
                await Until(() => !host.Control.Running, "duplicate document");
                Assert(!host.Marker.IsVisible && host.LastMessage!.Contains("несколько") && Last == "details 1",
                    "ambiguous result " + host.LastMessage);
            }
        }
        if (Native.TopAt(Native.Cursor()) == handle) SetCursorPos(cursor.X, cursor.Y);
        host.SimulatedProvider = null;
        host.Command(LocalCommand.End);
        Console.WriteLine("Details PASS: invoice IDs, totals, physical rings, ambiguity, 2 methods × 2 displays × 3 projections");
    }
}
