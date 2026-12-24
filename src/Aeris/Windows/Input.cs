using System.Runtime.InteropServices;
using Aeris.Core;

namespace Aeris.Windows;

internal enum Dispatch { Blocked, Submitted, Partial }
internal readonly record struct Typed(int Count, bool Partial);

internal sealed class Input
{
    // Native INPUT layout for the win-x64 desktop build.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Packet
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int MouseData;
        [FieldOffset(20)] public uint MouseFlags;
        [FieldOffset(32)] public nint MouseTag;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
        [FieldOffset(24)] public nint KeyTag;
    }
    [DllImport("user32")] static extern uint SendInput(uint count, Packet[] packet, int size);

    readonly Control gate;
    const uint LeftDown = 2, LeftUp = 4, RightDown = 8, RightUp = 16;
    readonly Func<Packet[], uint> send;
    readonly bool simulated;
    volatile Packet[]? release;
    internal bool Held => release != null;
    internal Input(Control control, Func<Packet[], uint>? submit = null)
    {
        simulated = submit != null;
        send = submit ?? (packets => SendInput((uint)packets.Length, packets, 40));
        gate = control;
        control.Release += Release;
    }

    static Packet Mouse(uint flags) => new() { MouseFlags = flags, MouseTag = (nint)Interrupts.InputTag };
    static Packet Move(Pixel p)
    {
        static int Absolute(int x, int start, int span) => (int)Math.Clamp(((long)(x - start) * 65536 + 32768) / span, 0, 65535);
        var packet = Mouse(0xC001); // absolute, virtual desktop, move
        packet.X = Absolute(p.X, Native.GetSystemMetrics(76), Native.GetSystemMetrics(78));
        packet.Y = Absolute(p.Y, Native.GetSystemMetrics(77), Native.GetSystemMetrics(79));
        return packet;
    }

    internal static bool Free() => new[] { 1, 2, 4, 5, 6, 16, 17, 18, 91, 92 }.All(key => Native.GetAsyncKeyState(key) >= 0);
    bool Send(params Packet[] packets) => !Held && send(packets) == packets.Length;
    void Release()
    {
        if (release is not { } pending) return;
        int sent = (int)send(pending);
        release = sent >= pending.Length ? null : pending[sent..];
    }

    // Before any new input, account for the prefix Windows actually accepted.
    // Send an up event only for our unmatched down, never for a rejected press.
    Dispatch Balanced(Packet[] packets, int moves = 0)
    {
        if (Held) return Dispatch.Blocked;
        int sent = (int)send(packets);
        // An accepted cursor move alone cannot have pressed the button.
        if (sent <= moves) return Dispatch.Blocked;
        if (sent == packets.Length) return Dispatch.Submitted;
        if (sent > moves && (sent - moves) % 2 == 1)
        {
            release = [packets[sent]];
            Release();
        }
        return Dispatch.Partial;
    }

    internal Dispatch Click(Permit pass, nint window, Pixel p, Func<bool> scope, MouseOperation? button = null)
    {
        var result = Dispatch.Blocked;
        if (!scope() || !Free()) return result;
        gate.Commit(pass, () =>
        {
            if (Native.TopAt(p) != window || Native.GetForegroundWindow() != window || !Free()) return;
            result = button switch
            {
                MouseOperation.Hover => Send(Move(p)) ? Dispatch.Submitted : Dispatch.Blocked,
                MouseOperation.Context => Balanced([Move(p), Mouse(RightDown), Mouse(RightUp)], moves: 1),
                MouseOperation.Double => Balanced([Move(p), Mouse(LeftDown), Mouse(LeftUp), Mouse(LeftDown), Mouse(LeftUp)], moves: 1),
                _ => Balanced([Move(p), Mouse(LeftDown), Mouse(LeftUp)], moves: 1)
            };
        });
        return result;
    }

    // Each button pair gets a fresh permit check. Repositioning during a
    // double click could turn its second half into an unrelated command.
    internal bool Point(Permit pass, nint window, nint child, Pixel point, MouseOperation operation, long deadline = long.MaxValue)
    {
        bool ok = false;
        return gate.Commit(pass, () =>
        {
            if (Held || !Free() || !Native.FreePointer(window) || child == 0 ||
                Native.TopAt(point) != window || Native.WindowFromPoint(point) != child) return;
            if (operation == MouseOperation.Hover)
            {
                ok = Send(Move(point));
                return;
            }
            if (!Native.GetCursorPos(out var current) || !current.Near(point) ||
                Native.TopAt(current) != window || Native.WindowFromPoint(current) != child ||
                Native.ButtonsSwapped || Environment.TickCount64 >= deadline) return;
            bool right = operation == MouseOperation.Context;
            var up = right ? RightUp : LeftUp;
            ok = Balanced([Mouse(right ? RightDown : LeftDown), Mouse(up)]) == Dispatch.Submitted;
        }) && ok;
    }

    internal bool Wheel(Permit pass, nint window, nint child, Pixel point, bool down)
    {
        var wheel = Mouse(0x800);
        wheel.MouseData = down ? -120 : 120;
        bool sent = false;
        return gate.Commit(pass, () =>
        {
            if (!Free() || Native.GetForegroundWindow() != window || Native.TopAt(point) != window ||
                Native.WindowFromPoint(point) != child) return;
            sent = Send(Move(point), wheel);
        }) && sent;
    }

    internal static Packet[] KeyPackets(KeyChord key)
    {
        static Packet Down(ushort code, bool extended = false) => new()
        {
            Type = 1, Vk = code, KeyFlags = extended ? 1u : 0u, KeyTag = (nint)Interrupts.InputTag
        };
        List<Packet> packets = [];
        if (key.Win) packets.Add(Down(0x5B, extended: true));
        if (key.Control) packets.Add(Down(0x11));
        if (key.Alt) packets.Add(Down(0x12));
        if (key.Shift) packets.Add(Down(0x10));
        packets.Add(Down(key.Code, key.Extended));
        for (int i = packets.Count - 1; i >= 0; i--)
        {
            var up = packets[i];
            up.KeyFlags |= 2;
            packets.Add(up);
        }
        return [.. packets];
    }

    internal Dispatch Shortcut(Permit pass, nint window, nint focus, KeyChord key)
    {
        var packets = KeyPackets(key);
        Dispatch result = Dispatch.Blocked;
        gate.Commit(pass, () =>
        {
            if (Held || focus == 0 || Native.GetForegroundWindow() != window || Fields.KeyFocus(window) != focus ||
                !Free() || Native.GetAsyncKeyState(key.Code) < 0) return;
            int sent = (int)send(packets);
            if (sent == 0) return;
            if (sent == packets.Length) { result = Dispatch.Submitted; return; }
            // Only our outstanding downs are released, in reverse order.
            int held = Math.Min(sent, packets.Length - sent);
            release = packets[^held..];
            Release();
            result = Dispatch.Partial;
        });
        return result;
    }

    internal bool Arrow(Permit pass, nint window, nint child, Direction direction)
    {
        ushort code = direction switch
        {
            Direction.Left => 0x25, Direction.Up => 0x26, Direction.Right => 0x27, Direction.Down => 0x28,
            _ => throw new ArgumentOutOfRangeException(nameof(direction))
        };
        var down = new Packet { Type = 1, Vk = code, KeyFlags = 1, KeyTag = (nint)Interrupts.InputTag };
        var up = down;
        up.KeyFlags |= 2;
        bool sent = false;
        return gate.Commit(pass, () =>
        {
            if (child == 0 || Native.GetForegroundWindow() != window || Fields.FocusedChild(window) != child ||
                !Free() || Native.GetAsyncKeyState(code) < 0) return;
            sent = Balanced([down, up]) == Dispatch.Submitted;
        }) && sent;
    }

    internal async Task<bool> Drag(Permit pass, nint window, Pixel from, Pixel to, Func<Pixel, bool> scope)
    {
        var points = Enumerable.Range(0, 17).Select(i =>
            new Pixel(from.X + (to.X - from.X) * i / 16, from.Y + (to.Y - from.Y) * i / 16)).ToArray();
        return await TracePath(pass, window, points, scope, drawing: false) == Dispatch.Submitted;
    }

    internal async Task<Dispatch> TracePath(Permit pass, nint window, Pixel[] points, Func<Pixel, bool> scope, bool drawing = true)
    {
        if (points.Length < 2 || !scope(points[0]) || !scope(points[^1]) || !Free()) return Dispatch.Blocked;
        var from = points[0];
        bool started = false, done = false;
        try
        {
            bool Ready() => Free() && Native.GetForegroundWindow() == window && Native.TopAt(from) == window &&
                (!drawing || !Native.ButtonsSwapped && Native.FreePointer(window));
            // Give the destination its own motion event before button-down.
            bool positioned = false;
            if (!gate.Commit(pass, () => positioned = Ready() && Send(Move(from))) || !positioned)
                return Dispatch.Blocked;
            await Task.Delay(55, pass.Owner.Cancellation);
            if (!scope(from)) return Dispatch.Blocked;
            gate.Commit(pass, () =>
            {
                if (!Ready() || !Native.GetCursorPos(out var current) || !current.Near(from) ||
                    Native.TopAt(current) != window || !scope(current)) return;
                started = Send(Mouse(LeftDown));
                if (started) release = [Mouse(LeftUp)];
            });
            if (!started) return Dispatch.Blocked;
            await Task.Delay(30, pass.Owner.Cancellation);
            for (int i = 1; i < points.Length; i++)
            {
                await Task.Delay(drawing ? 5 : 14, pass.Owner.Cancellation);
                var p = points[i];
                if (!scope(p)) return Dispatch.Partial;
                var move = Move(p);
                if (drawing) move.MouseFlags |= 0x2000; // MOUSEEVENTF_MOVE_NOCOALESCE preserves corners.
                bool moved = false;
                if (!gate.Commit(pass, () => moved = Native.GetForegroundWindow() == window && Native.TopAt(p) == window
                    && Held && send([move]) == 1) || !moved) return Dispatch.Partial;
            }
            return gate.Commit(pass, () => { Release(); done = !Held; }) && done
                ? Dispatch.Submitted : Dispatch.Partial;
        }
        finally { if (!done) gate.Commit(pass, Release); }
    }

    internal async Task<Typed> Type(Permit pass, string text, Func<bool> scope, Func<bool> sameFocus)
    {
        if (text.Any(char.IsControl)) return default;
        int count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!scope() || !Free()) break;
            var packets = rune.ToString().SelectMany(c => new[]
            {
                new Packet { Type = 1, Scan = c, KeyFlags = 4, KeyTag = (nint)Interrupts.InputTag },
                new Packet { Type = 1, Scan = c, KeyFlags = 6, KeyTag = (nint)Interrupts.InputTag }
            }).ToArray();
            var result = Dispatch.Blocked;
            gate.Commit(pass, () =>
            {
                if (Free() && sameFocus()) result = Balanced(packets);
            });
            if (result == Dispatch.Partial) return new(count, true);
            if (result == Dispatch.Blocked) break;
            count += rune.Utf16SequenceLength;
            // Pace real SendInput one character at a time (12 ms) so Win11 RichEdit/Notepad
            // never drops or duplicates burst characters while checking takeover before each char.
            if (!simulated) await Task.Delay(12, pass.Owner.Cancellation);
            else if (count % 4 == 0) await Task.Delay(3, pass.Owner.Cancellation);
        }
        return new(count, false);
    }

    internal Dispatch ClickDirect(Permit pass, Pixel p, MouseOperation? button = null)
    {
        var result = Dispatch.Blocked;
        if (!Free()) return result;
        gate.Commit(pass, () =>
        {
            if (Held || !Free()) return;
            result = button switch
            {
                MouseOperation.Hover => Send(Move(p)) ? Dispatch.Submitted : Dispatch.Blocked,
                MouseOperation.Context => Balanced([Move(p), Mouse(RightDown), Mouse(RightUp)], moves: 1),
                MouseOperation.Double => Balanced([Move(p), Mouse(LeftDown), Mouse(LeftUp), Mouse(LeftDown), Mouse(LeftUp)], moves: 1),
                _ => Balanced([Move(p), Mouse(LeftDown), Mouse(LeftUp)], moves: 1)
            };
        });
        return result;
    }

    internal bool WheelDirect(Permit pass, Pixel p, bool down)
    {
        var wheel = Mouse(0x800);
        wheel.MouseData = down ? -120 : 120;
        bool sent = false;
        return gate.Commit(pass, () =>
        {
            if (Held || !Free()) return;
            sent = Send(Move(p), wheel);
        }) && sent;
    }

    internal Dispatch ShortcutDirect(Permit pass, KeyChord key)
    {
        var packets = KeyPackets(key);
        Dispatch result = Dispatch.Blocked;
        gate.Commit(pass, () =>
        {
            if (Held || !Free()) return;
            int sent = (int)send(packets);
            if (sent == 0) return;
            if (sent == packets.Length) { result = Dispatch.Submitted; return; }
            int held = Math.Min(sent, packets.Length - sent);
            release = packets[^held..];
            Release();
            result = Dispatch.Partial;
        });
        return result;
    }

    internal async Task<Dispatch> TracePathDirect(Permit pass, Pixel[] points, Func<bool> alive, bool drawing = true)
    {
        if (points.Length < 2 || !alive() || !Free()) return Dispatch.Blocked;
        var from = points[0];
        bool started = false, done = false;
        try
        {
            bool positioned = false;
            if (!gate.Commit(pass, () => positioned = Free() && Send(Move(from))) || !positioned)
                return Dispatch.Blocked;
            await Task.Delay(20, pass.Owner.Cancellation);
            if (!alive()) return Dispatch.Blocked;
            gate.Commit(pass, () =>
            {
                if (!Free()) return;
                started = Send(Mouse(LeftDown));
                if (started) release = [Mouse(LeftUp)];
            });
            if (!started) return Dispatch.Blocked;
            await Task.Delay(15, pass.Owner.Cancellation);
            for (int i = 1; i < points.Length; i++)
            {
                await Task.Delay(drawing ? 4 : 10, pass.Owner.Cancellation);
                if (!alive()) return Dispatch.Partial;
                var move = Move(points[i]);
                if (drawing) move.MouseFlags |= 0x2000;
                bool moved = false;
                if (!gate.Commit(pass, () => moved = Held && send([move]) == 1) || !moved) return Dispatch.Partial;
            }
            return gate.Commit(pass, () => { Release(); done = !Held; }) && done
                ? Dispatch.Submitted : Dispatch.Partial;
        }
        finally { if (!done) gate.Commit(pass, Release); }
    }

    internal async Task<Typed> TypeDirect(Permit pass, string text, Func<bool> alive)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        int count = 0;
        var enterPackets = KeyPackets(new(0x0D, false, false, false));
        var tabPackets = KeyPackets(new(0x09, false, false, false));
        foreach (var rune in normalized.EnumerateRunes())
        {
            if (!alive() || !Free()) break;
            Packet[] packets = rune.Value == '\n' ? enterPackets
                : rune.Value == '\t' ? tabPackets
                : rune.ToString().SelectMany(c => new[]
                {
                    new Packet { Type = 1, Scan = c, KeyFlags = 4, KeyTag = (nint)Interrupts.InputTag },
                    new Packet { Type = 1, Scan = c, KeyFlags = 6, KeyTag = (nint)Interrupts.InputTag }
                }).ToArray();
            var result = Dispatch.Blocked;
            gate.Commit(pass, () =>
            {
                if (!Held && Free()) result = Balanced(packets);
            });
            if (result == Dispatch.Partial) return new(count, true);
            if (result == Dispatch.Blocked) break;
            count += rune.Utf16SequenceLength;
            if (!simulated) await Task.Delay(4, pass.Owner.Cancellation);
            else if (count % 4 == 0) await Task.Delay(2, pass.Owner.Cancellation);
        }
        return new(count, false);
    }
}
