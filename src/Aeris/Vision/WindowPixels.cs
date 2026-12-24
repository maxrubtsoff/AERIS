using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

// A provider can receive only a crop of this single, already masked client.
// The observer's desktop JPEG and the recorder never enter this path.
internal sealed class WindowPixels(Box area, byte[] data, Box[] masks, WordLine[] lines) : IDisposable
{
    Box[] Masks => masks;
    readonly byte[] pixels = data;
    internal Box Area => area;
    internal WordLine[] Lines => lines;
    internal bool Visible(Pixel p) => area.Contains(p) && !masks.Any(b => b.Contains(p));
    internal bool Clear(Box box) => area.Covers(box) && !masks.Any(b => b.Overlaps(box));

    static List<Box> Passwords(AppWindow app, Box area)
    {
        var result = new List<Box>();
        // Inspection deliberately skips password controls. Read only their geometry.
        try
        {
            var root = AutomationElement.FromHandle(app.WebContent ?? app.Handle);
            if (root == null) return result;
            var condition = new AndCondition(new PropertyCondition(AutomationElement.IsPasswordProperty, true),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
            var found = root.FindAll(TreeScope.Descendants, condition);
            if (found == null) return result;
            foreach (AutomationElement item in found)
            {
                try
                {
                    var r = item.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) { result.Add(area); return result; }
                    result.Add(new((int)Math.Floor(r.Left), (int)Math.Floor(r.Top),
                        (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom)));
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    continue;
                }
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Custom UIA providers (e.g. 1C, Qt, Java) can throw during descendant traversal;
            // native ES_PASSWORD masking below still protects password fields.
        }
        return result;
    }

    internal static async Task<WindowPixels?> Read(LocalFrame frame, AppWindow app, Inspection state, Box region,
        CancellationToken token, bool runOcr = true, bool unrestricted = false)
    {
        int index = Array.FindIndex(frame.Layers, layer => layer.Source == app);
        if (index < 0 || state.Version.Length == 0 || Native.ClientArea(app.Handle) is not { } client) return null;
        var layer = frame.Layers[index];
        var area = layer.Box.Clip(client).Clip(region);
        if (layer.Page is { } page) area = area.Clip(page);
        if (area.Area == 0) return null;

        var masks = new List<Box>();
        void Hide(Box box)
        {
            if (!area.Overlaps(box)) return;
            int margin = (int)Math.Ceiling(5 * frame.Screen.Scale);
            masks.Add(area.Clip(new(box.Left - margin, box.Top - margin, box.Right + margin, box.Bottom + margin)));
        }
        // Capture.Take can also contain pixels from other allowed windows in
        // front of this one. Remove them before recognition as well as export.
        foreach (var other in frame.Layers.Take(index)) Hide(other.Box);
        foreach (var box in Passwords(app, area)) Hide(box);
        if (unrestricted)
        {
            // In unrestricted mode, mask only genuine password controls (UIA IsPassword above + native ES_PASSWORD).
            // Never black out browser Document containers or page text just because a URL contains '?' query params.
            foreach (var box in Fields.TextRegions(app, area, passwordsOnly: true))
                Hide(box);
        }
        else
        {
            static bool SafeField(Fact f) => !f.Protected && !f.Help.Contains(Privacy.Hidden) &&
                !Privacy.SensitiveField(f.Label + " " + f.Help) &&
                ProtectedScreen.Clean(f.Label + " " + f.Value) != Privacy.Hidden &&
                Privacy.Clean(f.Value) == f.Value;
            var safeInputs = state.Elements.Where(f => f.Kind is "Edit" or "Document" or "ComboBox" && SafeField(f)).ToArray();
            // Mask any native Edit control that is NOT backed by a verified safe UIA input element
            // (for instance, password fields omitted from UIA or unlabeled native controls).
            foreach (var box in Fields.TextRegions(app, area, passwordsOnly: false))
                if (!safeInputs.Any(f => f.Rect.Overlaps(box) && Math.Abs(f.Rect.Width - box.Width) <= 12 && Math.Abs(f.Rect.Height - box.Height) <= 12))
                    Hide(box);
            foreach (var f in state.Elements)
                if (!SafeField(f)) Hide(f.Rect);
        }

        if (masks.Any(b => b.Covers(area))) return null;
        WordLine[] ocrLines = [];
        if (runOcr)
        {
            var ocr = await Reading.Recognize(frame, area, token, "ru-RU", [.. masks]).ConfigureAwait(false);
            if (ocr.Version.Length == 0) return null;
            foreach (var line in ocr.Lines)
                if (ProtectedScreen.Clean(line.Text) == Privacy.Hidden) Hide(line.Bounds);
            ocrLines = ocr.Lines;
        }
        token.ThrowIfCancellationRequested();

        int stride = area.Width * 4;
        var data = new byte[checked(stride * area.Height)];
        int start = (area.Top - frame.Screen.Bounds.Top) * frame.Stride + (area.Left - frame.Screen.Bounds.Left) * 4;
        for (int row = 0; row < area.Height; row++)
            Buffer.BlockCopy(frame.Data, start + row * frame.Stride, data, row * stride, stride);
        foreach (var mask in masks)
            for (int y = mask.Top; y < mask.Bottom; y++)
                Array.Clear(data, (y - area.Top) * stride + (mask.Left - area.Left) * 4, mask.Width * 4);
        return new(area, data, [.. masks], [.. ocrLines.Where(l => !masks.Any(m => m.Overlaps(l.Bounds)))]);
    }

    internal PageImage? Encode(VisionSettings settings, bool preferJpeg = false, int? maxPixelsOverride = null, int jpegQuality = 78)
    {
        var source = BitmapSource.Create(area.Width, area.Height, 96, 96, PixelFormats.Bgr32, null, pixels, area.Width * 4);
        int baseLimit = maxPixelsOverride ?? (settings.Quality == Detail.Overview ? Math.Min(settings.MaxPixels, 960) : settings.MaxPixels);
        int limit = baseLimit;
        for (; limit >= 256; limit = limit * 3 / 4)
        {
            double scale = Math.Min(1, limit / (double)Math.Max(area.Width, area.Height));
            BitmapSource image = scale == 1 ? source : new TransformedBitmap(source, new ScaleTransform(scale, scale));
            BitmapEncoder encoder = preferJpeg ? new JpegBitmapEncoder { QualityLevel = jpegQuality } : new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var buffer = new MemoryStream();
            encoder.Save(buffer);
            if (buffer.Length <= 4_194_304)
                return new(buffer.ToArray(), area, image.PixelWidth, image.PixelHeight);
        }
        return null;
    }

    int Color(Pixel p) => BitConverter.ToInt32(pixels, ((p.Y - area.Top) * area.Width + p.X - area.Left) * 4) & 0xFFFFFF;

    static int Distance(int a, int b) => Math.Max(Math.Abs((a >> 16) - (b >> 16)),
        Math.Max(Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)), Math.Abs((a & 255) - (b & 255))));

    internal bool MatchesColor(Pixel center, int rgb)
    {
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                var point = new Pixel(center.X + dx, center.Y + dy);
                if (!Visible(point) || Distance(Color(point), rgb) > 40) return false;
            }
        return true;
    }

    // A swatch is useful only if a second region actually acquired its
    // color. Ignore hover feedback on the control that received the click.
    internal bool ColorApplied(WindowPixels next, Pixel point, bool explicitColor)
    {
        if (area != next.Area || !Visible(point)) return false;
        var rgb = Color(point);
        int r = rgb >> 16, g = (rgb >> 8) & 255, b = rgb & 255;
        if (!explicitColor && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 60) return false;
        if (!MatchesColor(point, rgb)) return false;
        for (int y = area.Top + 2; y < area.Bottom - 2; y += 3)
            for (int x = area.Left + 2; x < area.Right - 2; x += 3)
            {
                var p = new Pixel(x, y);
                if ((Math.Abs(point.X - x) > 24 || Math.Abs(point.Y - y) > 24) &&
                    Distance(Color(p), rgb) > 60 && Distance(next.Color(p), rgb) <= 24 &&
                    Visible(p) && next.MatchesColor(p, rgb)) return true;
            }
        return false;
    }

    // A flat patch, a masked border and a lone noisy pixel do not locate an icon.
    internal bool HasDetail(Box box)
    {
        if (!Clear(box)) return false;
        int edges = 0;
        for (int y = box.Top + 1; y < box.Bottom; y++)
            for (int x = box.Left + 1; x < box.Right; x++)
            {
                int color = Color(new(x, y));
                if (Distance(color, Color(new(x - 1, y))) >= 40 ||
                    Distance(color, Color(new(x, y - 1))) >= 40) edges++;
            }
        return edges >= 12;
    }

    internal bool SameRegion(WindowPixels next, Box region)
    {
        if (area != next.Area || !Clear(region) || !next.Clear(region)) return false;
        int offset = ((region.Top - area.Top) * area.Width + region.Left - area.Left) * 4;
        for (int y = region.Top; y < region.Bottom; y++, offset += area.Width * 4)
            if (!pixels.AsSpan(offset, region.Width * 4).SequenceEqual(next.pixels.AsSpan(offset, region.Width * 4)))
                return false;
        return true;
    }

    // Local readback only. Store a fingerprint rather than keeping the
    // previous screenshot alive while the model considers the result.
    internal string? TraceStamp(ScreenPath path)
    {
        var points = ScreenPath.Interpolate(path.Map(area), 2);
        if (points.Length < 2) return null;
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var point in points)
        {
            if (!Clear(new(point.X - 2, point.Y - 2, point.X + 3, point.Y + 3))) return null;
            for (int dy = -2; dy <= 2; dy++)
                hash.AppendData(pixels, ((point.Y + dy - area.Top) * area.Width + point.X - area.Left - 2) * 4, 20);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    // Require newly painted pixels along the stroke. A changed toolbar,
    // a pre-existing line or a mark on the overlay cannot satisfy this check.
    internal bool Painted(WindowPixels next, ScreenPath path)
    {
        if (area != next.Area) return false;
        int radius = path.Color == null ? 4 : 3;
        int colorTolerance = 64;
        bool Fresh(Pixel point)
        {
            for (int y = -radius; y <= radius; y++)
                for (int x = -radius; x <= radius; x++)
                {
                    var p = new Pixel(point.X + x, point.Y + y);
                    if (!Visible(p) || !next.Visible(p)) continue;
                    int current = next.Color(p);
                    if (Distance(Color(p), current) >= 20 && (path.Color == null || Distance(path.Color.Value, current) <= colorTolerance))
                        return true;
                }
            return false;
        }
        var vertices = path.Map(area);
        if (vertices.Length < 2) return false;
        int totalSamples = 0, totalFresh = 0;
        for (int i = 1; i < vertices.Length; i++)
        {
            var samples = ScreenPath.Interpolate([vertices[i - 1], vertices[i]], 4);
            if (samples.Length == 0) return false;
            int fresh = samples.Count(Fresh);
            totalSamples += samples.Length;
            totalFresh += fresh;
            if (path.Color != null && fresh < samples.Length * .75) return false;
        }
        // For freehand multi-stroke drawings (target="auto"), subsequent strokes legitimately overlap
        // earlier strokes of the same color, so require substantial new paint across the stroke overall.
        return path.Color != null ? totalSamples > 0 : totalSamples > 0 && totalFresh >= Math.Max(3, (int)Math.Ceiling(totalSamples * .40));
    }

    // Build both halves from the same authorized area, hiding the union of masks.
    // Differences under a redaction, in another window or under the mouse are not evidence.
    internal PageImage? Comparison(WindowPixels next, VisionSettings settings, Box? ignore)
    {
        if (area != next.Area || pixels.Length > 64 * 1024 * 1024) return null;
        var both = new byte[checked(pixels.Length * 2)];
        using var pair = new WindowPixels(new(0, 0, area.Width, area.Height * 2), both, [], []);
        pixels.CopyTo(both, 0);
        next.pixels.CopyTo(both, pixels.Length);
        foreach (var mask in masks.Concat(next.Masks).Append(ignore ?? default))
        {
            var box = area.Clip(mask);
            if (box.Area == 0) continue;
            for (int y = box.Top; y < box.Bottom; y++)
            {
                int offset = ((y - area.Top) * area.Width + box.Left - area.Left) * 4;
                Array.Clear(both, offset, box.Width * 4);
                Array.Clear(both, pixels.Length + offset, box.Width * 4);
            }
        }
        int count = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if (Distance(BitConverter.ToInt32(both, i), BitConverter.ToInt32(both, i + pixels.Length)) >= 32 &&
                ++count >= 40) return pair.Encode(settings);
        return null;
    }

    internal bool ChangedAt(WindowPixels next, Box region)
    {
        if (area != next.Area || !Clear(region) || !next.Clear(region)) return false;
        int changed = 0;
        for (int y = region.Top; y < region.Bottom; y++)
            for (int x = region.Left; x < region.Right; x++)
                if (Distance(Color(new(x, y)), next.Color(new(x, y))) >= 32 && ++changed >= 24) return true;
        return false;
    }

    internal bool ChangedVisible(WindowPixels next, Box? ignore = null)
    {
        if (area != next.Area) return false;
        int changed = 0;
        for (int y = area.Top; y < area.Bottom; y += 2)
            for (int x = area.Left; x < area.Right; x += 2)
            {
                var p = new Pixel(x, y);
                if (ignore is { } skip && skip.Contains(p) || !Visible(p) || !next.Visible(p)) continue;
                if (Distance(Color(p), next.Color(p)) >= 32 && ++changed >= 12) return true;
            }
        return false;
    }

    public void Dispose() => Array.Clear(pixels);
}
