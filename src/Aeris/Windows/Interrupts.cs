using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Aeris.Core;
using static Aeris.Windows.WindowHooks;

namespace Aeris.Windows;

internal readonly record struct Hotkey(uint Modifiers, uint Key);

// A separate pump keeps the emergency shortcut live even if the UI is busy.
// Do not read, decode or log user keystrokes. Only activity and our own packet tag matter.
internal sealed class Interrupts : IDisposable
{
    public const long InputTag = 0x41524953;
    readonly Thread thread;
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Control control;
    readonly Action<LocalCommand> command;
    readonly Action<bool> activity;
    readonly Func<bool> holdingInput;
    int mouseButtons;
    bool typing;
    volatile bool disposed;
    readonly Hook mouseHook, keyHook;
    Dispatcher pump = null!;
    nint mouse, keyboard;
    long stoppedThrough = -1;
    public long StoppedThrough => Volatile.Read(ref stoppedThrough);
    public bool Available => mouse != 0 && keyboard != 0;
    readonly Dictionary<int, LocalCommand> keys = [];

    public Interrupts(Control control, Action<LocalCommand> command, Action<bool> activity, Func<bool> holdingInput)
    {
        this.control = control;
        this.command = command;
        this.activity = activity;
        this.holdingInput = holdingInput;
        mouseHook = Mouse;
        keyHook = Key;
        thread = new Thread(Run) { Name = "AERIS • Стоп", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Task.GetAwaiter().GetResult();
    }

    void Run()
    {
        try
        {
            pump = Dispatcher.CurrentDispatcher;
            mouse = SetWindowsHookExW(14, mouseHook, GetModuleHandleW(null), 0);
            keyboard = SetWindowsHookExW(13, keyHook, GetModuleHandleW(null), 0);
            ComponentDispatcher.ThreadFilterMessage += Filter;
            ready.TrySetResult();
            Dispatcher.Run();
        }
        catch (Exception e) { ready.TrySetException(e); }
        finally
        {
            Clear();
            if (mouse != 0) UnhookWindowsHookEx(mouse);
            if (keyboard != 0) UnhookWindowsHookEx(keyboard);
            ComponentDispatcher.ThreadFilterMessage -= Filter;
            // Fail-safe: if the emergency hook loop terminates unexpectedly, stop input immediately.
            if (!disposed)
            {
                Volatile.Write(ref stoppedThrough, Environment.TickCount64);
                control.Stop();
            }
        }
    }

    void Clear()
    {
        foreach (var id in keys.Keys) UnregisterHotKey(0, id);
        keys.Clear();
    }

    public LocalCommand[] SetKeys(Dictionary<LocalCommand, Hotkey> shortcuts) => pump.Invoke(() =>
    {
        Clear();
        var failed = new List<LocalCommand>();
        foreach (var (cmd, key) in shortcuts)
        {
            int id = 100 + (int)cmd;
            if (RegisterHotKey(0, id, key.Modifiers | 0x4000, key.Key)) keys[id] = cmd;
            else failed.Add(cmd);
        }
        return failed.ToArray();
    });

    void Filter(ref MSG msg, ref bool handled)
    {
        if (msg.message != 0x312 || !keys.TryGetValue((int)msg.wParam, out var cmd)) return;
        if (cmd is LocalCommand.Stop or LocalCommand.End)
        {
            // Stamp the cutoff on the independent pump, before the dispatcher can admit
            // a delayed recognizer result from the interrupted utterance.
            Volatile.Write(ref stoppedThrough, Environment.TickCount64);
            control.Stop();
        }
        if (cmd == LocalCommand.Pause) control.Pause();
        command(cmd);
        handled = true;
    }

    void Human(bool motion = false)
    {
        if (motion && mouseButtons != 0 && Input.Free()) mouseButtons = 0;
        if (motion && typing && Input.Free()) typing = false;
        control.HumanInput(motion, typing || mouseButtons != 0, holdingInput);
        activity(motion);
    }

    nint Mouse(int code, nint w, nint data)
    {
        const int MouseMove = 0x0200;
        if (code >= 0 && Marshal.ReadIntPtr(data, 24) != InputTag)
        {
            mouseButtons = w switch
            {
                0x201 => mouseButtons | 1, 0x202 => mouseButtons & ~1,
                0x204 => mouseButtons | 2, 0x205 => mouseButtons & ~2,
                0x207 => mouseButtons | 4, 0x208 => mouseButtons & ~4,
                0x20B => mouseButtons | 8, 0x20C => mouseButtons & ~8,
                _ => mouseButtons
            };
            Human(w == MouseMove);
        }
        return CallNextHookEx(0, code, w, data);
    }

    nint Key(int code, nint w, nint data)
    {
        if (code >= 0 && w is 0x100 or 0x104 or 0x101 or 0x105 && Marshal.ReadIntPtr(data, 16) != InputTag)
        {
            // Track activity only, never inspect the key or its text.
            typing = w is 0x100 or 0x104;
            Human();
        }
        return CallNextHookEx(0, code, w, data);
    }

    public void Dispose()
    {
        disposed = true;
        pump.BeginInvokeShutdown(DispatcherPriority.Send);
        thread.Join(1500);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [DllImport("user32")] static extern bool RegisterHotKey(nint w, int id, uint modifiers, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint w, int id);
}
