using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task HandoffModes()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation, Tool.Input],
            Background = new() { ["invoices"] = Access.ReadOnlyInBackground }, Cloud = new(), Limits = new(),
            Consent = new(), Recording = new(), Exclusions = [] });
        var voice = new float[Speakers.Dimension];
        voice[8] = 1;
        var id = host.Voices.Save("Пример", [voice, voice, voice]);
        void Say(string words) => host.OnSpeech(new("utterance", Start: Environment.TickCount64,
            Text: words, Embedding: voice, Final: true, Words: []));
        host.Submit("Создай документ: Поле");
        await Until(() => !host.Control.Running && host.Drafts.Count == 1, "typing window");
        var draft = host.Drafts.Single();
        var cursor = Native.Cursor();

        void PressChoice(string caption)
        {
            var button = host.Panel.Choices.Children.OfType<Button>().Single(b => (string)b.Content == caption);
            Assert(button.IsEnabled && button.IsVisible, "button hidden " + caption);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        async Task Case(Transfer mode, string variation, int quiet, int warning)
        {
            host.Configure(host.Options with { Transfer = new(mode, quiet, warning) });
            await Scene(0x805b, 0, "lesson ready");
            int count = JournalLines().Length;
            await FocusOwned(draft.Hwnd(), Environment.ProcessId);
            draft.Editor.Focus();
            draft.Editor.Text = "";
            var point = draft.Bounds().Center;
            Assert(Native.TopAt(point) == draft.Hwnd() && SetCursorPos(point.X, point.Y), "cursor in draft");
            await Task.Delay(130);
            int next = 0;
            bool confirm = variation == "consent";
            host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
            {
                if (next == 0)
                {
                    var q = PromptSnapshot.Read(request);
                    Assert(q.Available.Contains("switch") && !q.Available.Contains("aerisnotes") &&
                        q.Screen.Length == 0, "missing switch or leaked other apps " + q.Available);
                }
                var response = Interlocked.Increment(ref next) switch
                {
                    1 => PlanReply(ActionRow("switch", "invoices")),
                    2 => PlanReply(confirm ? ActionRow("click", "Следующий пример") : ActionRow("on", "Фильтр")),
                    _ => Answer("Готово.")
                };
                return Task.FromResult(response);
            });
            int start = events.Count;
            double Now() => timer.Elapsed.TotalMilliseconds;
            var expected = "";
            double last = 0;
            void InDraft()
            {
                Assert(Native.GetForegroundWindow() == draft.Hwnd() && draft.Editor.IsKeyboardFocused &&
                    Last == "lesson ready" && Native.Cursor() == point, "input lost " + variation + " " + host.LastMessage);
            }
            async Task Type(char c)
            {
                InDraft();
                Assert(host.Control.State().State is WaitReason.Yield or WaitReason.Countdown or WaitReason.NeedPermission,
                    "not waiting " + host.LastMessage);
                var keys = new Key[] { new() { Type = 1, Flags = 4, Scan = c }, new() { Type = 1, Flags = 6, Scan = c } };
                last = Now();
                Assert(SendInput(2, keys, Marshal.SizeOf<Key>()) == 2, "draft input");
                expected += c;
                await Until(() => draft.Editor.Text == expected, "draft text", 550);
            }

            host.Submit(confirm ? "В Invoices перейди к таблице и нажми Следующий пример" :
                "В Invoices перейди к таблице и включи фильтр");
            await Until(() => host.Panel.Choices.Children.Count > 0 && host.LastMessage != null || !host.Control.Running,
                "transfer requested");
            Assert(host.Control.Running && host.Pending == null && next == 1, "expected transfer " + host.LastMessage);
            foreach (char c in "АБ12") { await Type(c); await Task.Delay(75); }
            bool manual = mode == Transfer.Explicit || variation == "hold";
            if (manual)
            {
                if (variation == "hold") Say("Не бери управление");
                await Task.Delay(quiet + warning + 180);
                InDraft();
                Assert(host.Control.State().State == WaitReason.NeedPermission, "timeout overrode keep");
                last = Now();
                if (variation == "button") PressChoice("Передать сейчас");
                else Say("Передаю управление");
            }
            else if (mode == Transfer.Warn)
            {
                await Until(() => host.LastMessage!.StartsWith("Возьму управление"), "countdown");
                Assert(host.Panel.IsVisible && host.Screen.Work.Covers(host.Panel.Bounds()), "countdown position");
                await Task.Delay(warning / 3);
                InDraft();
                if (variation == "stop")
                {
                    Say(host.Options.Commands[LocalCommand.Stop]);
                    await Task.Delay(quiet + warning + 250);
                    InDraft();
                    Assert(!host.Control.Running && next == 1 && JournalLines().Length == count, "resumed after stop");
                    Console.WriteLine("Transfer stop PASS: no foreground or click after countdown");
                    return;
                }
                if (variation == "key") await Type('Я');
                if (variation == "mouse")
                {
                    last = Now();
                    Assert(SendInput(1, [new Key { Mouse = 1, Dx = 15, Dy = 11 }], Marshal.SizeOf<Key>()) == 1, "input motion");
                    await Until(() => Native.Cursor() != point, "mouse travel", 180);
                    point = Native.Cursor();
                    Assert(Native.TopAt(point) == draft.Hwnd(), "cursor left draft");
                }
                if (variation == "pointer")
                {
                    point = new(point.X + 26, point.Y + 15);
                    last = Now();
                    Assert(Native.TopAt(point) == draft.Hwnd() && SetCursorPos(point.X, point.Y), "move inside draft");
                }
                if (variation is "key" or "mouse" or "pointer")
                {
                    await Until(() => host.LastMessage!.StartsWith("Жду"), "countdown cleared", quiet);
                    await Task.Delay(warning * 2 / 3 + 40);
                    InDraft();
                }
            }
            await Until(() => host.Pending != null || !host.Control.Running, "transfer completion " + variation, 5400);
            if (confirm)
            {
                Assert(host.Pending != null, "focus granted consent " + host.LastMessage);
                Say("Передаю управление");
                await Task.Delay(300);
                Assert(Last == "lesson ready" && host.Pending != null && host.Panel.IsVisible, "grant authorized change");
                PressChoice("Подтвердить");
                await Until(() => !host.Control.Running, "after confirmation");
            }
            var trace = events.Skip(start).ToList();
            double notice = trace.LastOrDefault(x => x.Event == "countdown").Ms;
            Assert(trace.Count(e => e.Event == "foreground") == 1 && trace.Count(e => e.Event == "dispatch") == 1 &&
                JournalLines().Length == count + 1 && Last == (confirm ? "next lesson" : "student on") &&
                draft.Editor.Text == expected && Native.Cursor() == point, "lost handoff " + host.LastMessage + " " + Last);
            double focused = trace.Single(x => x.Event == "foreground").Ms - last;
            double dispatch = trace.Single(x => x.Event == "dispatch").Ms - last;
            bool countdown = mode == Transfer.Warn && !manual;
            int minimum = manual ? 0 : quiet + (countdown ? warning : 0);
            Assert(focused >= minimum - 18 && (!manual || focused < quiet) && (notice > 0) == countdown &&
                (!countdown || notice - last >= quiet - 18), "wrong transfer time " + focused + "/" + notice);
            Console.WriteLine($"Transfer {mode} {variation} {quiet}+{warning}ms notice={(notice > 0 ? notice - last : 0):F1} focus={focused:F1} click={dispatch:F1}");
        }

        try
        {
            await Case(Transfer.Explicit, "voice", 420, 230);
            await Case(Transfer.Explicit, "button", 360, 250);
            await Case(Transfer.Automatic, "auto", 360, 200);
            await Case(Transfer.Automatic, "hold", 320, 250);
            await Case(Transfer.Warn, "key", 390, 350);
            await Case(Transfer.Warn, "mouse", 480, 390);
            await Case(Transfer.Warn, "pointer", 390, 330);
            await Case(Transfer.Warn, "hold", 370, 290);
            await Case(Transfer.Warn, "stop", 320, 440);
            await Case(Transfer.Explicit, "consent", 390, 210);
            Console.WriteLine("Handoff PASS: three modes, text, mouse, repeated timer, explicit hold, stop, separate consent");
        }
        finally
        {
            host.Command(LocalCommand.End);
            host.SimulatedProvider = null;
            host.Voices.Delete(id);
            if (Native.TopAt(Native.Cursor()) == draft.Hwnd() || Native.TopAt(Native.Cursor()) == handle)
                SetCursorPos(cursor.X, cursor.Y);
            draft.Discard = true;
            draft.Close();
        }
    }
}
