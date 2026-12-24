using Aeris.Core;

namespace Aeris.Tests;

public sealed class StepClocksTests
{
    [Fact]
    public void ComputesAllSixClocksAndFormatsSummary()
    {
        var timing = new ActionTiming(turn: 1, index: 0, action: "click")
        {
            FrameMs = 100,
            RequestMs = 115,
            HeadersMs = 155,
            FirstTokenMs = 315,
            StepReadyMs = 355,
            DispatchedMs = 365,
            AppResponseMs = 420,
            FeedbackMs = 435
        };

        var clocks = timing.Read();
        Assert.Equal(15, clocks.Observation);
        Assert.Equal(40, clocks.Transport);
        Assert.Equal(160, clocks.Inference);
        Assert.Equal(40, clocks.Generation);
        Assert.Equal(10, clocks.Dispatch);
        Assert.Equal(55, clocks.AppResponse);
        Assert.Equal(15, clocks.Feedback);
        Assert.Equal(265, clocks.Total);

        var formatted = clocks.Format();
        Assert.Contains("obs=15.0", formatted);
        Assert.Contains("inf=160.0", formatted);
        Assert.Contains("total=265.0", formatted);
    }

    [Fact]
    public void ClockBookSummarizesPercentilesAndBoundsCapacity()
    {
        var book = new ClockBook(capacity: 5);
        for (int i = 1; i <= 7; i++)
        {
            book.Record(new ActionTiming(i, 0, "click")
            {
                FrameMs = 0,
                RequestMs = i * 10,
                HeadersMs = i * 10 + 5,
                FirstTokenMs = i * 10 + 25,
                StepReadyMs = i * 10 + 35,
                DispatchedMs = i * 10 + 40,
                AppResponseMs = i * 10 + 60,
                FeedbackMs = i * 10 + 70
            });
        }

        // Capacity=5 retains items 3, 4, 5, 6, 7 -> observation = 30, 40, 50, 60, 70.
        Assert.Equal(5, book.Snapshot().Length);
        var summary = book.Summarize();
        Assert.Equal(5, summary.Count);
        Assert.Equal(50, summary.Observation?.P50);
        Assert.True(summary.Observation?.P95 >= 65);
        Assert.Equal(5, summary.Transport?.P50);
        Assert.Equal(20, summary.Inference?.P50);
        Assert.Equal(5, summary.Dispatch?.P50);
        Assert.Equal(20, summary.AppResponse?.P50);
        Assert.Equal(10, summary.Feedback?.P50);
    }

    [Fact]
    public void SessionClockIsMonotonic()
    {
        var clock = new SessionClock();
        double a = clock.NowMs();
        Thread.SpinWait(10_000);
        double b = clock.NowMs();
        Assert.True(b >= a);
    }
}
