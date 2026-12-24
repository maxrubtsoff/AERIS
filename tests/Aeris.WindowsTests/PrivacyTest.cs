using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using Aeris.Cloud;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static bool CleanView(string text, bool second = false) =>
        !new[] { "PASSLOCK", "KEYLOCK", "BANKLOCK", "BOXLOCK", "EDITLOCK", "HELPLOCK", "TITLELOCK", "TOOLLOCK",
            "WindowGuard", "HistoryLock", "SPLITLOCK", second ? "Harbor" : "OtherDisplay", second ? "24680" : "98543" }
            .Any(s => text.Contains(s, StringComparison.OrdinalIgnoreCase));

    static async Task<(nint Guard, nint Other)> SetCards()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Cloud = new CloudSettings { Fallbacks = [Model.Flash, Model.Nano] },
            Background = new() { [host.Workspace.Identify(handle)!.Surface.App] = Access.ReadOnlyInBackground } });
        await Scene(0x805e, 0, "card ready");
        PostMessageW(handle, 0x805e, 1, 0);
        await Until(() => Last == "guards ready", "guards");
        nint Owned(string prefix)
        {
            nint w = nint.Parse(JournalLines().Last(s => s.StartsWith(prefix)).Split(' ')[1]);
            Assert(Native.Pid(w) == fixture.Id, "wrong guard");
            return w;
        }
        var guard = Owned("WindowGuard");
        var other = Owned("OtherDisplay");
        var first = host.Screen;
        var last = Display.All()[^1];
        Native.SetWindowPos(handle, 0, first.Work.Left + 115, first.Work.Top + 120, 0, 0, 5);
        Native.SetWindowPos(guard, 0, first.Work.Right - 720, first.Work.Top + 80, 0, 0, 5);
        Native.SetWindowPos(other, 0, last.Work.Left + 40, last.Work.Top + 60, 0, 0, 5);
        await FocusOwned(guard, fixture.Id);
        host.Submit("Исключи это окно до конца сеанса");
        Assert(host.LastMessage!.Contains("Исключено"), "guard route");
        if (first == last)
        {
            host.Panel.Hide();
            await FocusOwned(other, fixture.Id);
            host.Submit("Исключи это окно до конца сеанса");
        }
        host.Panel.Hide();
        await FocusFixture();
        return (guard, other);
    }

    static async Task ClearCards()
    {
        host.Command(LocalCommand.End);
        PostMessageW(handle, 0x805e, 2, 0);
        await Until(() => Last == "guards closed", "clean cards");
        host.SimulatedProvider = null;
        host.SimulatedOnline = null;
        host.Configure(host.Options with { Cloud = new(), Background = [] });
        host.Switch(Display.All()[0]);
    }

    static async Task ClippedLabels()
    {
        var options = host.Options;
        var original = host.Screen;
        try
        {
            foreach (var screen in Display.All())
            {
                host.Switch(screen);
                host.Configure(options with { Tools = [Tool.Automation] });
                await Scene(0x805e, 3, "edge labels");
                await Task.Delay(250);
                var app = host.Workspace.Identify(handle)!;
                var region = Native.ClientArea(handle)!.Value;
                var boxes = JournalLines().Last(s => s.StartsWith("layout ")).Split(' ').Skip(1).Select(part =>
                {
                    var h = nint.Parse(part);
                    Assert(Native.Pid(h) == fixture.Id, "wrong caption owner");
                    Assert(Native.GetWindowRect(h, out var box), "missing caption");
                    return box;
                }).ToArray();
                var values = boxes.Take(2).ToArray();
                Assert(values.All(region.Covers) && boxes.Skip(2).All(b => region.Overlaps(b) && !region.Covers(b)),
                    "wrong clipping geometry " + region);
                bool Private(Box box) => values.Any(box.Overlaps);
                var state = await Task.Run(() => Inspection.Read(app, screen, default));
                var leaks = state.Elements.Where(f => Private(f.Rect) && !f.Protected).ToArray();
                var fields = await Task.Run(() => Fields.Read(app, host.Workspace, screen, "", default));
                var scene = await Task.Run(() => host.ProtectedScreen.Read(default));
                host.Configure(options with { Tools = [Tool.Input] });
                await FocusFixture();
                host.Panel.Hide();
                using var frame = await Task.Run(() => host.Capture.Take(screen, default));
                var layer = frame!.Layers.First(l => l.Handle == handle);
                var ocr = await Reading.RecognizeWindow(frame, layer, default, "en-US");
                int lines = ocr.Lines.Count(l => Private(l.Bounds) && l.Text != Privacy.Hidden);
                int words = ocr.Words!.Count(w => Private(w.Bounds));
                Console.WriteLine($"A8 clipped {screen.Scale}: UIA {leaks.Length} unmasked, OCR {lines} lines {words} words");
                Assert(state.Context.Contains("24680") && leaks.Length == 0 &&
                    fields.All(f => !f.Value.Contains("EDGEVALUE")) && scene != null && scene.Text.Contains("24680") &&
                    !scene.Text.Contains("63829") && !scene.Text.Contains("EDGEVALUE"), "UIA clipped private caption");
                Assert(ocr.Text.Contains("24680") && lines == 0 && words == 0, "OCR clipped private caption " + ocr.Text);
            }
        }
        finally
        {
            host.Configure(options);
            host.Switch(original);
        }
    }

    static async Task PrivacyTest()
    {
        var (guard, _) = await SetCards();
        var primary = host.Screen;
        var times = new List<double>();
        ScreenView? snapshot = null;
        for (int i = 0; i < 6; i++)
        {
            var watch = Stopwatch.StartNew();
            snapshot = await Task.Run(() => host.ProtectedScreen.Read(default));
            Assert(snapshot != null && snapshot.Text.Contains("Harbor Studio") && snapshot.Text.Contains("24680") &&
                CleanView(snapshot.Text) && snapshot.Windows.All(w => w.Window.Handle == handle),
                "protected scene " + snapshot?.Text);
            var view = snapshot!;
            var picture = await Task.Run(() => view.Image(1920));
            times.Add(watch.Elapsed.TotalMilliseconds);
            if (i == 0)
            {
                string raw = await RawOcr(picture.Bytes);
                Assert(CleanView(raw) && raw.Contains("Harbor") && raw.Contains("24680"), "image " + raw);
                File.WriteAllBytes(Path.Combine(Output, "protected.png"), picture.Bytes);
            }
        }
        Console.WriteLine("A8 filtered UIA and image elapsed ms " + string.Join(" ", times.Select(t => t.ToString("F2"))));
        var app = host.Workspace.Identify(handle)!;
        var info = await Task.Run(() => Inspection.Read(app, primary, default));
        Assert(CleanView(info.Caption + info.Context + string.Join(" ", info.Elements.Select(f => f.Help))), "UIA leak");
        foreach (Tool[] tools in new Tool[][] { [Tool.Integration, Tool.Automation], [Tool.Automation], [Tool.Integration] })
        {
            host.Configure(host.Options with { Tools = [.. tools] });
            await FocusFixture();
            var editor = await Task.Run(() => Fields.Read(app, host.Workspace, primary, "", default));
            Assert(editor.All(field => CleanView(field.Value)), "private text from fields " + string.Join("/", tools));
        }
        host.Configure(host.Options with { Tools = [Tool.Input] });
        await FocusFixture();
        await Task.Delay(250);
        var visual = await Task.Run(() => host.ProtectedScreen.Read(default));
        Assert(visual != null && CleanView(visual.Text) && visual.Text.Contains("24680"),
            "OCR only: " + visual?.Text);
        var masks = Fields.TextRegions(app, visual!.Windows.Single().Bounds);
        Assert(masks.Length == 3 && visual.Windows.SelectMany(w => w.Labels)
            .All(label => label.Text == Privacy.Hidden || !masks.Any(label.Bounds.Overlaps)),
            "OCR produced text from an edit rectangle");
        Console.WriteLine("A8 OCR only " + string.Join(" / ", visual.Windows.SelectMany(w => w.Labels)
            .Select(label => $"{label.Text}: {label.Bounds.Width}x{label.Bounds.Height}")));
        var image = visual.Image(1920).Bytes;
        File.WriteAllBytes(Path.Combine(Output, "protected-ocr.png"), image);
        string rendered = await RawOcr(image);
        Assert(CleanView(rendered) && rendered.Contains("24680"), "image from OCR: " + rendered);
        Console.WriteLine("A8 separate labels PASS: UIA, native and combined field access, OCR-only text and image");
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration] });
        await FocusFixture();
        var receive = new ConcurrentQueue<Query>();
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            receive.Enqueue(q);
            if (receive.Count == 1) throw new HttpRequestException();
            return Task.FromResult(receive.Count == 2 ? PlanReply(ActionRow("look", "")) : Answer("Проверено"));
        });
        host.History.Remember(Speaker.Observation, "Срок первого договора 11.02. Пароль: TOOLLOCK", app.Surface);
        for (int i = 0; i < 195; i++) host.History.Remember(Speaker.Assistant, $"Другие сведения об отдельных промежуточных действиях {i}.");
        host.History.Remember(Speaker.Correction, "Поправка по письму. Адресат Никита. БИК HistoryLock");
        host.Submit("Подготовь письмо о задолженности из карточки на экране. Учти срок первого договора.");
        await Until(() => !host.Control.Running, "A8 cloud projection", 12000);
        Assert(receive.Select(q => q.Model).SequenceEqual([Model.Luna, Model.Flash, Model.Luna]) &&
            receive.All(q => q.Text.Contains("Harbor Studio") && q.Text.Contains("24680") && q.Text.Contains("11.02")
                && q.Text.Contains("Никита") && CleanView(q.Text)), "R34 fallback prompt " + host.LastMessage);
        var png = receive.Last().Image;
        Assert(png != null, "A8 missing image");
        string seen = await RawOcr(png!);
        Assert(CleanView(seen) && seen.Contains("Harbor") && seen.Contains("24680"), "A8 receiver " + seen);
        if (Display.All().Length > 1)
        {
            var screen = Display.All()[1];
            host.Panel.Hide();
            Native.SetWindowPos(guard, 0, screen.Work.Right - 710, screen.Work.Top + 80, 0, 0, 5);
            host.Switch(screen);
            await Task.Delay(180);
            Assert(!snapshot!.StillAllowed(host.Workspace, host.Protection, host.Screen), "stale scene");
            var swapped = await Task.Run(() => host.ProtectedScreen.Read(default));
            Assert(swapped != null && swapped.Text.Contains("OtherDisplay") && CleanView(swapped.Text, true), "monitor " + swapped?.Text);
            var raw = await RawOcr(swapped!.Image(1920).Bytes);
            Assert(CleanView(raw, true) && raw.Contains("OtherDisplay"), "second display " + raw);
            host.Switch(primary);
        }
        await FocusFixture();
        host.Submit("Исключи это окно");
        host.Submit("Что сейчас здесь на экране?");
        await Until(() => !host.Control.Running, "all excluded");
        Assert(receive.Count == 4 && !receive.Last().Text.Contains("Harbor") && !receive.Last().Text.Contains("24680") &&
            receive.Last().Image == null && await Task.Run(() => host.ProtectedScreen.Read(default)) == null,
            "excluded text in model, scene or visual history");
        await ClearCards();
        await ClippedLabels();
        Console.WriteLine("A8 PASS: synthetic title, properties, OCR, two monitors, moved exclusion, history and fallback");
    }
}
