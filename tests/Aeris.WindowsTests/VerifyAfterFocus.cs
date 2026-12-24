using System.Windows;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task PassiveReplies()
    {
        host.Activate();
        var original = host.Screen;
        var editor = new System.Windows.Controls.TextBox { Text = "Фокус" };
        var work = new Window { Width = 310, Height = 142, Title = "Печать", Content = editor, ShowInTaskbar = false };
        int steals = 0;
        void Record(object? sender, EventArgs e) => steals++;
        work.Show();
        try
        {
            foreach (var display in Display.All().Concat(Display.All()))
            {
                work.Place(display.Work.Center);
                work.Activate();
                editor.Focus();
                await Until(() => Native.GetForegroundWindow() == work.Hwnd() && editor.IsKeyboardFocused, "test editor focus");
                host.Panel.Activated += Record;
                host.Icon.Activated += Record;
                host.Marker.Activated += Record;
                host.Switch(display);
                host.Icon.Activated -= Record;
                var center = display.Work.Center;
                host.Marker.Point(new(center.X, center.Y, center.X + 85, center.Y + 32), display, "Метка", false);
                host.Marker.Activated -= Record;
                host.Message("Ответ для чтения");
                await Task.Delay(150);
                host.Message("Ответ для чтения\nс продолжением");
                await Task.Delay(120);
                host.Panel.Activated -= Record;
                host.Marker.Hide();
                Assert(steals == 0 && Native.GetForegroundWindow() == work.Hwnd() && editor.IsKeyboardFocused,
                    $"reply at {display.Scale}, activated {steals}, editor {editor.IsKeyboardFocused}, " +
                    $"window {Native.GetForegroundWindow() == work.Hwnd()}");
                Assert(display.Work.Covers(host.Panel.Bounds()), "reply outside the display");
                host.Open();
                host.Submit("Перетащи этот блок в левый верхний угол");
                await Task.Delay(100);
                var moved = host.Panel.Bounds();
                Assert(moved.Left == display.Work.Left && moved.Top == display.Work.Top &&
                    host.Panel.Reply.Text.EndsWith("с продолжением"), "lost notification or wrong corner");
                host.Submit("Перемести уведомление вправо");
                host.Message("Следующий ответ");
                await Task.Delay(120);
                Assert(host.Panel.Bounds().Right == display.Work.Right &&
                    Native.GetForegroundWindow() == work.Hwnd() && editor.IsKeyboardFocused, "notification stole focus");
                host.Panel.Hide();
                Console.WriteLine($"Passive replies and movement {display.Scale} PASS");
            }
        }
        finally
        {
            host.Panel.Activated -= Record;
            host.Icon.Activated -= Record;
            host.Marker.Activated -= Record;
            work.Close();
            host.Command(LocalCommand.End);
            host.Switch(original);
            await FocusFixture();
        }
    }

    static async Task EditOverlays()
    {
        host.Activate();
        var screen = host.Screen;
        var point = screen.Work.Center;
        var foreground = Native.GetForegroundWindow();
        const string local = "Локальный результат 42057";
        try
        {
            host.Message(local);
            host.Marker.Point(new(point.X, point.Y, point.X + 80, point.Y + 24), screen, "Метка", false);
            await Task.Delay(150);
            var origin = host.Marker.Ring.PointToScreen(new(0, 0));
            using var planner = new ScriptedPlanner(
                request =>
                {
                    Assert(request.Available.Contains("annotate") && !request.History.Contains(local) &&
                        !request.Available.Contains(local) && !request.HasMedia, "overlay content sent to planner");
                    return PlanReply(new { action = "annotate", target = "text", value = "edit", x = 0, y = 0, size = 29,
                        risk = "low", confirm = false, reversible = true, others = false, reason = "Оформление" });
                },
                _ => PlanReply(new { action = "annotate", target = "marker", value = "edit", shape = "oval", x = 95,
                    risk = "low", confirm = false, reversible = true, others = false, reason = "Оформление" }),
                _ => PlanReply(ActionRow("annotate", "text", "hide")),
                _ => PlanReply(ActionRow("annotate", "text", "show")));
            async Task Apply(string speech)
            {
                host.Submit(speech);
                await Until(() => !host.Control.Running, speech);
                await Task.Delay(100);
                Assert(host.LastMessage == local && Native.GetForegroundWindow() == foreground, "message or focus lost");
            }

            await Apply("Сделай свою надпись крупнее и прижми к левому верхнему углу");
            Assert(host.Panel.Reply.FontSize == 29 && host.Panel.Bounds().Left == screen.Work.Left &&
                host.Panel.Bounds().Top == screen.Work.Top, "wrong text layout");
            await Apply("Сделай пометку овальной, а подпись сдвинь вправо");
            Assert(host.Marker.IsVisible && host.Marker.Oval.IsVisible &&
                (host.Marker.Outline.PointToScreen(new(0, 0)) - origin).Length <= 2, "highlight left original target");
            await Apply("Временно спрячь надпись");
            Assert(!host.Panel.IsVisible && host.Marker.IsVisible, "hid wrong output");
            await Apply("Теперь верни ту же надпись");
            Assert(host.Panel.IsVisible && host.Panel.Reply.FontSize == 29, "forgot text style");
            planner.Verify(4);
        }
        finally { host.Command(LocalCommand.End); }
    }

    static async Task VerifyAfterFocus()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Warn, 200, 200), Consent = new(), Exclusions = [] });
        const string status = "West.csv добавлен. Следующая ведомость East.csv.";
        foreach (var mode in new[] { "return", "away", "stop", "exclude" })
        {
            await Scene(0x8067, 0, "report ready");
            int first = JournalLines().Length;
            int sent = 0;
            var temporary = new Window { Width = 260, Height = 110, Top = 60, Left = 60,
                Title = "Проверка смены фокуса", ShowInTaskbar = false };
            async Task MoveAway()
            {
                temporary.Show();
                temporary.Activate();
                Assert(Native.GetForegroundWindow() == temporary.Hwnd(), "foreground transition");
                await Task.Delay(165);
                if (mode == "stop") host.Command(LocalCommand.Stop);
                if (mode == "exclude") host.Protection.Ignore(new(ExclusionType.Application, "Invoices"));
                if (mode == "away") return;
                temporary.Hide();
                await FocusFixture();
            }
            Task focus = Task.CompletedTask;
            void Observe(string message)
            {
                if (message != "invoked") return;
                sent++;
                focus = MoveAway();
            }
            using var planner = ScriptedPlanner.FromScreen(Execute("click", "Добавить West", status));
            host.Trace += Observe;
            try
            {
                host.Submit("Собери отчёт в этом окне по первой ведомости.");
                await Until(() => host.Pending != null || !host.Control.Running, "approval for focus test");
                Assert(host.Pending != null, "approval missing " + host.LastMessage);
                host.Respond(host.Pending!.Id, true);
                await Until(() => !host.Control.Running, "postcondition " + mode);
                await focus;
                var verified = host.LastMessage?.Contains(status) == true;
                Assert(verified == (mode == "return") && sent == 1 &&
                    JournalLines().Skip(first).SequenceEqual(["West imported"]), mode + " " + host.LastMessage);
                planner.Verify(1);
                Console.WriteLine($"Recovery after focus PASS: {mode}, verified {verified}, presses {sent}");
            }
            finally
            {
                host.Trace -= Observe;
                temporary.Close();
                host.Command(LocalCommand.End);
            }
        }
        await PassiveReplies();
        await EditOverlays();
    }
}
