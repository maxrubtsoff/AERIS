using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

internal sealed record Caption(string Text, Box Bounds, string Kind, bool Selected = false);
internal sealed record SceneWindow(AppWindow Window, Box Bounds, string Title, Caption[] Labels);
internal sealed record ScreenView(long At, Display Screen, long Revision, SceneWindow[] Windows, Pixel? Pointer)
{
    internal string Text => string.Join("\n", Windows.SelectMany(w => w.Labels.Select(l => l.Text).Prepend(w.Title)));
    internal bool StillAllowed(Workspace workspace, Boundaries rules, Display screen) =>
        screen == Screen && rules.Revision == Revision && Windows.All(w => workspace.Visible(w.Window) &&
            (workspace.Allows(w.Window) || workspace.Allows(w.Window, tool: Tool.Input)));

    internal PageImage Image(int maxSide, bool jpeg = false) => Project(maxSide, jpeg, null);
    internal PageImage LocalRecording(RecordingImages images) => Project(1920, false, images);

    PageImage Project(int maxSide, bool jpeg, RecordingImages? images)
    {
        var area = Screen.Bounds;
        double scale = Math.Min(1, maxSide / (double)Math.Max(area.Width, area.Height));
        int width = Math.Max(1, (int)Math.Round(area.Width * scale)), height = Math.Max(1, (int)Math.Round(area.Height * scale));
        Rect Locate(Box r) => new((r.Left - area.Left) * scale, (r.Top - area.Top) * scale,
            Math.Max(1, r.Width * scale), Math.Max(1, r.Height * scale));
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            void Write(string value, Rect r, Brush color, double font)
            {
                if (r.Height < 3 || r.Width < 4 || string.IsNullOrWhiteSpace(value)) return;
                if (value.Contains(Privacy.Hidden))
                {
                    dc.DrawRoundedRectangle(Brushes.SlateGray, null, r, 3, 3);
                    return;
                }
                var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), font, color, 1)
                    { MaxTextWidth = r.Width, MaxTextHeight = r.Height, Trimming = TextTrimming.CharacterEllipsis };
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawText(text, r.TopLeft);
                dc.Pop();
            }
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(18, 30, 48)), null, new(0, 0, width, height));
            foreach (var window in Windows.Reverse())
            {
                var rect = Locate(window.Bounds);
                dc.PushClip(new RectangleGeometry(rect));
                dc.DrawRectangle(Brushes.WhiteSmoke, new Pen(Brushes.LightSteelBlue, 1), rect);
                if (images != null)
                    foreach (var image in images.Items)
                        if (image.Source == window.Window) dc.DrawImage(image.Colors, Locate(image.Area));
                var title = new Rect(rect.X, rect.Y, rect.Width, Math.Min(rect.Height, 28 * Screen.Scale * scale));
                dc.DrawRectangle(Brushes.SteelBlue, null, title);
                Write("  " + window.Title, title, Brushes.White, Math.Clamp(title.Height * .62, 8, 18));
                foreach (var label in window.Labels)
                {
                    var r = Locate(label.Bounds);
                    if (label.Kind == "OCR" && !label.Text.Contains(Privacy.Hidden))
                    {
                        // OCR boxes follow the ink, not the font line height.
                        // Preserve the text size when rendering a protected screen.
                        var font = Math.Clamp(r.Height + 2, 14, 25);
                        r.Height = Math.Max(r.Height, font * 1.45);
                        r.Width = Math.Max(r.Width, Math.Min(rect.Right - r.Left, font * .65 * label.Text.Length));
                        Write(label.Text, r, Brushes.Black, font);
                        continue;
                    }
                    Brush? fill = label.Selected ? Brushes.LightSkyBlue : label.Kind switch
                    {
                        "Button" or "TabItem" => Brushes.LightSteelBlue,
                        "Edit" or "Document" or "ComboBox" => Brushes.White, _ => null
                    };
                    if (fill != null) dc.DrawRoundedRectangle(fill, new Pen(Brushes.SlateGray, 1), r, 3, 3);
                    Write(label.Text, r, Brushes.Black, Math.Clamp(r.Height * .65, 8, Math.Max(13, 23 * Screen.Scale * scale)));
                }
                dc.Pop();
            }
            if (Pointer is { } p && area.Contains(p))
                dc.DrawEllipse(Brushes.DeepSkyBlue, new Pen(Brushes.White, 2),
                    new((p.X - area.Left) * scale, (p.Y - area.Top) * scale), 6, 6);
        }
        var rendered = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(drawing);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 86 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return new(buffer.ToArray(), area, width, height);
    }
}

// ScreenView is always the text projection, even while local recording is on.
// Its cloud encoder has no access to the recorder's optional illustrations.
internal sealed class ProtectedScreen(Capture capture, Workspace workspace, Boundaries rules, Func<Display> current)
{
    readonly ConcurrentDictionary<nint, byte> reading = new();

    internal static string Clean(string text)
    {
        if (text.Contains("aeris-share", StringComparison.OrdinalIgnoreCase) || text.Contains(Privacy.Hidden)) return Privacy.Hidden;
        var safe = Privacy.Clean(text);
        return safe.Contains(Privacy.Hidden) || Privacy.SensitiveField(text) ? Privacy.Hidden : safe.Trim();
    }

    async Task<(Inspection? State, Fact[] Images)> Inspect(AppWindow window, Display screen, bool pictures, CancellationToken ct)
    {
        if (!workspace.Allows(window) || !reading.TryAdd(window.Handle, 0)) return (null, []);
        var scan = Task.Run(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var state = workspace.Allows(window) ? Inspection.Read(window, screen, ct) : null;
                var images = pictures && state != null && workspace.Allows(window, tool: Tool.Input)
                    ? Illustration.Candidates(window, state, ct) : [];
                return (state, images);
            }
            finally { reading.TryRemove(window.Handle, out _); }
        });
        try { return await scan.WaitAsync(TimeSpan.FromMilliseconds(1250), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or
            System.Windows.Automation.ElementNotAvailableException or System.Runtime.InteropServices.COMException) { return (null, []); }
    }

    internal async Task<ScreenView?> Read(CancellationToken ct, RecordingImages? local = null, AppWindow? only = null)
    {
        var revision = rules.Revision;
        var screen = current();
        local?.Begin(screen, revision);
        using var frame = capture.Take(screen, ct);
        if (frame == null) return null;
        var results = new List<SceneWindow>();
        var covering = new List<Box>();
        foreach (var layer in frame.Layers)
        {
            ct.ThrowIfCancellationRequested();
            bool Free(Box b) => layer.Box.Covers(b) && !covering.Any(b.Overlaps);
            if (layer.Source is { } window && (only == null || only == window) &&
                !covering.Any(x => x.Covers(layer.Box)))
            {
                if (revision != rules.Revision || screen != current() || !workspace.Visible(window)) return null;
                var (state, images) = await Inspect(window, screen, local != null, ct).ConfigureAwait(false);
                int prior = local?.Items.Count ?? 0;
                var labels = new List<Caption>();
                string title = "";
                if (state != null)
                {
                    title = Clean(state.Caption);
                    if (local != null)
                        foreach (var f in images)
                        {
                            if (!Free(f.Rect) || !workspace.At(window, f.Rect) || !workspace.Allows(window) ||
                                !workspace.Allows(window, tool: Tool.Input) || revision != rules.Revision) continue;
                            await local.Add(frame, window, state.Version, f, ct).ConfigureAwait(false);
                        }
                    foreach (var f in state.Elements)
                    {
                        if (f.Kind is "List" or "MenuBar" or "ToolBar" or "Group" or "Image" || !Free(f.Rect)
                            || f.Rect.Bottom <= layer.Box.Top + screen.Scale * 35 && f.Kind is "MenuItem" or "Button") continue;
                        string value = Clean($"{f.Label} {f.Value}");
                        if (value.Length > 0) labels.Add(new(value, f.Rect, f.Kind, f.Selected == true || f.Checked == true));
                    }
                }
                // Do not fill the gaps surrounding protected UI controls or failed scans with OCR.
                if (state == null && !workspace.Allows(window) && workspace.Allows(window, tool: Tool.Input))
                {
                    var ocr = await Reading.RecognizeWindow(frame, layer, ct).ConfigureAwait(false);
                    foreach (var word in ocr.Lines.Where(w => Free(w.Bounds)))
                        labels.Add(new(Clean(word.Text), word.Bounds, "OCR"));
                    title = Clean(Native.Title(layer.Handle));
                }
                if (labels.Count > 0 || local?.Items.Count > prior)
                {
                    int h = Math.Min((int)(screen.Scale * 35), layer.Box.Height);
                    if (!Free(layer.Box with { Bottom = layer.Box.Top + h })) title = "";
                    results.Add(new(window, layer.Box, title, labels.ToArray()));
                }
            }
            covering.Add(layer.Box);
        }
        if (results.Count == 0 || !capture.Layout(screen).SequenceEqual(frame.Layers)) return null;
        var p = capture.PointerAt(screen);
        var point = p.Source is { } app && results.Any(w => w.Window.Surface == app) ? new Pixel(p.X, p.Y) : (Pixel?)null;
        var scene = new ScreenView(frame.Time, screen, revision, results.ToArray(), point);
        return scene.StillAllowed(workspace, rules, current()) ? scene : null;
    }
}
