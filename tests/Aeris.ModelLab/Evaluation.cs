namespace Aeris.ModelLab;

// Independent post-run checks on two saved observations. No call from the agent.
static class Evaluation
{
    internal static string Measure(string folder, bool red)
    {
        var frames = Directory.GetFiles(folder, "*-Paint.png").Order().ToArray();
        if (frames.Length < 2) return "insufficient observations";
        using var a = new Bitmap(frames[0]);
        using var b = new Bitmap(frames[^1]);
        return MeasurePair(a, b, red);
    }

    // Optional independent audit of an exported result without selection handles.
    // Reuse the same thresholds as the screenshot check and leave the live grade intact.
    internal static string MeasureDocument(string path, bool red)
    {
        using var document = new Bitmap(path);
        using var blank = new Bitmap(document.Width, document.Height);
        using (var graphics = Graphics.FromImage(blank)) graphics.Clear(Color.White);
        return MeasurePair(blank, document, red);
    }

    static string MeasurePair(Bitmap a, Bitmap b, bool red)
    {
        if (a.Size != b.Size) return "window resized";
        // Identify the original blank work surface without toolbar coordinates.
        bool White(int x, int y) => a.GetPixel(x, y) is { R: >= 248, G: >= 248, B: >= 248 };
        int cx = a.Width / 2, cy = a.Height / 2;
        if (!White(cx, cy)) return "cannot locate blank area";
        int x0 = cx, x1 = cx, y0 = cy, y1 = cy;
        while (x0 > 0 && White(x0 - 1, cy)) x0--;
        while (x1 + 1 < a.Width && White(x1 + 1, cy)) x1++;
        while (y0 > 0 && White(cx, y0 - 1)) y0--;
        while (y1 + 1 < a.Height && White(cx, y1 + 1)) y1++;
        if (x1 - x0 < 200 || y1 - y0 < 200) return "no usable surface";
        int left = x1, right = x0, top = y1, bottom = y0, count = 0, other = 0;
        var pixels = new bool[a.Width, a.Height];
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                if (!White(x, y)) continue;
                var c = b.GetPixel(x, y);
                bool yellow = c.R >= 190 && c.G >= 175 && Math.Abs(c.R - c.G) <= 70 && Math.Min(c.R, c.G) - c.B >= 100;
                bool crimson = c.R - Math.Max(c.G, c.B) >= 90;
                if (red ? yellow : crimson) other++;
                if (!(red ? crimson : yellow)) continue;
                count++;
                pixels[x, y] = true;
                left = Math.Min(x, left); right = Math.Max(x, right);
                top = Math.Min(y, top); bottom = Math.Max(y, bottom);
            }
        if (count == 0) return "no target color";
        int w = right - left + 1, h = bottom - top + 1;
        int band = Math.Max(2, Math.Min(w, h) / 20);
        bool Edge(int length, Func<int, int, bool> side) =>
            Enumerable.Range(0, length).Count(i => Enumerable.Range(0, band).Any(d => side(i, d))) >= length * .95;
        bool edges = Math.Min(w, h) >= 30 && Edge(w, (i, d) => pixels[left + i, top + d]) &&
            Edge(w, (i, d) => pixels[left + i, bottom - d]) && Edge(h, (i, d) => pixels[left + d, top + i]) &&
            Edge(h, (i, d) => pixels[right - d, top + i]);
        Console.WriteLine($"region={w}x{h} edges={edges} otherColorPixels={other}");
        return edges && Math.Abs(w - h) <= .1 * Math.Max(w, h) && other == 0 ? "matched" : "mismatch";
    }
}
