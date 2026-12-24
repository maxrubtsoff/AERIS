namespace Aeris.Tests;

public class VisualTests
{
    [Fact]
    public void SwitchingRequiresEveryTermInOneSceneAndOneWindow()
    {
        var memory = new VisualMemory();
        Surface first = new("alpha", "panel1"), second = new("beta", "panel2");
        void Show(int time, string text, Surface source, int display = 1) =>
            memory.Push(new(time, null, display, [], text, true, source), new());
        const string query = "Спектр Платина 318";
        Show(100, "Спектр 318", first);
        Show(120, "Платина 318", first);
        Show(140, query, second, 2);
        Assert.Empty(memory.MatchingWindows(query, 1));
        Show(160, query, first);
        Show(180, query, first);
        Assert.Equal(first, Assert.Single(memory.MatchingWindows(query, 1)));
        Show(200, query, second);
        Assert.Equal(2, memory.MatchingWindows(query, 1).Length);
        Assert.False(VisualMemory.ContainsTopic(query, "Спектр Платина 3180"));
        Assert.Empty(memory.MatchingWindows("", 1));
    }

    [Fact]
    public void OnlyObservationsOfTheSameWindowDuringSpeechDescribeChanges()
    {
        var memory = new VisualMemory();
        Surface source = new("alpha", "panel1");
        void Frame(long at, Surface app, string line) =>
            memory.Push(new(at, null, 2, [1], "", false, app, [new(line, 1, 2, 3, 4)]), new());
        Frame(50, source, "Before");
        Frame(100, source, "Reading");
        Frame(180, source, "Ready");
        Frame(240, new("alpha", "panel2"), "Another");
        Frame(300, source, "Later");
        Assert.Equal("Ready", Assert.Single(memory.Appeared(100, 200, 2, source)));
        Assert.Empty(memory.Appeared(100, 300, 2, source));
        Assert.Empty(memory.Appeared(100, 150, 2, source));
        Assert.Empty(memory.Appeared(100, 200, 1, source));
    }

    [Fact]
    public void VoiceIntervalExcludesPreRollOtherScreensAndDecoderTime()
    {
        var memory = new VisualMemory();
        foreach (var time in new[] { 70, 100, 160, 200, 201, 680 })
            memory.Push(new(time, null, time == 160 ? 2 : 1, [], "", false), new());
        Assert.Equal(2, memory.SamplesBetween(100, 200, 1));
        Assert.Equal(1, memory.SamplesBetween(100, 200, 2));
        memory.Clear();
        Assert.Equal(0, memory.SamplesBetween(100, 200, 1));
    }

    [Fact]
    public void WordTimestampsBindToDistinctPointsAndNeverToOtherMonitor()
    {
        var memory = new VisualMemory();
        VisionSettings options = new();
        memory.Point(new(10, -92, 0, 7), options);
        memory.Point(new(30, 11, 12, 8), options);
        memory.Point(new(50, -17, 15, 7), options);
        memory.Point(new(60, -8, 15, 7), options);
        Assert.Equal(-92, memory.At(40, 7)?.X);
        Assert.Equal(-17, memory.At(55, 7)?.X);
        Assert.Null(memory.At(55, 9));
        Assert.Null(memory.At(5, 7));
    }

    [Fact]
    public void CapsApplyToKeyframesAndCursorAsWell()
    {
        var memory = new VisualMemory();
        VisionSettings settings = new(DurationSeconds: 2, MemoryMiB: 1);
        for (int i = 0; i < 80; i++)
        {
            int stamp = 100 * i;
            memory.Push(new(stamp, null, 2, new byte[60000], i == 64 ? "Накладная" : "", i % 8 == 0), settings);
            memory.Point(new(stamp, i, 0, 2), settings);
            Assert.InRange(memory.Bytes, 1, 1024 * 1024);
        }
        Assert.NotEmpty(memory.Recall("накладную", 2)!.Summary);
        Assert.Null(memory.Recall("накладную", 1));
        Assert.Null(memory.At(10, 2));
        Assert.True(memory.KeyCount > 0);
        memory.Clear();
        Assert.Equal(0, memory.Bytes);
        Assert.Null(memory.Recall("накладную", 2));
    }

    [Fact]
    public void NamedScenesSurvivePictureEvictionAndUnrelatedQueriesDoNotMatch()
    {
        var memory = new VisualMemory();
        VisionSettings options = new(DurationSeconds: 2, MemoryMiB: 1);
        var source = new Surface("shop", "13");
        var pixels = Enumerable.Repeat((byte)77, 80000).ToArray();
        memory.Push(new(100, null, 2, pixels, "Накладная 12345670", true, source), options);
        memory.Push(new(500, null, 2, new byte[80000], "Накладная 12345678", true, source), options);
        memory.Push(new(970, null, 2, new byte[80000], "Уведомление 28 мест", true, source), options);
        memory.Expire(3200, options);
        Assert.Equal(0, memory.Count);
        Assert.Equal(1, memory.KeyCount);
        var first = memory.Recall("счёт 12345670", 2)!;
        Assert.Equal(source, first.Source);
        Assert.Empty(first.Frame);
        Assert.Equal(100, first.Time);
        Assert.All(pixels, b => Assert.Equal(0, b));
        Assert.Equal(970, memory.Recall("что за оповещение", 2)?.Time);
        Assert.Null(memory.Recall("накладная 12345679", 2));
        Assert.Null(memory.Recall("тот договор", 2));
        memory.Clear();
        Assert.Equal(0, memory.Bytes);
        Assert.Null(memory.Recall("счёт", 2));
    }

    [Fact]
    public void AnObjectIsBoundToTheSpecificFrameAtTheWord()
    {
        var memory = new VisualMemory();
        VisionSettings options = new();
        var source = new Surface("shop", "13");
        var point = new Pointer(100, 8, 41, 5, source);
        memory.Push(new(85, point, 5, [1], "", true, source), options);
        memory.Describe(85, 5, "Резерв", options, [new("Резерв", 5, 40, 35, 57)]);
        memory.Push(new(124, point, 5, [], "", false, source), options);
        memory.Push(new(155, point, 5, [2], "", false, source), options);
        Assert.Equal("Резерв", memory.ObjectAt(point, 133)?.Text);
        Assert.Null(memory.ObjectAt(point, 158));
        Assert.Null(memory.ObjectAt(point with { Source = new("shop", "14") }, 130));
        memory.Describe(155, 5, Privacy.Hidden, options, [new(Privacy.Hidden, 5, 40, 35, 57)]);
        Assert.Null(memory.ObjectAt(point, 157));
    }

    [Fact]
    public void ManualRateIsIndependentOfActivity()
    {
        var s = new VisionSettings(ObservationMode.Manual, 7);
        Assert.Equal(7, s.Fps(false));
        Assert.Equal(7, s.Fps(true));
        foreach (var mode in Enum.GetValues<ObservationMode>().Except([ObservationMode.Manual]))
        {
            var t = s with { Mode = mode };
            Assert.True(t.Fps(true) > t.Fps(false));
        }
    }
}
