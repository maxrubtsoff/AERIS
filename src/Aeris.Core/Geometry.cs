using System.Runtime.InteropServices;

namespace Aeris.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Pixel(int X, int Y)
{
    public bool Near(Pixel other, int tolerance = 2) =>
        Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance;
}

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Box(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public long Area => (long)Math.Max(0, Width) * Math.Max(0, Height);
    public Pixel Center => new(Left + Width / 2, Top + Height / 2);
    public bool Contains(Pixel point) => point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    public bool Covers(Box box) => box.Width > 0 && box.Height > 0 && Contains(new(box.Left, box.Top))
        && Right >= box.Right && Bottom >= box.Bottom;
    public bool Overlaps(Box other) => other.Right > Left && other.Left < Right && other.Bottom > Top && other.Top < Bottom;
    public Box Clip(Box b) => new(Math.Max(b.Left, Left), Math.Max(b.Top, Top), Math.Min(b.Right, Right), Math.Min(b.Bottom, Bottom));
    public Pixel Clamp(Pixel p, int width, int height) => new(
        Math.Clamp(p.X, Left, Math.Max(Left, Right - width)), Math.Clamp(p.Y, Top, Math.Max(Top, Bottom - height)));
}
