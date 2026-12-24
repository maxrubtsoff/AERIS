using Aeris.Core;

namespace Aeris.Tests;

public sealed class ScreenStabilityTests
{
    static ulong[] Grid(ulong fill = 1) => Enumerable.Repeat(fill, 48).ToArray();

    [Fact]
    public void SuppressesRepeatedAnimationInSameTileWhilePassingNewRegions()
    {
        var gate = new ScreenStability(cols: 8, rows: 6, busyWindowMs: 2000);
        var app = new Surface("Browser", "News");

        // Initial frame is always meaningful.
        var g0 = Grid(10);
        var d0 = gate.Evaluate(1000, app, g0);
        Assert.True(d0.Meaningful);

        // First change in banner tile 2 -> meaningful (streak=1).
        var g1 = Grid(10);
        g1[2] = 20;
        var d1 = gate.Evaluate(1200, app, g1);
        Assert.True(d1.Meaningful);
        Assert.Equal(1, d1.FreshTiles);
        Assert.Equal(0, d1.BusyTiles);

        // Second & third changes in same banner tile 2 within window -> busy, suppressed!
        var g2 = Grid(10);
        g2[2] = 30;
        var d2 = gate.Evaluate(1500, app, g2);
        Assert.False(d2.Meaningful);
        Assert.True(d2.AnyChange);
        Assert.Equal(0, d2.FreshTiles);
        Assert.Equal(1, d2.BusyTiles);

        var g3 = Grid(10);
        g3[2] = 40;
        var d3 = gate.Evaluate(1800, app, g3);
        Assert.False(d3.Meaningful);
        Assert.Equal(1, d3.BusyTiles);

        // Change in a brand new tile 25 (e.g., dialog popped up) alongside banner -> meaningful!
        var g4 = Grid(10);
        g4[2] = 50;
        g4[25] = 99;
        var d4 = gate.Evaluate(2000, app, g4);
        Assert.True(d4.Meaningful);
        Assert.Equal(1, d4.FreshTiles);
        Assert.Equal(1, d4.BusyTiles);
    }

    [Fact]
    public void SurfaceSwitchResetsBusyZones()
    {
        var gate = new ScreenStability();
        var appA = new Surface("AppA", "One");
        var appB = new Surface("AppB", "Two");

        var g = Grid(1);
        gate.Evaluate(100, appA, g);
        g[0] = 2; gate.Evaluate(200, appA, g);
        g[0] = 3;
        Assert.False(gate.Evaluate(300, appA, g).Meaningful);

        // Switching window resets stability so the new window is immediately meaningful.
        Assert.True(gate.Evaluate(400, appB, g).Meaningful);
    }

    [Fact]
    public void QuietPeriodClearsBusyStreak()
    {
        var gate = new ScreenStability(busyWindowMs: 500);
        var app = new Surface("App", "Doc");

        var g = Grid(1);
        gate.Evaluate(0, app, g);
        g[5] = 2; gate.Evaluate(100, app, g);
        g[5] = 3; Assert.False(gate.Evaluate(200, app, g).Meaningful);

        // After >500ms of silence on tile 5, next change becomes meaningful again.
        gate.Evaluate(900, app, g);
        g[5] = 4;
        Assert.True(gate.Evaluate(1000, app, g).Meaningful);
    }
}
