using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Keyboard()
    {
        host.Configure(host.Options with { Tools = [Tool.Input], Transfer = new(Transfer.Warn, 200, 200) });
        host.Activate();
        var original = JournalLines().Length;
        async Task Begin(int mode, string text)
        {
            await Scene(0x805f, mode, "keyboard " + mode);
            host.Submit("Набери в активном поле «" + text + "»");
            await Until(() => host.Pending != null || !host.Control.Running, "keyboard prompt");
            Assert((mode == 0) == (host.Pending != null), "keyboard " + mode + " " + host.LastMessage);
        }
        async Task Reply(bool yes)
        {
            host.Respond(host.Pending!.Id, yes);
            await Until(() => !host.Control.Running, "keyboard done");
        }
        foreach (var display in Display.All())
        {
            host.Switch(display);
            await Begin(1, "Private");
            await Begin(2, "Old data");
            await Begin(0, "Cancel");
            await Reply(false);
            await Begin(0, "Do not move");
            PostMessageW(handle, 0x805f, 3, 0);
            await Until(() => Last == "moved", "focus of second field");
            await Reply(true);
            Assert(Last == "moved" && host.LastMessage!.Contains("изменилось"), "focus change " + host.LastMessage);
            await Begin(0, "Stone River");
            void PauseOnStart(string name) { if (name == "keyboard") host.Command(LocalCommand.Pause); }
            host.Trace += PauseOnStart;
            host.Respond(host.Pending!.Id, true);
            await Until(() => host.Control.Paused, "pause before keyboard");
            host.Trace -= PauseOnStart;
            await Task.Delay(150);
            Assert(Last == "keyboard 0" && host.Control.Running, "typing while paused");
            host.Command(LocalCommand.Resume);
            await Until(() => !host.Control.Running, "keyboard resume");
            Assert(Last == "typed Stone River" && host.LastMessage!.StartsWith("Проверено"), "typing " + Last + " " + host.LastMessage);
            await Begin(0, "Зелёный берег");
            await Reply(true);
            Assert(Last == "typed Зелёный берег" && host.LastMessage!.StartsWith("Проверено"), "typing " + Last + " " + host.LastMessage);
            await Begin(0, string.Concat(Enumerable.Repeat("Morning ", 45)).Trim());
            host.Respond(host.Pending!.Id, true);
            await Until(() => Last.StartsWith("typed M"), "typing in progress");
            var start = timer.Elapsed.TotalMilliseconds;
            host.Command(LocalCommand.Stop);
            var stop = timer.Elapsed.TotalMilliseconds - start;
            await Task.Delay(50);
            var stopped = Last;
            await Task.Delay(370);
            Assert(stopped == Last && stopped.Length < 350 && !host.Control.Running && Input.Free(), "stop keyboard " + Last.Length);
            Console.WriteLine($"Keyboard {display.Scale} stop {stop:F2} ms after {stopped.Length - 6} characters");
        }
        var changes = JournalLines().Skip(original).Where(l => l.StartsWith("typed ") || l.StartsWith("wrong ")).ToArray();
        Assert(changes.All(x => x.StartsWith("typed S") || x.StartsWith("typed З") || x.StartsWith("typed M")), "unexpected write");
        host.Command(LocalCommand.End);
        Console.WriteLine("Keyboard PASS: SendInput, OCR, two monitors, refused, focus changed, password, occupied, stop");
    }
}
