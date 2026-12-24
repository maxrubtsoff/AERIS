using Aeris.Windows;
using System.Windows.Automation;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Delivery()
    {
        string code = await MouseScene(0);
        await FocusFixture();
        var root = AutomationElement.FromHandle(handle);
        var item = root.FindFirst(TreeScope.Descendants, new PropertyCondition(
            AutomationElement.NameProperty, "Cobalt " + code)) ?? throw new InvalidOperationException("missing row");
        var bounds = item.Current.BoundingRectangle;
        var start = new Pixel((int)bounds.Left + 20, (int)bounds.Top + (int)bounds.Height / 2);
        var end = new Pixel(start.X + 32, start.Y);
        var gate = new Control();
        var input = new Input(gate);
        var permit = await gate.WaitAsync(gate.Begin());
        int n = JournalLines().Length;
        var selection = (SelectionItemPattern)item.GetCurrentPattern(SelectionItemPattern.Pattern);
        var before = Native.Cursor();
        Assert(DirectControls.Submit(selection, "select", "", () => Native.GetForegroundWindow() == handle),
            "direct select");
        await Until(() => selection.Current.IsSelected, "selection");
        Assert(Native.Cursor() == before && !JournalLines().Skip(n).Any(l => l.StartsWith("down ")), "pointer used for select");
        Assert(await input.Drag(permit, handle, start, end, p => Native.TopAt(p) == handle &&
            bounds.Contains(p.X, p.Y)), "drag rejected");
        await Until(() => JournalLines().Skip(n).Contains("up Left Cobalt " + code), "release");
        Assert(JournalLines().Skip(n).Count(l => l.StartsWith("down Left ")) == 1 && !input.Held, "duplicate drag");
        gate.Stop();
        Console.WriteLine("Direct selection and real drag PASS");
    }

    sealed class InterruptedInput
    {
        readonly List<Input.Packet[]> calls = [];

        internal uint Send(Input.Packet[] packets)
        {
            calls.Add(packets);
            return calls.Count == 1 ? (uint)packets.Length - 1 : (uint)packets.Length;
        }

        internal async Task Verify()
        {
            host.Configure(host.Options with { Tools = [Tool.Input], Transfer = new(Transfer.Automatic, 110, 0) });
            string initial = Last;
            host.Submit("Нажми фильтр");
            await Until(() => !host.Control.Running, "partial mouse action");
            Assert(calls.Count == 2 && calls[0].Length == 3 && calls[1] is [{ MouseFlags: 4 }] &&
                Last == initial && host.LastMessage == Report.Unknown.Text, "unverified click " + host.LastMessage);
            host.Command(LocalCommand.End);
            calls.Clear();
            await Scene(0x805f, 0, "keyboard 0");
            host.Submit("Набери в активном поле «Sky»");
            await Until(() => host.Pending != null || !host.Control.Running, "approve synthetic text");
            Assert(host.Pending != null, "missing review");
            host.Respond(host.Pending!.Id, true);
            await Until(() => !host.Control.Running, "partial text entry");
            Assert(calls.Count == 2 && calls[1] is [{ Type: 1, KeyFlags: 6, Scan: (ushort)'S' }] &&
                Last == "keyboard 0" && host.LastMessage == Report.Unknown.Text, "unverified typing " + host.LastMessage);
            host.Command(LocalCommand.End);
            Console.WriteLine("No replay of partial click or text PASS");
        }
    }

    // Windows supplies the real window, foreground and key state. No test
    // packet reaches the system queue, including the recovery releases.
    static async Task ShortInput()
    {
        await FocusFixture();
        Assert(Native.GetWindowRect(handle, out var area), "fixture area");
        var point = area.Center;
        Assert(Native.TopAt(point) == handle, "fixture covered");
        await Until(Input.Free, "physical input");
        var gate = new Control();
        var job = gate.Begin();
        var permit = await gate.WaitAsync(job);
        var results = new Queue<uint>();
        var attempts = new List<Input.Packet[]>();
        var input = new Input(gate, packets =>
        {
            attempts.Add(packets);
            uint count = results.Dequeue();
            Assert(count <= packets.Length, "invalid simulated result");
            return count;
        });

        void Arrange(params uint[] counts)
        {
            Assert(results.Count == 0 && !input.Held, "unbalanced before case");
            attempts.Clear();
            foreach (var count in counts) results.Enqueue(count);
        }

        for (uint count = 0; count <= 3; count++)
        {
            Arrange(count);
            if (count == 2) results.Enqueue(1);
            var outcome = input.Click(permit, handle, point, () => true);
            Assert(outcome == (count switch { 0 or 1 => Dispatch.Blocked, 3 => Dispatch.Submitted, _ => Dispatch.Partial }),
                "incorrect click outcome " + count);
            Assert(attempts.Count == (count == 2 ? 2 : 1) && (count != 2 || attempts[1] is [{ MouseFlags: 4 }]),
                "unsolicited mouse release");
        }

        var focus = Fields.KeyFocus(handle);
        Assert(focus != 0, "missing keyboard focus");
        var chord = KeyChord.Parse("ctrl+shift+left")!.Value;
        for (uint count = 0; count <= 6; count++)
        {
            Arrange(count);
            uint held = Math.Min(count, 6 - count);
            if (held > 0) results.Enqueue(held);
            var outcome = input.Shortcut(permit, handle, focus, chord);
            Assert(outcome == (count switch { 0 => Dispatch.Blocked, 6 => Dispatch.Submitted, _ => Dispatch.Partial }),
                "incorrect shortcut outcome");
            Assert(attempts[0] is [{ Vk: 17 }, { Vk: 16 }, { Vk: 37, KeyFlags: 1 }, { Vk: 37, KeyFlags: 3 },
                { Vk: 16, KeyFlags: 2 }, { Vk: 17, KeyFlags: 2 }], "incorrect shortcut packets");
            Assert(attempts.Count == (held == 0 ? 1 : 2) && (held == 0 ||
                attempts[1].SequenceEqual(attempts[0].TakeLast((int)held))), "incorrect modifier release");
        }

        foreach (var text in new[] { "Щ", "🌿" })
        {
            uint total = (uint)text.Length * 2;
            for (uint count = 0; count <= total; count++)
            {
                Arrange(count);
                if (count % 2 == 1) results.Enqueue(1);
                var actual = await input.Type(permit, text, () => true, () => true);
                Assert(actual.Count == (count == total ? text.Length : 0) && actual.Partial == (count > 0 && count < total),
                    "incorrect text outcome");
                Assert(attempts.Count == 1 + count % 2 && (count % 2 == 0 ||
                    attempts[1] is [{ Type: 1, KeyFlags: 6 }] && attempts[1][0].Scan == text[(int)(count / 2)]),
                    "wrong Unicode correction");
            }
        }

        Arrange(2, 1, 1);
        Assert(await input.Type(permit, "АБВ", () => true, () => true) == new Typed(1, true) &&
            attempts.Count == 3 && attempts[^1][0].Scan == 'Б', "continued after incomplete letter");

        Arrange(0);
        Assert(!await input.Drag(permit, handle, point, point, _ => true) && attempts.Count == 1,
            "pressed after a rejected motion");
        Arrange(1);
        int checks = 0;
        Assert(!await input.Drag(permit, handle, point, point, _ => ++checks <= 2) &&
            attempts.Count == 1 && attempts[0] is [{ MouseFlags: 0xC001 }], "pressed after target change");

        Arrange(2, 0, 1);
        Assert(input.Click(permit, handle, point, () => true) == Dispatch.Partial && input.Held,
            "lost release not retained");
        Assert(input.Click(permit, handle, point, () => true) == Dispatch.Blocked && attempts.Count == 2,
            "additional click pending release");
        gate.Stop();
        Assert(!input.Held && attempts.Count == 3 && attempts[2] is [{ MouseFlags: 4 }], "stop did not release");
        Assert(input.Click(permit, handle, point, () => true) == Dispatch.Blocked && results.Count == 0,
            "injected after stop");
        Console.WriteLine("Partial input PASS: click, Unicode, drag and outstanding release");
    }
}
