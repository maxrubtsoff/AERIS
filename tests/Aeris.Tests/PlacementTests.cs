namespace Aeris.Tests;

public class PlacementTests
{
    static readonly Box Work = new(-2560, 40, 0, 1081);
    static readonly Box Window = new(-2300, 100, -1810, 560);
    static readonly Box Behind = new(-2340, 75, -1500, 500);

    [Theory]
    [InlineData(1, 64)]
    [InlineData(1.25, 80)]
    [InlineData(1.5, 96)]
    public void LogicalNudgeKeepsSizeAndUncoversSecondWindow(double scale, int shift)
    {
        var down = new WindowChange(Placement.Down, Reference: "w2");
        var result = down.Destination(Window, Work, scale, Behind);
        Assert.Equal(Window with { Top = Window.Top + shift, Bottom = Window.Bottom + shift }, result);
        Assert.True(result!.Value.Clip(Behind).Area < Window.Clip(Behind).Area);
        Assert.Null(down.Destination(Window, Work, scale));
        Assert.Null(down.Destination(Window, Work, scale, Work));
        Assert.Null(down.Destination(Window, Work, scale, new(-199, 850, -44, 1040)));
        Assert.Null(down.Destination(Window, Work, scale, Behind with { Top = 160, Bottom = 700 }));
    }

    [Fact]
    public void ExplicitDistanceIsNeverSilentlyRoundedOrReversed()
    {
        var up = new WindowChange(Placement.Up);
        Assert.Equal(Work.Top, up.Destination(Window, Work, 1.25)?.Top);
        Assert.Null((up with { Pixels = 61 }).Destination(Window, Work, 1));
        Assert.Equal(75, (up with { Pixels = 25 }).Destination(Window, Work, 2)?.Top);
        Assert.Null(up.Destination(Window with { Top = Work.Top }, Work, 1));
        Assert.Null(up.Destination(Window with { Top = Work.Top - 1 }, Work, 1));
        Assert.Null((up with { Pixels = 0 }).Destination(Window, Work, 2));
        Assert.Null((up with { Pixels = int.MaxValue }).Destination(Window, Work, 2));
        Assert.Null(up.Destination(Window, Work, double.NaN));
    }

    [Theory]
    [InlineData(Placement.Left, -50, 0, 0, 0)]
    [InlineData(Placement.Right, 50, 0, 0, 0)]
    [InlineData(Placement.Up, 0, -50, 0, 0)]
    [InlineData(Placement.Down, 0, 50, 0, 0)]
    [InlineData(Placement.Narrower, 0, 0, -50, 0)]
    [InlineData(Placement.Wider, 0, 0, 50, 0)]
    [InlineData(Placement.Taller, 0, 0, 0, 50)]
    [InlineData(Placement.Shorter, 0, 0, 0, -50)]
    public void PhysicalStepChangesOnlyOneAxis(Placement kind, int dx, int dy, int dw, int dh)
    {
        var placed = new WindowChange(kind, 50).Destination(Window, Work, 1.5);
        Assert.Equal(new Box(Window.Left + dx, Window.Top + dy, Window.Right + dx + dw, Window.Bottom + dy + dh), placed);
    }

    [Fact]
    public void TilesExactlyCoverWorkAreaOnOddDimensions()
    {
        var work = Work with { Left = -2559 };
        Box Align(Placement value) => new WindowChange(value).Destination(Window, work, 1.25)!.Value;
        foreach (var tiles in new[]
        {
            new[] { Placement.LeftHalf, Placement.RightHalf },
            [Placement.TopHalf, Placement.BottomHalf],
            [Placement.TopLeft, Placement.BottomLeft, Placement.TopRight, Placement.BottomRight]
        })
        {
            var boxes = tiles.Select(Align).ToArray();
            Assert.Equal(work.Area, boxes.Sum(r => r.Area));
            Assert.All(boxes, a => Assert.True(work.Covers(a) && boxes.All(b => a == b || !a.Overlaps(b))));
        }
        Assert.Equal(Align(Placement.LeftHalf),
            new WindowChange(Placement.SideBySide, Reference: "w2").Destination(Window, work, 1, Behind));
        var center = Align(Placement.Center);
        Assert.Equal(Window.Width, center.Width);
        Assert.Equal(Window.Height, center.Height);
        Assert.Equal(work.Center, center.Center);
    }

    [Theory]
    [InlineData(Placement.Stacked)]
    [InlineData(Placement.SideBySide)]
    public void PercentagesLeaveNoSeamOnAnOffsetMonitor(Placement kind)
    {
        var work = new Box(-3079, -1459, -520, -22);
        for (int fraction = 1; fraction < 100; fraction++)
        {
            var change = new WindowChange(kind, Reference: "w2", Percent: fraction);
            var (first, second) = change.Partition(work)!.Value;
            Assert.Equal(first, change.Destination(Window, work, 1.25, Behind));
            Assert.True(work.Covers(first) && work.Covers(second));
            Assert.False(first.Overlaps(second));
            Assert.Equal(work.Area, first.Area + second.Area);
            Assert.Equal(work.Left, first.Left);
            Assert.Equal(work.Top, first.Top);
            if (kind == Placement.Stacked) Assert.Equal(work.Height * fraction / 100, first.Height);
            else Assert.Equal(work.Width * fraction / 100, first.Width);
        }
        var pair = new WindowChange(kind, Reference: "w2");
        Assert.Null(pair.Partition(new(0, 0, 1, 1)));
        Assert.Null(pair.Destination(Window, work, 1.25));
        Assert.Null(pair.Destination(Window, work, 1.25, new Box()));
        Assert.Null((pair with { Reference = null }).Partition(work));
    }

    [Fact]
    public void UncoverMatchesExhaustiveSearchWithoutResizing()
    {
        var work = new Box(-7, -3, 0, 3);
        var move = new WindowChange(Placement.Uncover, Reference: "w2");
        var positions = (from x in Enumerable.Range(work.Left, work.Width)
                         from y in Enumerable.Range(work.Top, work.Height)
                         select new Pixel(x, y)).ToArray();
        foreach (var (w, h) in new[] { (1, 1), (2, 3), (3, 5), (7, 1), (6, 6), (8, 2) })
        foreach (var start in positions)
        {
            Box At(Pixel p) => new(p.X, p.Y, p.X + w, p.Y + h);
            int Distance(Box b) => (b.Left - start.X) * (b.Left - start.X) + (b.Top - start.Y) * (b.Top - start.Y);
            var candidates = positions.Select(At).Where(work.Covers).ToArray();
            foreach (var p in positions)
            {
                var other = new Box(p.X, p.Y, p.X + 3, p.Y + 2);
                var shortest = candidates.Where(b => !b.Overlaps(other)).Min(b => (int?)Distance(b));
                var result = move.Destination(At(start), work, 1.25, other);
                if (shortest == null) Assert.Null(result);
                else
                {
                    Assert.True(result.HasValue);
                    Assert.Contains(result.Value, candidates);
                    Assert.False(result.Value.Overlaps(other));
                    Assert.Equal(shortest, Distance(result.Value));
                }
            }
        }
        Assert.Null(move.Destination(Window, Work, 1, Work));
        Assert.Null(move.Destination(Window, Work, 1));
    }
}
