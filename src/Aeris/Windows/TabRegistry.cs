using System.Collections.Concurrent;
using Aeris.Core;

namespace Aeris.Windows;

// The browser sends identities directly from its UI thread before content changes.
// During navigation there is no record, so even a concurrent capture fails closed.
internal sealed class TabRegistry
{
    internal const string Browser = "aerisweb";
    sealed record Entry(AppWindow Window, string[] Frames);
    readonly ConcurrentDictionary<nint, Entry> windows = new();
    long version;

    internal static Surface Identify(nint handle, string id, string host) =>
        new(Browser, $"{Environment.ProcessId}.{handle:x}", host, id, true);

    internal static bool Allowed(Surface tab, IEnumerable<string> frames, Boundaries rules) =>
        rules.Allows(tab) && frames.All(host => rules.Allows(tab with { Site = host }));

    internal void Hide(nint handle) => windows.TryRemove(handle, out _);
    internal void Show(nint handle, string id, string host, string[] frames, nint content)
    {
        var surface = Identify(handle, id, host);
        windows[handle] = new(new(handle, Environment.ProcessId, surface, Interlocked.Increment(ref version), content), frames);
    }
    internal AppWindow? Get(nint handle) => windows.TryGetValue(handle, out var item) ? item.Window : null;
    internal bool Visible(AppWindow window, Boundaries rules) => windows.TryGetValue(window.Handle, out var entry) &&
        window == entry.Window && Allowed(window.Surface, entry.Frames, rules);
}
