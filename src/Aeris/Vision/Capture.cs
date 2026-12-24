using System.Buffers;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

internal sealed record Layer(nint Handle, Box Box, AppWindow? Source, Box? Page = null);

// Pixels in this class are ephemeral. Encoding for a provider or recording is a separate, restricted path.
internal sealed class LocalFrame(Display screen, long time, byte[] bytes, Layer[] layers) : IDisposable
{
    internal Display Screen { get; } = screen;
    internal long Time { get; } = time;
    internal byte[] Data { get; } = bytes;
    internal Layer[] Layers { get; } = layers;
    internal int Stride => Screen.Bounds.Width * 4;
    internal int Length => Screen.Bounds.Height * Stride;
    internal bool Contains(nint hwnd) => Layers.Any(l => l.Source?.Handle == hwnd);
    internal ulong Stamp(Box area)
    {
        var b = Screen.Bounds.Clip(area);
        var hash = 14695981039346656037UL;
        for (int y = b.Top; y < b.Bottom; y += 4)
        {
            var i = (y - Screen.Bounds.Top) * Stride + (b.Left - Screen.Bounds.Left) * 4;
            for (int x = b.Left; x < b.Right; x += 4, i += 16)
                hash = (hash ^ BitConverter.ToUInt32(Data, i)) * 1099511628211;
        }
        return hash;
    }

    internal ulong[] TileStamps(Box area, int cols = 8, int rows = 6)
    {
        var b = Screen.Bounds.Clip(area);
        var stamps = new ulong[cols * rows];
        if (b.Width <= 0 || b.Height <= 0) return stamps;
        for (int r = 0; r < rows; r++)
        {
            int y0 = b.Top + r * b.Height / rows;
            int y1 = b.Top + (r + 1) * b.Height / rows;
            for (int c = 0; c < cols; c++)
            {
                int x0 = b.Left + c * b.Width / cols;
                int x1 = b.Left + (c + 1) * b.Width / cols;
                ulong hash = 14695981039346656037UL;
                for (int y = y0; y < y1; y += 8)
                {
                    int idx = (y - Screen.Bounds.Top) * Stride + (x0 - Screen.Bounds.Left) * 4;
                    for (int x = x0; x < x1; x += 8, idx += 32)
                        hash = (hash ^ BitConverter.ToUInt32(Data, idx)) * 1099511628211;
                }
                stamps[r * cols + c] = hash;
            }
        }
        return stamps;
    }

    internal byte[] Overview(int maxSide)
    {
        int w = Screen.Bounds.Width, h = Screen.Bounds.Height;
        var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, Data, Stride);
        double scale = Math.Min(1, maxSide / (double)Math.Max(w, h));
        var small = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var encoder = new JpegBitmapEncoder { QualityLevel = 68 };
        encoder.Frames.Add(BitmapFrame.Create(small));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    public void Dispose()
    {
        Array.Clear(Data, 0, Length);
        ArrayPool<byte>.Shared.Return(Data);
    }
}

internal sealed class Capture(Workspace workspace, Boundaries rules, Func<Options> settings)
{
    // The window manager can report a new foreground window before it has painted its first frame.
    // Take runs on capture workers. Keep only the routing metadata across samples, never a bitmap.
    sealed record Scene(long Monitor, long Revision, Layer[] Stack, long Since);
    readonly Lock gate = new();
    Scene? desktopScene, windowScene;

    bool Settled(Display display, long revision, ref Layer[] layers, CancellationToken ct, AppWindow? target, bool includeSameProcessPopups = false)
    {
        ref var scene = ref (target == null ? ref desktopScene : ref windowScene);
        Scene observed;
        lock (gate)
        {
            if (scene == null || scene.Monitor != display.Handle || scene.Revision != revision ||
                !layers.SequenceEqual(scene.Stack))
                scene = new(display.Handle, revision, layers, Environment.TickCount64);
            observed = scene;
        }
        if (!layers.Any(x => x.Source != null)) return false;
        long settleMs = includeSameProcessPopups ? 35 : 160;
        long remaining = settleMs - (Environment.TickCount64 - observed.Since);
        if (remaining > 0)
        {
            if (ct.WaitHandle.WaitOne((int)remaining)) ct.ThrowIfCancellationRequested();
            if (revision != rules.Revision) return false;
            layers = Layout(display, target, includeSameProcessPopups);
            if (!layers.SequenceEqual(observed.Stack)) return false;
        }
        lock (gate) return ReferenceEquals(observed, scene);
    }

    internal void Forget() { lock (gate) desktopScene = windowScene = null; }

    internal string? Title(AppWindow source)
    {
        bool Allowed() => workspace.Visible(source) && (Native.GetForegroundWindow() == source.Handle ||
            settings().Mode(source.Surface.App) != Access.ForegroundOnly);
        if (!Allowed()) return null;
        var title = ProtectedScreen.Clean(Native.Title(source.Handle));
        return Allowed() ? title : null;
    }

    internal Aeris.Core.Pointer PointerAt(Display display)
    {
        var point = Native.Cursor();
        var now = Environment.TickCount64;
        if (display.Bounds.Contains(point) && workspace.Identify(Native.TopAt(point)) is { } window &&
            workspace.Visible(window) && window.PageBounds?.Contains(point) != false && (Native.GetForegroundWindow() == window.Handle ||
                settings().Mode(window.Surface.App) != Access.ForegroundOnly) &&
            Native.GetWindowRect(window.Handle, out var rect))
            return new(now, point.X, point.Y, display.Handle, window.Surface, rect.Left, rect.Top);
        // A missing sample prevents matching the most recent allowed point to an excluded one.
        return new(now, 0, 0, display.Handle);
    }

    internal Layer[] Layout(Display display, AppWindow? target = null, bool includeSameProcessPopups = false)
    {
        List<Layer> list = [];
        var foreground = Native.GetForegroundWindow();
        EnumWindows((handle, _) =>
        {
            if (!Native.IsWindowVisible(handle) || Native.IsIconic(handle)
                || !Native.GetWindowRect(handle, out var rect) || !rect.Overlaps(display.Bounds)
                || rect.Width <= 0 || rect.Height <= 0) return true;
            if (DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var app = workspace.Identify(handle);
            var active = handle == foreground;
            if (app == null || !workspace.Visible(app) || !display.Bounds.Contains(rect.Center)
                || (!active && settings().Mode(app.Surface.App) == Access.ForegroundOnly)
                || Native.Class(handle) is "Progman" or "WorkerW" or "Shell_TrayWnd"
                || (GetWindowLongPtrW(handle, -20) & 0x80000) != 0)
                app = null;
            list.Add(new(handle, rect.Clip(display.Bounds), app, app?.PageBounds));
            return true;
        }, 0);
        return target == null ? list.ToArray() : ForWindow(list, target, includeSameProcessPopups);
    }

    // The target is the only pixel source. Every overlapping window above
    // it, including our overlays and excluded windows, remains an opaque hole.
    // When includeSameProcessPopups is true, visible popups/menus/bubbles owned by
    // the same permitted process are kept visible instead of masked out.
    internal static Layer[] ForWindow(List<Layer> stack, AppWindow target, bool includeSameProcessPopups = false)
    {
        int index = stack.FindIndex(layer => layer.Source == target);
        if (index < 0) return [];
        var source = stack[index];
        return [.. stack.Take(index).Where(l => l.Box.Overlaps(source.Box) &&
                !(includeSameProcessPopups && Native.AppPid(l.Handle) == target.Pid &&
                  target.Pid != Environment.ProcessId && l.Handle != target.Handle))
            .Select(l => new Layer(l.Handle, l.Box.Clip(source.Box), null)), source];
    }

    // Copy only visible, permitted client areas. Unknown surfaces and overlapping windows are holes in the clip region.
    internal LocalFrame? Take(Display display, CancellationToken ct, AppWindow? target = null, bool includeSameProcessPopups = false)
    {
        ct.ThrowIfCancellationRequested();
        var revision = rules.Revision;
        var layers = Layout(display, target, includeSameProcessPopups);
        if (!Settled(display, revision, ref layers, ct, target, includeSameProcessPopups)) return null;
        var bounds = display.Bounds;
        int w = bounds.Width, h = bounds.Height, size = checked(w * h * 4);
        var head = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var src = GetDC(0);
        if (src == 0) return null;
        var dest = CreateCompatibleDC(src);
        var bmp = CreateDIBSection(src, ref head, 0, out var bits, 0, 0);
        nint previous = 0;
        try
        {
            if (bmp == 0 || dest == 0 || bits == 0) return null;
            previous = SelectObject(dest, bmp);
            if (previous == 0 || !PatBlt(dest, 0, 0, w, h, 0x42)) return null;
            var time = Environment.TickCount64;
            for (int i = 0; i < layers.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var layer = layers[i];
                if (layer.Source == null) continue;
                if (Native.ClientArea(layer.Handle) is not { } client) return null;
                var area = layer.Box.Clip(client);
                // The complete window still occludes windows underneath it.
                if (layer.Page is { } page) area = area.Clip(page);
                if (area.Width <= 0 || area.Height <= 0) continue;
                int saved = SaveDC(dest);
                if (saved == 0) return null;
                for (int j = 0; j < i; j++)
                {
                    var obstacle = layers[j].Box;
                    if (area.Overlaps(obstacle) && ExcludeClipRect(dest, obstacle.Left - bounds.Left, obstacle.Top - bounds.Top,
                        obstacle.Right - bounds.Left, obstacle.Bottom - bounds.Top) == 0) return null;
                }
                if (!BitBlt(dest, area.Left - bounds.Left, area.Top - bounds.Top, area.Width, area.Height,
                    src, area.Left, area.Top, 0x00CC0020) || !RestoreDC(dest, saved)) return null;
            }
            if (!GdiFlush() || !Layout(display, target, includeSameProcessPopups).SequenceEqual(layers) || revision != rules.Revision) return null;
            ct.ThrowIfCancellationRequested();
            var data = ArrayPool<byte>.Shared.Rent(size);
            Marshal.Copy(bits, data, 0, size);
            return new(display, time, data, layers);
        }
        finally
        {
            if (previous != 0) SelectObject(dest, previous);
            if (bmp != 0) DeleteObject(bmp);
            if (dest != 0) DeleteDC(dest);
            ReleaseDC(0, src);
        }
    }

    internal PageImage? CaptureMonitorImage(Display display, VisionSettings vision, CancellationToken ct, Box? crop = null)
    {
        ct.ThrowIfCancellationRequested();
        var bounds = crop is { Width: >= 24, Height: >= 24 } c ? c.Clip(display.Bounds) : display.Bounds;
        if (bounds.Width < 24 || bounds.Height < 24) bounds = display.Bounds;
        int w = bounds.Width, h = bounds.Height, size = checked(w * h * 4);
        var head = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
        var src = GetDC(0);
        if (src == 0) return null;
        var dest = CreateCompatibleDC(src);
        var bmp = CreateDIBSection(src, ref head, 0, out var bits, 0, 0);
        nint previous = 0;
        try
        {
            if (bmp == 0 || dest == 0 || bits == 0) return null;
            previous = SelectObject(dest, bmp);
            if (previous == 0 || !PatBlt(dest, 0, 0, w, h, 0x42)) return null;
            // Respect user-configured exclusions even on full-monitor desktop views.
            EnumWindows((handle, _) =>
            {
                if (!Native.IsWindowVisible(handle) || Native.IsIconic(handle) ||
                    !Native.GetWindowRect(handle, out var rect) || !rect.Overlaps(bounds)) return true;
                if (workspace.Identify(handle) is { } app && !rules.Allows(app.Surface))
                {
                    var clip = rect.Clip(bounds);
                    ExcludeClipRect(dest, clip.Left - bounds.Left, clip.Top - bounds.Top,
                        clip.Right - bounds.Left, clip.Bottom - bounds.Top);
                }
                return true;
            }, 0);
            if (!BitBlt(dest, 0, 0, w, h, src, bounds.Left, bounds.Top, 0x00CC0020) || !GdiFlush()) return null;
            var data = ArrayPool<byte>.Shared.Rent(size);
            try
            {
                Marshal.Copy(bits, data, 0, size);
                var source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data, w * 4);
                int limit = vision.Quality == Detail.Overview ? Math.Min(vision.MaxPixels, 960) : vision.MaxPixels;
                double scale = Math.Min(1, limit / (double)Math.Max(w, h));
                BitmapSource image = scale == 1 ? source : new TransformedBitmap(source, new ScaleTransform(scale, scale));
                var encoder = new JpegBitmapEncoder { QualityLevel = 78 };
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return new(ms.ToArray(), bounds, image.PixelWidth, image.PixelHeight);
            }
            finally
            {
                Array.Clear(data, 0, size);
                ArrayPool<byte>.Shared.Return(data);
            }
        }
        finally
        {
            if (previous != 0) SelectObject(dest, previous);
            if (bmp != 0) DeleteObject(bmp);
            if (dest != 0) DeleteDC(dest);
            ReleaseDC(0, src);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
    }
    delegate bool Callback(nint h, nint param);
    [DllImport("user32")] static extern bool EnumWindows(Callback callback, nint arg);
    [DllImport("user32")] static extern nint GetDC(nint handle);
    [DllImport("user32")] static extern int ReleaseDC(nint handle, nint dc);
    [DllImport("user32")] static extern nint GetWindowLongPtrW(nint h, int index);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h, int type, out int value, int size);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern nint CreateDIBSection(nint hdc, ref BitmapInfo info, int usage, out nint bits, nint section, int offset);
    [DllImport("gdi32")] static extern bool PatBlt(nint hdc, int x, int y, int width, int height, int action);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern int ExcludeClipRect(nint dc, int left, int top, int right, int bottom);
    [DllImport("gdi32")] static extern int SaveDC(nint dc);
    [DllImport("gdi32")] static extern bool RestoreDC(nint dc, int id);
    [DllImport("gdi32")] static extern bool GdiFlush();
    [DllImport("gdi32")] static extern bool BitBlt(nint dest, int x, int y, int width, int height, nint src, int sx, int sy, int action);
}
