using System.Runtime.InteropServices;

namespace Aeris.Windows;

// Observe only change notifications. No object text, accessibility queries or screen reads run on this callback.
internal sealed class ScreenEvents
{
    readonly List<nint> hooks = [];
    readonly EventHandler receive;
    long motion;
    internal event Action<nint>? WindowRenamed;
    internal bool TracksTitles { get; private set; }
    delegate void EventHandler(nint hook, uint type, nint handle, int item, int child, uint thread, uint time);

    [DllImport("user32")] static extern nint SetWinEventHook(uint first, uint last, nint module, EventHandler callback,
        uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);

    internal ScreenEvents(Action<nint, bool> changed)
    {
        receive = (_, type, handle, item, child, _, _) =>
        {
            if (handle == 0 || item is -8 or -9) return; // caret, cursor
            // An owner can be disabled behind its modal dialog. Forward
            // the identity change, never request the background caption.
            if (type == 0x800c && item == 0 && child == 0) WindowRenamed?.Invoke(handle);
            bool priority = type is 3 or 0x8002 or 0x800c;
            if (!priority && Environment.TickCount64 - motion < 45) return;
            var top = Native.GetAncestor(handle, 2);
            if (top == 0 || top != Native.GetForegroundWindow()) return;
            if (!priority) motion = Environment.TickCount64;
            changed(top, priority);
        };
    }

    internal void Start()
    {
        if (hooks.Count != 0) return;
        // Out of context. Delivered to the WPF message pump on this thread.
        void Listen(uint first, uint last)
        {
            var handle = SetWinEventHook(first, last, 0, receive, 0, 0, 0);
            if (handle != 0) hooks.Add(handle);
            if (last == 0x800c) TracksTitles = handle != 0;
        }
        Listen(3, 3); // foreground
        Listen(0x8002, 0x8003); // show, hide
        Listen(0x800b, 0x800c); // location, name
        Listen(0x800e, 0x800e); // value
    }

    internal void Stop()
    {
        foreach (var hook in hooks) UnhookWinEvent(hook);
        hooks.Clear();
        TracksTitles = false;
    }
}
