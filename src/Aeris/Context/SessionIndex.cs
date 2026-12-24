using System.ComponentModel;
using System.Numerics;
using System.Threading.Channels;
using Aeris.Core;

namespace Aeris;

// One local index per open session. The producer passes permitted snapshots.
// New work supersedes pending background indexing, including a long backlog.
internal sealed class SessionIndex : IDisposable
{
    sealed record Lookup(Turn[] Records, string Query, bool Summarize)
    {
        internal readonly TaskCompletionSource<Turn[]> Reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    readonly Channel<Lookup> requests = Channel.CreateBounded<Lookup>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
        dropped => dropped.Reply.TrySetResult([]));
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<Turn, float[]> vectors = new(ReferenceEqualityComparer.Instance);
    volatile bool ready;
    volatile int count;
    int closed;

    internal int Count => count;
    internal Task Completion { get; }

    internal SessionIndex(string? script = null)
    {
        Completion = Task.Run(() => Serve(script));
    }

    internal async Task<Turn[]> Find(Turn[] records, string query, bool summarize, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var job = new Lookup(records, Privacy.Clean(query), summarize && ready && count > 0);
        if (!requests.Writer.TryWrite(job) || !job.Summarize) return [];
        try { return await job.Reply.Task.WaitAsync(TimeSpan.FromMilliseconds(45), ct); }
        catch (TimeoutException) { return []; }
    }

    async Task Serve(string? script)
    {
        var ct = lifetime.Token;
        try
        {
            using var encoder = new SentenceEncoder(script);
            await encoder.Start().WaitAsync(TimeSpan.FromSeconds(15), ct);
            ready = true;
            await foreach (var job in requests.Reader.ReadAllAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                if (job.Summarize)
                {
                    var query = await Vector(job.Query);
                    job.Reply.TrySetResult(Rank(job, query));
                }
                // Encode the newest turns first. Retry unfinished indexing on the
                // next snapshot. No history is sent to the helper in bulk.
                for (int i = job.Records.Length - 1; i >= 0; i--)
                {
                    ct.ThrowIfCancellationRequested();
                    if (requests.Reader.TryPeek(out _)) break;
                    var turn = job.Records[i];
                    if (vectors.ContainsKey(turn)) continue;
                    vectors[turn] = await Vector(turn.Text);
                    count = vectors.Count;
                }
            }

            Task<float[]> Vector(string text) => encoder.Encode(text).WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or IOException or
            InvalidDataException or Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        {
            // Search is optional. Exact retrieval remains available when the helper fails.
        }
        finally
        {
            ready = false;
            requests.Writer.TryComplete();
            while (requests.Reader.TryRead(out var pending)) pending.Reply.TrySetResult([]);
            vectors.Clear();
            count = 0;
        }
    }

    Turn[] Rank(Lookup job, float[] query)
    {
        var matches = new List<(Turn Entry, float Score)>();
        foreach (var turn in job.Records)
        {
            if (turn.Text == job.Query || !vectors.TryGetValue(turn, out var value)) continue;
            float score = 0;
            for (int i = 0; i < query.Length; i += Vector<float>.Count)
                score += Vector.Dot(new Vector<float>(query, i), new Vector<float>(value, i));
            if (score >= .40f) matches.Add((turn, score));
        }
        return [.. matches.OrderByDescending(m => m.Score).ThenByDescending(m => m.Entry.Time)
            .Select(m => m.Entry).DistinctBy(t => t.Text).Take(3)];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        requests.Writer.TryComplete();
        lifetime.Cancel();
        _ = Completion.ContinueWith(_ => lifetime.Dispose(), TaskScheduler.Default);
    }
}
