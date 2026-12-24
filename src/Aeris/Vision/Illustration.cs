using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

// A low-frequency colour field for the local recording only. The original
// pixels never become a WPF image, an archive packet or a provider input.
internal sealed record Illustration(AppWindow Source, Box Area, BitmapSource Colors)
{
    // This runs within the existing time limit on UI Automation. Fail closed
    // for the whole window when a password field or a hidden caption exists.
    internal static Fact[] Candidates(AppWindow window, Inspection state, CancellationToken ct)
    {
        if (state.Elements.All(f => f.Kind != "Image") || Sensitive(state.Caption) ||
            state.Elements.Any(f => f.Protected || Sensitive(f.Label) || Sensitive(f.Value) || Sensitive(f.Help))) return [];
        try
        {
            var root = AutomationElement.FromHandle(window.WebContent ?? window.Handle);
            if (root == null || root.FindFirst(TreeScope.Subtree, new PropertyCondition(AutomationElement.IsPasswordProperty, true)) != null)
                return [];
            if (Native.ClientArea(window.Handle) is not { } client) return [];
            var fields = Fields.TextRegions(window, client);
            var eligible = new List<Fact>();
            foreach (var fact in state.Elements)
            {
                ct.ThrowIfCancellationRequested();
                var box = fact.Rect;
                if (fact.Kind != "Image" || !fact.Enabled || string.IsNullOrWhiteSpace(fact.Label) ||
                    string.IsNullOrWhiteSpace(fact.Id) || box.Width < 96 || box.Height < 72 ||
                    !client.Covers(box) || fields.Any(box.Overlaps) ||
                    state.Elements.Any(f => !ReferenceEquals(f, fact) && (f.Id == fact.Id || f.Rect.Overlaps(box)))) continue;
                try
                {
                    var live = fact.Source.Current;
                    var rect = live.BoundingRectangle;
                    if (!rect.IsEmpty && rect.Left == box.Left && rect.Top == box.Top && rect.Right == box.Right &&
                        rect.Bottom == box.Bottom && !live.IsOffscreen && !live.IsPassword && live.ControlType == ControlType.Image &&
                        live.Name == fact.Label && fact.Source.FindFirst(TreeScope.Descendants, Condition.TrueCondition) == null)
                        eligible.Add(fact);
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
                {
                    continue;
                }
            }
            return [.. eligible];
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            return [];
        }

        static bool Sensitive(string value) => ProtectedScreen.Clean(value) == Privacy.Hidden;
    }

    internal static async Task<Illustration?> Read(LocalFrame frame, AppWindow source, Box area, CancellationToken ct)
    {
        if (!frame.Screen.Bounds.Covers(area) || area.Width < 96 || area.Height < 72) return null;
        if (HasFineDetail(frame, area, ct) || !await Reading.NoText(frame, area, ct).ConfigureAwait(false))
            return null;
        var colors = Average(frame, area, ct);
        return colors == null ? null : new(source, area, colors);
    }

    // OCR can miss barcodes and patterned text. Reject repeated high-contrast
    // edges along either axis even when no words were recognized.
    static bool HasFineDetail(LocalFrame frame, Box area, CancellationToken ct)
    {
        var data = frame.Data;
        int offset = (area.Top - frame.Screen.Bounds.Top) * frame.Stride +
            (area.Left - frame.Screen.Bounds.Left) * 4;
        var vertical = new int[area.Width];
        for (int y = 0; y < area.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            int i = offset + y * frame.Stride, horizontal = 0;
            for (int x = 0; x < area.Width; x++, i += 4)
            {
                if (x != 0 && Edge(i, i - 4) && ++horizontal >= 8) return true;
                if (y != 0 && Edge(i, i - frame.Stride) && ++vertical[x] >= 8) return true;
            }
        }
        return false;

        bool Edge(int i, int j) => Math.Abs(data[i] - data[j]) > 50 ||
            Math.Abs(data[i + 1] - data[j + 1]) > 50 || Math.Abs(data[i + 2] - data[j + 2]) > 50;
    }

    static BitmapSource? Average(LocalFrame frame, Box area, CancellationToken ct)
    {
        int block = Math.Max((int)Math.Ceiling(12 * frame.Screen.Scale),
            (int)Math.Ceiling(Math.Max(area.Width, area.Height) / 96d));
        int width = area.Width / block, height = area.Height / block;
        if (width < 4 || height < 4) return null;
        int offset = (area.Top - frame.Screen.Bounds.Top) * frame.Stride +
            (area.Left - frame.Screen.Bounds.Left) * 4;
        var pixels = new byte[width * height * 3];
        try
        {
            for (int y = 0; y < height; y++)
            {
                ct.ThrowIfCancellationRequested();
                int top = y * area.Height / height;
                int bottom = (y + 1) * area.Height / height;
                for (int x = 0; x < width; x++)
                {
                    int left = x * area.Width / width;
                    int right = (x + 1) * area.Width / width;
                    int blue = 0, green = 0, red = 0;
                    for (int row = top; row < bottom; row++)
                    {
                        var scan = frame.Data.AsSpan(offset + row * frame.Stride + 4 * left, 4 * (right - left));
                        for (int i = 0; i < scan.Length; i += 4)
                        {
                            blue += scan[i];
                            green += scan[i + 1];
                            red += scan[i + 2];
                        }
                    }
                    int total = (bottom - top) * (right - left);
                    int index = (y * width + x) * 3;
                    pixels[index] = (byte)(blue / total);
                    pixels[index + 1] = (byte)(green / total);
                    pixels[index + 2] = (byte)(red / total);
                }
            }
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, width * 3);
            image.Freeze();
            return image;
        }
        finally { Array.Clear(pixels); }
    }
}
