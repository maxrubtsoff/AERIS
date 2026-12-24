using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Core;
using Aeris.Windows;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Aeris.Vision;

internal sealed record WordLine(string Text, Box Bounds);
internal sealed record PageImage(byte[] Bytes, Box Area, int Width, int Height)
{
    internal Pixel ToPhysical(int x, int y) => new(Area.Left + (int)Math.Round(x * Area.Width / (double)Width),
        Area.Top + (int)Math.Round(y * Area.Height / (double)Height));
}

internal sealed record Reading(WordLine[] Lines, string Version, WordLine[]? Words = null)
{
    internal string Text => string.Join("\n", Lines.Select(x => x.Text));
    internal WordLine? Match(string name) => Match(name, out _);

    internal WordLine? Match(string name, out bool ambiguous)
    {
        var normalized = Commands.Normalize(name);
        bool Matches(WordLine line) => Commands.Normalize(line.Text) == normalized;
        var matches = Lines.Where(Matches).Take(2).ToArray();
        if (Words != null && !normalized.Contains(' '))
        {
            var words = Words.Where(Matches).Take(2).ToArray();
            if (words.Length > 0) matches = words;
        }
        ambiguous = matches.Length > 1;
        return matches.Length == 1 ? matches[0] : null;
    }

    internal static Task<Reading> RecognizeWindow(LocalFrame frame, Layer layer, CancellationToken ct, string language = "ru-RU")
    {
        if (layer.Source == null) return Task.FromResult(new Reading([], ""));
        return Recognize(frame, layer.Box, ct, language, Fields.TextRegions(layer.Source, layer.Box));
    }

    // A missing OCR engine, an unsupported region or any possible word
    // prevents copying even an averaged image to the local recorder.
    internal static async Task<bool> NoText(LocalFrame frame, Box area, CancellationToken ct)
    {
        var result = await Recognize(frame, area, ct, "ru-RU", []).ConfigureAwait(false);
        return result.Version.Length > 0 && result.Lines.Length == 0;
    }

    // Only the local postcondition of an explicitly approved literal keystroke
    // operation may inspect one previously verified field. Never export this reading.
    internal static Task<Reading> VerifyInput(LocalFrame frame, Box field, CancellationToken ct, string language) =>
        Recognize(frame, field, ct, language, []);

    internal static async Task<Reading> Recognize(LocalFrame frame, Box region, CancellationToken ct, string language, Box[] masks)
    {
        var b = frame.Screen.Bounds.Clip(region);
        if (b.Width <= 0 || b.Height <= 0 || b.Width > OcrEngine.MaxImageDimension || b.Height > OcrEngine.MaxImageDimension)
            return new([], "");
        var engine = OcrEngine.TryCreateFromLanguage(new Language(language)) ?? OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine == null) return new([], "");
        int pitch = b.Width * 4;
        var pixels = new byte[b.Height * pitch];
        int offset = (b.Top - frame.Screen.Bounds.Top) * frame.Stride + (b.Left - frame.Screen.Bounds.Left) * 4;
        for (int i = 0; i < b.Height; i++) Buffer.BlockCopy(frame.Data, offset + i * frame.Stride, pixels, i * pitch, pitch);
        string version = Convert.ToHexString(SHA256.HashData(pixels));
        foreach (var mask in masks)
        {
            if (!b.Overlaps(mask)) continue;
            var box = b.Clip(mask);
            for (int y = box.Top; y < box.Bottom; y++)
                Array.Clear(pixels, (y - b.Top) * pitch + (box.Left - b.Left) * 4, box.Width * 4);
        }
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8, b.Width, b.Height, BitmapAlphaMode.Ignore);
        Array.Clear(pixels);
        var ocr = await engine.RecognizeAsync(bitmap).AsTask(ct);
        var lines = new List<WordLine>();
        var source = new List<OcrLine>();
        var sensitiveLabels = new List<SensitiveLabel>();
        bool protectNext = false;
        foreach (var line in ocr.Lines)
        {
            if (line.Words.Count == 0) continue;
            var bounds = line.Words.Select(w => w.BoundingRect).ToArray();
            var span = new Box(b.Left + (int)bounds.Min(x => x.Left), b.Top + (int)bounds.Min(x => x.Top),
                b.Left + (int)Math.Ceiling(bounds.Max(x => x.Right)), b.Top + (int)Math.Ceiling(bounds.Max(x => x.Bottom)));
            var safe = Privacy.Clean(line.Text);
            bool sensitive = Privacy.SensitiveField(line.Text);
            if (sensitive) sensitiveLabels.Add(new(span));
            bool skip = protectNext || sensitive || safe.Contains(Privacy.Hidden);
            protectNext = sensitive;
            lines.Add(new(skip ? Privacy.Hidden : safe, span));
            source.Add(line);
        }
        var words = new List<WordLine>();
        for (int i = 0; i < lines.Count; i++)
        {
            var row = lines[i];
            if (row.Text == Privacy.Hidden) continue;
            if (sensitiveLabels.Count != 0 && sensitiveLabels.Any(l => l.Shields(row.Bounds, frame.Screen.Scale)))
            {
                lines[i] = row with { Text = Privacy.Hidden };
                continue;
            }
            foreach (var word in source[i].Words)
            {
                var r = word.BoundingRect;
                words.Add(new(Privacy.Clean(word.Text), new(b.Left + (int)r.Left, b.Top + (int)r.Top,
                    b.Left + (int)Math.Ceiling(r.Right), b.Top + (int)Math.Ceiling(r.Bottom))));
            }
        }
        return new(lines.ToArray(), version, words.ToArray());
    }

    internal static PageImage DecisionImage(IReadOnlyList<WordLine> facts, Box window, VisionSettings settings,
        Pixel cursor, string? focus)
    {
        int limit = Math.Clamp(settings.MaxPixels, 256, 4096);
        Box Around(Pixel p, int w, int h)
        {
            w = Math.Min(w, window.Width);
            h = Math.Min(h, window.Height);
            var start = window.Clamp(new(p.X - w / 2, p.Y - h / 2), w, h);
            return new(start.X, start.Y, start.X + w, start.Y + h);
        }
        var area = window;
        if (settings.Quality == Detail.Overview) limit = Math.Min(960, limit);
        else if (settings.Quality == Detail.CloseUp)
            area = Around(window.Contains(cursor) ? cursor : window.Center, 960, 640);
        else if (!string.IsNullOrWhiteSpace(focus))
        {
            var key = Commands.Normalize(focus);
            var matches = facts.Where(f => !f.Text.Contains(Privacy.Hidden) && window.Covers(f.Bounds) &&
                (Commands.Normalize(f.Text) == key ||
                 key.Length > 0 && key.All(char.IsDigit) && Commands.Normalize(f.Text).Split(' ').Contains(key))).Take(2).ToArray();
            if (matches.Length == 1)
            {
                var target = matches[0].Bounds;
                var row = facts.Where(f => window.Covers(f.Bounds) && f.Bounds.Top <= target.Center.Y &&
                    f.Bounds.Bottom > target.Center.Y && f.Bounds.Height <= target.Height * 2).ToArray();
                int left = row.Min(f => f.Bounds.Left), right = row.Max(f => f.Bounds.Right);
                area = Around(new((left + right) / 2, target.Center.Y),
                    Math.Max(right - left + 48, Math.Min(840, limit)), Math.Max(280, target.Height * 4));
            }
        }
        return Project(facts, area, limit);
    }

    // Render a separate page from reviewed text and coordinates. Unclassified pixels never cross the provider boundary.
    internal static PageImage Project(IEnumerable<WordLine> words, Box extent, int limit)
    {
        var scale = Math.Min(1, limit / (double)Math.Max(extent.Width, extent.Height));
        int width = Math.Max(1, (int)Math.Floor(extent.Width * scale)), height = Math.Max(1, (int)Math.Floor(extent.Height * scale));
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            foreach (var word in words)
            {
                if (!extent.Covers(word.Bounds) || string.IsNullOrWhiteSpace(word.Text)) continue;
                var r = new Rect((word.Bounds.Left - extent.Left) * scale, (word.Bounds.Top - extent.Top) * scale,
                    word.Bounds.Width * scale, word.Bounds.Height * scale);
                var value = Privacy.Clean(word.Text);
                if (value.Contains(Privacy.Hidden))
                {
                    dc.DrawRectangle(Brushes.DarkSlateGray, null, r);
                    continue;
                }
                var text = new FormattedText(value, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), Math.Clamp(r.Height * .72, 7, 21), Brushes.Black, 1)
                    { MaxTextWidth = Math.Max(1, r.Width), MaxTextHeight = Math.Max(1, r.Height), Trimming = TextTrimming.CharacterEllipsis };
                dc.PushClip(new RectangleGeometry(r));
                dc.DrawText(text, r.TopLeft);
                dc.Pop();
            }
        }
        RenderTargetBitmap rendered = new(width, height, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rendered));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return new(stream.ToArray(), extent, width, height);
    }
}
