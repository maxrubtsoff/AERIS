namespace Aeris.Core;

public readonly record struct FrameGateDecision(
    bool Meaningful,
    bool AnyChange,
    int FreshTiles,
    int BusyTiles);

// Suppresses repeated pixel churn inside already-animated regions (video, banners,
// tickers, blinking carets) while keeping changes in new screen regions immediate.
public sealed class ScreenStability(int cols = 8, int rows = 6, long busyWindowMs = 2500)
{
    public int Columns { get; } = Math.Max(1, cols);
    public int Rows { get; } = Math.Max(1, rows);
    public int TileCount => Columns * Rows;

    ulong[]? previous;
    readonly long[] lastChange = new long[Math.Max(1, cols) * Math.Max(1, rows)];
    readonly byte[] streak = new byte[Math.Max(1, cols) * Math.Max(1, rows)];
    Surface? activeSurface;

    public void Reset()
    {
        previous = null;
        activeSurface = null;
        Array.Clear(lastChange);
        Array.Clear(streak);
    }

    public FrameGateDecision Evaluate(long timeMs, Surface? surface, ulong[] tiles)
    {
        if (tiles.Length != TileCount)
            throw new ArgumentException($"Expected {TileCount} tile hashes.", nameof(tiles));

        if (previous == null || surface != activeSurface)
        {
            previous = [.. tiles];
            activeSurface = surface;
            Array.Clear(lastChange);
            Array.Clear(streak);
            return new(Meaningful: true, AnyChange: true, FreshTiles: TileCount, BusyTiles: 0);
        }

        int fresh = 0, busy = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            if (tiles[i] == previous[i])
            {
                if (streak[i] > 0 && timeMs - lastChange[i] > busyWindowMs)
                    streak[i] = 0;
                continue;
            }

            previous[i] = tiles[i];
            bool recentlyChanged = lastChange[i] != 0 && timeMs - lastChange[i] <= busyWindowMs;
            lastChange[i] = timeMs;
            if (recentlyChanged)
            {
                if (streak[i] < byte.MaxValue) streak[i]++;
            }
            else
            {
                streak[i] = 1;
            }

            // Two or more consecutive changes in the same tile within the window mark an animated zone.
            if (streak[i] >= 2) busy++;
            else fresh++;
        }

        bool any = fresh > 0 || busy > 0;
        bool meaningful = fresh > 0;
        return new(meaningful, any, fresh, busy);
    }
}
