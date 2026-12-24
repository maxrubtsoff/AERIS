using System.Text.RegularExpressions;
using Aeris.Core;
using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    async Task<Reading?> Ocr(Job job, AppWindow window, string language)
    {
        var ct = job.Cancellation;
        var display = Screen;
        var revision = Protection.Revision;
        if (!Workspace.Allows(window, false, Tool.Input)) return null;
        return await Task.Run(async () =>
        {
            using var frame = Capture.Take(display, ct);
            if (frame == null || !frame.Contains(window.Handle)) return null;
            var layer = frame.Layers.First(l => l.Handle == window.Handle);
            var reading = await Reading.RecognizeWindow(frame, layer, ct, language);
            return revision == Protection.Revision && Screen == display && Workspace.Visible(window) ? reading : null;
        }, ct).WaitAsync(TimeSpan.FromSeconds(8), ct);
    }

    void Illustrate(Box bounds, string note, bool click)
    {
        annotationRevision++;
        Marker.Point(bounds, Screen, note, click);
        Interlocked.Exchange(ref marked, click ? 2 : 1);
        Trace?.Invoke("marker");
    }
}
