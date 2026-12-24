using System.Runtime.InteropServices;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Monitors()
    {
        var screens = Display.All();
        Assert(screens.Length >= 2, "two displays required for A3");
        var first = screens[0];
        var second = screens[1];
        var cursor = Native.Cursor();
        var voice = new float[Speakers.Dimension];
        voice[7] = 1;
        var id = host.Voices.Save("Пример", [voice, voice, voice]);
        void Say(string words, long? when = null) => host.OnSpeech(new("utterance", Start: when ?? Environment.TickCount64,
            Text: words, Embedding: voice, Final: true, Words: []));
        void MoveFixture(Display display)
        {
            Assert(Native.Pid(handle) == fixture.Id && Native.GetWindowRect(handle, out _), "lost fixture");
            Native.GetWindowRect(handle, out var r);
            Native.SetWindowPos(handle, 0, display.Work.Center.X - r.Width / 2, display.Work.Center.Y - r.Height / 2, 0, 0, 0x15);
        }
        void CheckIcon(Display expected)
        {
            var r = host.Icon.Bounds();
            var pos = new OptionsFile(host.DataDirectory).Load().Position;
            Assert(host.Screen == expected && expected.Work.Covers(r) && pos == new Pixel(r.Left, r.Top),
                $"icon {r} saved {pos} on {host.Screen.Scale}");
        }
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation, Tool.Input],
            Transfer = new(Transfer.Automatic, 240, 200), Consent = new(), Recording = new(), Exclusions = [] });
        host.Switch(second);
        host.Submit("Создай документ: Заметка");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "other display draft");
        var draft = host.Drafts.Single();
        host.Switch(first);
        await Scene(0x805b, 0, "lesson ready");
        host.Command(LocalCommand.End);
        CheckIcon(first);
        var remote = draft.Bounds().Center;
        Assert(Native.TopAt(remote) == draft.Hwnd() && SetCursorPos(remote.X, remote.Y), "cursor on other display");
        await Task.Delay(150);
        Say(host.Options.Name + ", покажи как включить фильтр");
        await Until(() => host.Marker.IsVisible && host.Control.Running, "voice activation by icon");
        var session = host.SessionId;
        var job = host.LastTaskId;
        int n = JournalLines().Length;
        var origin = host.Icon.Bounds().Center;
        var destination = new Pixel(second.Work.Right - 190, second.Work.Bottom - 195);
        bool held = false;
        void Button(uint flags) => Assert(SendInput(1, [new Key { Mouse = flags }], Marshal.SizeOf<Key>()) == 1, "mouse");
        try
        {
            Assert(Native.TopAt(origin) == host.Icon.Hwnd() && SetCursorPos(origin.X, origin.Y), "owned icon only");
            await Task.Delay(75);
            Assert(Native.TopAt(Native.Cursor()) == host.Icon.Hwnd() && Native.GetAsyncKeyState(1) >= 0, "mouse isolation");
            Button(2);
            held = true;
            await Until(() => host.Icon.Sphere.IsMouseCaptured, "drop captured mouse", 650);
            Assert(SetCursorPos(destination.X, destination.Y), "move drop");
            await Until(() => host.Control.State().State == WaitReason.Moving, "drop drag");
            var samples = host.Observer.Samples;
            await Task.Delay(1400);
            Assert(!host.Observer.Running && samples == host.Observer.Samples && host.LastTaskId == job &&
                Last == "lesson ready" && host.Icon.Sphere.IsMouseCaptured, "worked while dragging");
            MoveFixture(second);
            Button(4);
            held = false;
            await Until(() => host.Screen == second && host.Observer.Running, "changed workspace");
            await FocusFixture();
            await Until(() => !host.Control.Running, "first transfer");
            CheckIcon(second);
            Assert(Last == "student on" && JournalLines().Length == n + 1 && host.SessionId == session && host.LastTaskId == job &&
                host.History.Recall("фильтр") != null, "lost gesture task " + host.LastMessage);
            Console.WriteLine("Moved icon during work, completed once on second display");
            draft.Discard = true;
            draft.Close();

            Say("Покажи как выключить фильтр");
            await Until(() => host.Marker.IsVisible && host.Control.Running, "second task");
            job = host.LastTaskId;
            Say(host.Options.Name + ", перейди на первый монитор");
            await Until(() => host.Screen == first, "voice transfer");
            await Task.Delay(1540);
            Assert(Last == "student on" && host.Control.Running && !host.Marker.IsVisible, "acted on former display");
            MoveFixture(first);
            await FocusFixture();
            await Until(() => !host.Control.Running, "voice resumed");
            CheckIcon(first);
            Assert(Last == "student off" && JournalLines().Length == n + 2 && host.LastTaskId == job &&
                host.SessionId == session && host.History.Recall("фильтр") != null, "lost voice task " + host.LastMessage);

            Say("Нажми Следующий пример");
            await Until(() => host.Pending != null, "proposal");
            job = host.LastTaskId;
            var old = host.Pending!.Id;
            long time = Environment.TickCount64;
            Say("Перейди на второй монитор");
            await Until(() => host.Screen == second && host.Pending == null, "old proposal revoked");
            host.Respond(old, true);
            await Task.Delay(180);
            Assert(Last == "student off" && host.Control.Running, "stale proposal accepted");
            MoveFixture(second);
            await FocusFixture();
            await Until(() => host.Pending != null, "fresh proposal");
            host.Respond(old, true);
            Say("Подтверждаю", time);
            await Task.Delay(320);
            Assert(host.LastTaskId == job && host.Pending != null && host.Pending.Id != old && Last == "student off", "old reply");
            Say("Подтверждаю");
            await Until(() => !host.Control.Running, "fresh confirmation");
            Assert(Last == "next lesson" && JournalLines().Length == n + 3 && host.SessionId == session,
                "unexpected count " + host.LastMessage);
            CheckIcon(second);
            await Scene(0x8054, 0, "editor First|Second|Third");
            Say("Измени второй абзац на New");
            await Until(() => host.Pending != null, "bound edit");
            old = host.Pending!.Id;
            job = host.LastTaskId;
            var phrase = host.Options.Consent.Phrase(host.Pending.Risk, host.Options.Name);
            Say("Переключись на экран 1");
            await Until(() => host.Screen == first && host.Pending == null && host.LastMessage!.Contains("исходный монитор"),
                "bound request postponed");
            Say(phrase);
            await Task.Delay(180);
            Assert(Last == "editor First|Second|Third" && host.LastTaskId == job && host.Control.Running,
                "edit accepted on the wrong screen");
            Say("Перейди на второй монитор");
            await Until(() => host.Screen == second && host.Pending != null, "review redisplayed");
            var current = host.Pending!.Id;
            Assert(old != current && host.LastTaskId == job, "old token or new task");
            host.Respond(old, true);
            await Task.Delay(180);
            Assert(Last == "editor First|Second|Third" && host.Pending?.Id == current, "old button applied edit");
            Say(phrase);
            await Until(() => !host.Control.Running, "bound edit applied");
            Assert(Last == "editor First|New|Third", "bound edit " + host.LastMessage + " " + Last);
            host.Command(LocalCommand.End);
            CheckIcon(second);
            Console.WriteLine("Monitors PASS: activation, real icon drag, movement pause, voice change, fresh click and edit approvals, position");
        }
        finally
        {
            if (held) Button(4);
            host.Command(LocalCommand.End);
            host.Voices.Delete(id);
            if (Native.Cursor() == destination || Native.TopAt(Native.Cursor()) == host.Icon.Hwnd()) SetCursorPos(cursor.X, cursor.Y);
        }
    }
}
