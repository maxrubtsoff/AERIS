using Aeris.Cloud;

namespace Aeris.Tests;

public sealed class StreamGuardTests
{
    [Fact]
    public void DeduplicatesReordersAndResumesMatchingAttempts()
    {
        var guard = new StreamGuard();

        // Out-of-order arrival waits for gap, then emits cleanly once.
        Assert.Equal("", guard.Feed(new StreamDelta("world", Offset: 6, Attempt: 0)));
        Assert.Equal(1, guard.Missing);
        Assert.Equal("hello world", guard.Feed(new StreamDelta("hello ", Offset: 0, Attempt: 0)));
        Assert.Equal(0, guard.Missing);
        Assert.Equal(1, guard.Reordered);

        // Duplicate chunk is dropped silently.
        Assert.Equal("", guard.Feed(new StreamDelta("hello ", Offset: 0, Attempt: 0)));
        Assert.Equal(1, guard.Repeats);

        // Attempt 1 repeats the same prefix, then continues beyond what was already emitted.
        Assert.Equal("", guard.Feed(new StreamDelta("hello world", Offset: 0, Attempt: 1)));
        Assert.Equal("!", guard.Feed(new StreamDelta("!", Offset: 11, Attempt: 1)));
        Assert.Equal("hello world!", guard.Text);
        Assert.Equal(1, guard.Restarts);
        Assert.Null(guard.Diverged);
    }

    [Fact]
    public void StopsOnDivergentRetryOrConflictingChunk()
    {
        var guard = new StreamGuard();
        Assert.Equal("click #1", guard.Feed(new StreamDelta("click #1", Offset: 0, Attempt: 0)));

        // Retry emits a different plan -> must diverge immediately and emit nothing.
        Assert.Equal("", guard.Feed(new StreamDelta("click #2", Offset: 0, Attempt: 1)));
        Assert.NotNull(guard.Diverged);
        Assert.Equal("", guard.Feed(new StreamDelta("more", Offset: 8, Attempt: 1)));

        // Conflicting overlapping chunk on same attempt also diverges.
        var overlap = new StreamGuard();
        Assert.Equal("abcd", overlap.Feed(new StreamDelta("abcd", Offset: 0, Attempt: 0)));
        Assert.Equal("", overlap.Feed(new StreamDelta("abXY", Offset: 0, Attempt: 0)));
        Assert.NotNull(overlap.Diverged);
    }
}
