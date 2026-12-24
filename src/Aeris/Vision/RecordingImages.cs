using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

// Owned by one local recorder. Only a position observed both before and after
// capture is eligible. Keep the previous identities but no previous pixels.
internal sealed class RecordingImages
{
    readonly record struct Area(AppWindow Window, string Id, Box Bounds, string Version);

    HashSet<Area> previous = [];
    HashSet<Area> current = [];
    Display? display;
    long revision;

    readonly List<Illustration> images = [];
    internal IReadOnlyList<Illustration> Items => images;

    internal void Begin(Display screen, long rules)
    {
        (current, previous) = (previous, current);
        current.Clear();
        images.Clear();
        if (screen != display || rules != revision) previous.Clear();
        display = screen;
        revision = rules;
    }

    internal void Clear()
    {
        current.Clear();
        previous.Clear();
        images.Clear();
    }

    internal bool Allowed(Workspace workspace) => Items.All(image =>
        workspace.Allows(image.Source) && workspace.Allows(image.Source, tool: Tool.Input) &&
        workspace.At(image.Source, image.Area));

    internal async Task Add(LocalFrame frame, AppWindow window, string version, Fact fact, CancellationToken ct)
    {
        var key = new Area(window, fact.Id, fact.Rect, version);
        if (!current.Add(key) || !previous.Contains(key)) return;
        var image = await Illustration.Read(frame, window, fact.Rect, ct).ConfigureAwait(false);
        if (image != null) images.Add(image);
    }
}
