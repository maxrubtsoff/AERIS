using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Aeris.ModelLab;

// Only windows of the processes created for this trial can receive packets.
// Only the client rectangle and its verified, non-activating popups within it. No clipboard, system shortcuts or shell access.
sealed class Window(string id, Process process, nint handle, string titlePrefix) : IDisposable
{
    internal string Id => id;
    internal int Pid => process.Id;
    internal PageControls? Page { get; init; }
    internal bool IsWeb { get; init; }
    internal IEnumerable<nint> ObservedHandles => observed.Select(p => p.Handle).Append(handle);
    internal string Title { get { process.Refresh(); return process.MainWindowTitle; } }
    internal bool Owned => !process.HasExited && Native.GetWindowThreadProcessId(handle, out int pid) != 0 && pid == process.Id;
    internal bool Active => Owned && Native.GetForegroundWindow() == handle;
    bool SameDocument => Title.TrimStart('*').StartsWith(titlePrefix, StringComparison.Ordinal);
    internal Rectangle Area() => Active ? BoundArea() : throw new InvalidOperationException("window unavailable");

    // Background inspection never grants screen capture or global input.
    internal Rectangle BoundArea()
    {
        Point origin = default;
        if (!Owned || Native.IsIconic(handle) || !SameDocument || !Native.GetClientRect(handle, out var r) || !Native.ClientToScreen(handle, ref origin)
            || r.Width is < 200 or > 4096 || r.Height is < 160 or > 2160)
            throw new InvalidOperationException("window unavailable");
        return new(origin, r.Size);
    }

    internal void Present(int width, int height)
    {
        if (!Owned) throw new InvalidOperationException("wrong owner");
        var work = Screen.PrimaryScreen!.WorkingArea;
        Native.ShowWindow(handle, 9);
        if (!Native.SetWindowPos(handle, 0, work.Left + 22, work.Top + 25,
            Math.Min(work.Width - 50, width), Math.Min(work.Height - 55, height), 0x40))
            throw new InvalidOperationException("placement");
    }

    internal async Task Focus(CancellationToken token)
    {
        if (!Owned) throw new InvalidOperationException("lost window");
        if (!Active)
        {
            Native.SetForegroundWindow(handle);
            await Task.Delay(250, token);
            if (!Active && Owned)
            {
                try
                {
                    await Task.Run(() => System.Windows.Automation.AutomationElement.FromHandle(handle).SetFocus(), token)
                        .WaitAsync(TimeSpan.FromSeconds(3), token);
                }
                catch (InvalidOperationException) { }
                if (!Active && Owned && Native.GetWindowRect(handle, out var r))
                {
                    // A background console may not transfer focus. Only a
                    // verified non-client title bar is eligible for activation.
                    Native.SetWindowPos(handle, -1, 0, 0, 0, 0, 19);
                    try
                    {
                        await Task.Delay(180, token);
                        var p = new Point((r.X + r.Width) / 2, r.Y + 20);
                        if (!Active && Owned && Native.WindowFromPoint(p) == handle &&
                            Native.SendMessageW(handle, 0x84, 0, (p.Y << 16) | (p.X & 65535)) == 2 &&
                            !Native.Down(Keys.LButton) && !Native.Down(Keys.RButton) &&
                            Native.SetCursorPos(p.X, p.Y) && Native.WindowFromPoint(Cursor.Position) == handle &&
                            Cursor.Position == p && Owned)
                            Native.Send([Packet.Mouse(2), Packet.Mouse(4)]);
                    }
                    finally { if (Owned) Native.SetWindowPos(handle, -2, 0, 0, 0, 0, 19); }
                }
            }
        }
        for (int i = 0; i < 10 && !Active; i++) await Task.Delay(100, token);
        if (!Active) throw new InvalidOperationException("focus lost");
    }

    readonly record struct Popup(nint Handle, Rectangle Bounds);
    List<Popup> observed = [];

    bool OwnedPopup(nint h)
    {
        const uint popup = 0x80000000, noActivate = 0x08000000;
        const int style = -16, extendedStyle = -20;
        const uint rootOwner = 3;
        return h != 0 && Native.GetWindowThreadProcessId(h, out int pid) != 0 && pid == process.Id &&
            (Native.GetWindowLong(h, style) & popup) != 0 &&
            (Native.GetWindowLong(h, extendedStyle) & noActivate) != 0 &&
            Native.GetAncestor(h, rootOwner) == handle;
    }

    List<Popup> CheckVisible(Rectangle area)
    {
        if (Area() != area || !Screen.FromHandle(handle).WorkingArea.Contains(area))
            throw new InvalidOperationException("frame changed");
        // Continue checking below each popup: an unrelated window can be
        // visible between it and the main client.
        var popups = new List<Popup>();
        bool reached = false, sameProcess = false;
        Native.EnumWindows((h, _) =>
        {
            if (h == handle) { reached = true; return false; }
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h) ||
                Native.DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (!Native.GetWindowRect(h, out var r)) return false;
            var bounds = Rectangle.FromLTRB(r.X, r.Y, r.Width, r.Height);
            if (!area.IntersectsWith(bounds)) return true;
            if (OwnedPopup(h))
            {
                popups.Add(new(h, bounds));
                return true;
            }
            sameProcess = Native.GetWindowThreadProcessId(h, out int pid) != 0 && pid == process.Id;
            return false;
        }, 0);
        if (!reached) throw new ObscuredException(sameProcess);
        return popups;
    }

    internal bool SamePopups(Rectangle area) => observed.SequenceEqual(CheckVisible(area));

    sealed class ObscuredException(bool own) : InvalidOperationException(own ? "application overlay" : "other window")
    {
        internal bool Own => own;
    }

    internal async Task<Bitmap> Observe(Rectangle area, CancellationToken token)
    {
        // Wait for transient overlays without resending the previous action.
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return Capture(area); }
            catch (ObscuredException ex) when (attempt < (ex.Own ? 60 : 20))
            {
                if (attempt == 0) Console.WriteLine($"waiting for unobscured window ({ex.Message})");
                await Task.Delay(150, token);
            }
        }
    }

    Bitmap Capture(Rectangle area)
    {
        var before = CheckVisible(area);
        var image = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        try
        {
            using (var graphics = Graphics.FromImage(image))
                graphics.CopyFromScreen(area.Location, Point.Empty, area.Size);
            if (!before.SequenceEqual(CheckVisible(area))) throw new ObscuredException(true);
            observed = before;
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    internal static Point Map(Rectangle area, int x, int y, bool pixels = false)
    {
        if (pixels)
        {
            if (x < 0 || y < 0 || x >= area.Width || y >= area.Height) throw new InvalidDataException("outside image");
            return new(area.Left + x, area.Top + y);
        }
        if (x is < 0 or > 1000 || y is < 0 or > 1000) throw new InvalidDataException("outside image");
        return new(area.Left + (int)Math.Round(x * (area.Width - 1) / 1000d),
            area.Top + (int)Math.Round(y * (area.Height - 1) / 1000d));
    }

    internal static Keys[] Chord(string key) => key switch
    {
        "ctrl+a" => [Keys.ControlKey, Keys.A], "ctrl+z" => [Keys.ControlKey, Keys.Z],
        "tab" => [Keys.Tab], "enter" => [Keys.Enter], "backspace" => [Keys.Back],
        "left" => [Keys.Left], "right" => [Keys.Right], "up" => [Keys.Up], "down" => [Keys.Down],
        "space" => [Keys.Space], "delete" => [Keys.Delete],
        _ => throw new InvalidDataException("key not available")
    };

    internal bool TryExecute(Move move, Rectangle area, CancellationToken token, bool pixels = false)
    {
        void Guard()
        {
            token.ThrowIfCancellationRequested();
            if (Native.Down(Keys.Escape) || Area() != area) throw new OperationCanceledException();
        }
        void Hit(Point p)
        {
            Guard();
            var root = Native.GetAncestor(Native.WindowFromPoint(p), 2);
            if (root != handle && !(observed.Any(w => w.Handle == root && w.Bounds.Contains(p)) && OwnedPopup(root)))
                throw new InvalidOperationException("occluded");
        }
        Guard();
        // Return false only before committing input, so the caller can request a new frame.
        if (!SamePopups(area)) return false;
        Keys[] held = [Keys.LButton, Keys.RButton, Keys.MButton, Keys.Menu, Keys.ControlKey, Keys.ShiftKey, Keys.LWin, Keys.RWin];
        if (held.Any(Native.Down)) throw new InvalidOperationException("input in use");
        if (move.action == "key")
        {
            var keys = Chord(move.text);
            Native.Send([.. keys.Select(k => Packet.Key(k, false)), .. keys.Reverse().Select(k => Packet.Key(k, true))]);
            return true;
        }
        if (move.action == "type")
        {
            if (move.text.Length is < 1 or > 120 || move.text.Any(char.IsControl)) throw new InvalidDataException();
            Native.Send([.. move.text.SelectMany(c => new[] { Packet.Text(c, false), Packet.Text(c, true) })]);
            return true;
        }
        if (move.action is not ("click" or "drag" or "move")) throw new InvalidDataException("unexpected operation");
        var a = Map(area, move.x, move.y, pixels);
        var b = move.action == "drag" ? Map(area, move.x2, move.y2, pixels) : a;
        int n = (int)Math.Ceiling(Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) / 6d);
        if (move.action == "drag" && n == 0) throw new InvalidDataException("empty drag");
        var points = Enumerable.Range(0, n + 1).Select(i => new Point(a.X + (b.X - a.X) * i / Math.Max(1, n),
            a.Y + (b.Y - a.Y) * i / Math.Max(1, n))).ToArray();
        foreach (var p in points) Hit(p);
        // Deliver a real motion event before pressing. Setting the cursor coordinates
        // alone can leave the destination without a pointer-enter event.
        Native.Send([Packet.Move(a)]);
        Thread.Sleep(55);
        Guard();
        if (Cursor.Position != a || held.Any(Native.Down)) throw new OperationCanceledException();
        if (move.action == "move") return true;
        if (!SamePopups(area)) return false;
        Hit(a);
        if (move.action == "click") { Native.Send([Packet.Mouse(2), Packet.Mouse(4)]); return true; }
        try
        {
            Native.Send([Packet.Mouse(2)]);
            Thread.Sleep(35);
            for (int i = 1; i < points.Length; i++)
            {
                Hit(points[i]);
                if (!Native.Down(Keys.LButton) || Cursor.Position != points[i - 1])
                    throw new OperationCanceledException("drag interrupted");
                Native.Send([Packet.Move(points[i])]);
                Thread.Sleep(6);
            }
            Hit(b);
            if (!Native.Down(Keys.LButton) || Cursor.Position != b)
                throw new OperationCanceledException("drag endpoint not reached");
        }
        finally { Native.Send([Packet.Mouse(4)]); }
        return true;
    }

    public void Dispose()
    {
        // Never discard an unsaved document or confirm a dialog.
        if (Owned) Native.ShowWindow(handle, 7);
        Page?.Dispose();
        process.Dispose();
    }

    internal void Close() { if (Owned && SameDocument) process.CloseMainWindow(); }
}

[StructLayout(LayoutKind.Explicit, Size = 40)]
struct Packet
{
    [FieldOffset(0)] uint type;
    [FieldOffset(8)] int x;
    [FieldOffset(12)] int y;
    [FieldOffset(8)] ushort key;
    [FieldOffset(10)] ushort scan;
    [FieldOffset(12)] uint keyboardFlags;
    [FieldOffset(20)] uint mouseFlags;
    internal static Packet Move(Point point)
    {
        var desktop = SystemInformation.VirtualScreen;
        return new() { x = (int)(((long)(point.X - desktop.Left) * 65536 + 32768) / desktop.Width),
            y = (int)(((long)(point.Y - desktop.Top) * 65536 + 32768) / desktop.Height), mouseFlags = 0xC001 };
    }
    internal static Packet Mouse(uint flags) => new() { mouseFlags = flags };
    internal static Packet Key(Keys k, bool up) => new() { type = 1, key = (ushort)k, keyboardFlags = up ? 2u : 0 };
    internal static Packet Text(char c, bool up) => new() { type = 1, scan = c, keyboardFlags = up ? 6u : 4u };
}

static class Native
{
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static extern uint GetWindowLong(nint h, int index);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] internal static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, int flags);
    [DllImport("user32.dll")] internal static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] internal static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(nint h, out Rectangle r);
    [DllImport("user32.dll")] internal static extern nint SendMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] internal static extern bool GetClientRect(nint h, out Rectangle r);
    [DllImport("user32.dll")] internal static extern bool ClientToScreen(nint h, ref Point p);
    internal delegate bool Callback(nint h, nint data);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(Callback callback, nint data);
    [DllImport("user32.dll")] internal static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint h);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(nint h, int attr, out int result, int size);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] internal static extern nint GetAncestor(nint h, uint kind);
    [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Packet[] entries, int size);
    internal static bool Down(Keys key) => GetAsyncKeyState((int)key) < 0;
    internal static void Send(Packet[] entries)
    {
        if (!Environment.Is64BitProcess || SendInput((uint)entries.Length, entries, 40) != entries.Length)
            throw new InvalidOperationException("incomplete input");
    }
}
