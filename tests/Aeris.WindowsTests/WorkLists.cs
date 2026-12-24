using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Scene(int message, int mode, string expected, int seed = 0)
    {
        host.Panel.Hide();
        var n = JournalLines().Length;
        PostMessageW(handle, message, mode, seed);
        await Until(() => JournalLines().Skip(n).Contains(expected), "window " + expected);
        var screen = host.Screen;
        Native.GetWindowRect(handle, out var r);
        Native.SetWindowPos(handle, 0, screen.Work.Center.X - r.Width / 2, screen.Work.Center.Y - r.Height / 2, 0, 0, 5);
        await FocusFixture();
    }

    static async Task Lists()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Warn, 250, 200) });
        host.Activate();
        using var model = ScriptedPlanner.FromScreen(ReadMail, ReadMail, ReadTasks);
        for (int mode = 0; mode < 3; mode++)
        {
            await Scene(0x8058, mode, "list " + mode);
            string prompt = mode == 2 ? "Покажи мои открытые задачи в Bitrix" : "Найди последнее актуальное письмо по поставке";
            var started = Environment.TickCount64;
            host.Submit(prompt);
            await Until(() => !host.Control.Running, "list answer");
            string reply = host.LastMessage ?? "";
            Console.WriteLine($"Read-only list {mode} took {Environment.TickCount64 - started} ms");
            if (mode == 0)
                Assert(reply.Contains("M41") && reply.Contains("48 мест") && reply.Contains("склад 17") && host.Marker.IsVisible &&
                    !reply.Contains("M21") && !reply.Contains("M48") && !reply.Contains("M58"), reply);
            if (mode == 1)
                Assert(!host.Marker.IsVisible && reply.Contains("M41") && reply.Contains("M47") && reply.Contains("выбрать?"), reply);
            if (mode == 2)
                Assert(reply.Contains("T28") && reply.Contains("T02") && reply.Contains("T18") && !reply.Contains("T15") &&
                    !reply.Contains("T01") && reply.Contains("Ольга") && reply.Contains("В работе"), reply);
            Assert(Last == "list " + mode && host.Pending == null, "list changed");
        }
        model.Verify(3);
        host.Command(LocalCommand.End);
        Console.WriteLine("Lists PASS: mailbox ordering, tie, Bitrix statuses and owner in synthetic windows, no mutations");
    }
}
