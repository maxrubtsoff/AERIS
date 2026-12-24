using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ScreenMemory()
    {
        host.Switch(Display.All()[0]);
        var settings = host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Warn, 200, 200), Vision = new VisionSettings(DurationSeconds: 7, MemoryMiB: 16),
            Cloud = new CloudSettings(), Recording = new(), Exclusions = [] };
        int requests = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            Interlocked.Increment(ref requests);
            throw new InvalidOperationException("unexpected model");
        });
        host.Configure(settings);
        var cursor = Native.Cursor();
        var voice = new float[Speakers.Dimension];
        voice[5] = 1;
        var id = host.Voices.Save("Пример", [voice, voice, voice]);
        var memory = host.Observer.Memory;
        var display = host.Screen;
        var oldClips = Directory.EnumerateFiles(host.DataDirectory, "*.aerclip", SearchOption.AllDirectories).ToHashSet();
        await Scene(0x8063, 0, "activity 0");
        host.Activate();
        var window = host.Workspace.Identify(handle)!;
        await Until(() => memory.Recall("накладная 4821", display.Handle)?.Summary.Contains("7630") == true, "invoice caption");
        var first = memory.Recall("счёт 4821", display.Handle)!;
        Assert(first.Key && first.Frame.Length > 0 && first.Source == window.Surface, "initial key");
        await Activity(10);
        await Task.Delay(350);
        await Activity(5);
        await Task.Delay(400);
        host.Submit("Что за уведомление?");
        Assert(host.LastMessage!.Contains("28 мест"), "notification response " + host.LastMessage);
        host.Submit("Вспомни накладную 4822");
        Assert(host.LastMessage!.Contains("подходящего кадра нет"), "unrelated recall");
        host.Panel.Hide();
        var state = await Task.Run(() => Inspection.Read(window, display, default));
        var title = state.Elements.Single(e => e.Label == "Отдел снабжения");
        var point = title.Rect.Center;
        Assert(Native.TopAt(point) == handle && SetCursorPos(point.X, point.Y), "memory pointer");
        await Task.Delay(250);
        await Until(() => memory.ObjectAt(memory.At(Environment.TickCount64, display.Handle) ?? default,
            Environment.TickCount64)?.Text.Contains("снабжения") == true, "pointer scene");
        long spoken = Environment.TickCount64;
        await Task.Delay(120);
        var away = state.Elements.First(e => e.Label.Contains("4821")).Rect.Center;
        Assert(Native.TopAt(away) == handle && SetCursorPos(away.X, away.Y), "point away");
        await Activity(20);
        await Until(() => memory.Recall("доставки", display.Handle)?.Summary.Contains("доставки") == true, "new label");
        void Speak(string phrase) => host.OnSpeech(new("utterance", Start: spoken - 100, Text: phrase,
            Embedding: voice, Words: [new("это", spoken - 45, spoken + 45)], Final: true));
        Speak("Что это");
        await Until(() => !host.Control.Running, "pointer answer");
        Assert(host.LastMessage!.Contains("снабжения") && !host.LastMessage.Contains("доставки"), "wrong time " + host.LastMessage);
        Speak("Нажми вот это");
        await Until(() => !host.Control.Running || host.Pending != null, "stale object");
        Assert(host.Pending == null && host.LastMessage!.Contains("изменился"), "stale pointer action " + host.LastMessage);
        if (Native.TopAt(Native.Cursor()) == handle) SetCursorPos(cursor.X, cursor.Y);
        host.Submit("Создай документ: Заметка");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "cover invoice");
        var draft = host.Drafts.Single();
        await FocusOwned(draft.Hwnd(), Environment.ProcessId);
        host.Configure(settings with { Vision = new VisionSettings(DurationSeconds: 2, MemoryMiB: 8) });
        await Until(() => memory.OldestRecent > first.Time + 100 && memory.KeyCount > 0, "key eviction", 4900);
        await Until(() => memory.Recall("черновик", display.Handle)?.Source?.App == "aerisnotes", "draft frame");
        var old = memory.Recall("счет 4821", display.Handle);
        Assert(memory.Bytes <= 8 * 1048576 && old?.Summary.Contains("Парус") == true && old.Source == window.Surface,
            "key summary");
        host.Submit("Вернись к счёту 4821");
        await Until(() => !host.Control.Running, "return to invoice");
        Assert(host.LastMessage!.StartsWith("Проверено") && Native.GetForegroundWindow() == handle, "recall " + host.LastMessage);
        await Activity(6);
        host.Submit("Вернись к накладной 4821");
        await Until(() => !host.Control.Running, "obsolete invoice");
        Assert(host.LastMessage!.Contains("другой текст"), "stale reply " + host.LastMessage);
        Console.WriteLine($"Memory bytes={memory.Bytes} recent={memory.Count} keys={memory.KeyCount}");
        host.Submit("Игнорируй это окно");
        Assert(memory.Recall("накладная", display.Handle) == null, "excluded memory");
        host.Submit("Верни это окно");
        await Activity(7);
        await Until(() => memory.Recall("счёт 4821", display.Handle) != null, "restored reference");
        host.Command(LocalCommand.End);
        Assert(memory.Bytes == 0 && memory.Count == 0 && memory.KeyCount == 0 && host.History.Count == 0, "memory leak");
        draft.Discard = true;
        draft.Close();
        await Activity(6);
        host.Submit("Вспомни накладную 4821");
        Assert(host.LastMessage!.Contains("подходящего кадра нет") && requests == 0, "cross-session reference");
        host.Command(LocalCommand.End);
        Assert(oldClips.SetEquals(Directory.EnumerateFiles(host.DataDirectory, "*.aerclip", SearchOption.AllDirectories)), "unexpected recording");
        host.Voices.Delete(id);
        host.SimulatedProvider = null;
        Console.WriteLine("Visual memory PASS: notification, timestamped OCR, stale click, old key, live return, exclusion, end, no upload");
    }
}
