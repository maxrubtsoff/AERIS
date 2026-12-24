using System.Diagnostics;
using Aeris.Core;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SearchTests()
    {
        host.Configure(host.Options with { Cloud = new(), Limits = new(), Recording = new(), Exclusions = [] });
        host.Activate();
        var history = host.History;
        const string query = "Где оставил машину?";
        const string remembered = "Автомобиль стоит на подземной парковке в секторе Б.";
        const string response = "Номер сектора Б.";
        const string filler = "Состояние счётчика изменилось, подтверждение в очереди.";
        for (int i = 0; i < 75; i++) history.Remember(Speaker.Result, $"{filler} {i}");
        history.Remember(Speaker.User, remembered);
        history.Remember(Speaker.Result, "Ключ API SENTINEL");
        for (int i = 75; i < 160; i++) history.Remember(Speaker.Result, $"{filler} {i}");
        history.Remember(Speaker.User, "Ещё один вопрос.");
        var (records, summarize) = history.ForSearch();
        Assert(summarize && !records.Any(t => t.Text.Contains("SENTINEL")) &&
            !history.ForModel(query).Contains(remembered), "invalid index source or lexical shortcut");

        using var index = host.SearchIndex = new SessionIndex();
        var elapsed = Stopwatch.StartNew();
        var cold = await index.Find(records, query, false, default);
        Assert(cold.Length == 0 && elapsed.ElapsedMilliseconds < 500, "cold load blocked the desktop");
        await Until(() => index.Count == records.Length || index.Completion.IsCompleted, "warm index", 20000);
        Assert(index.Count == records.Length, "encoder unavailable");
        Console.WriteLine($"Search indexed {index.Count} in {elapsed.Elapsed.TotalMilliseconds:F2} ms");

        int hits = 0;
        var samples = new List<double>();
        for (int i = 0; i < 16; i++)
        {
            elapsed.Restart();
            var results = await index.Find(records, query, true, default);
            samples.Add(elapsed.Elapsed.TotalMilliseconds);
            if (results.FirstOrDefault()?.Text == remembered) hits++;
            Assert(results.All(r => records.Any(t => ReferenceEquals(r, t))), "invented record");
        }
        samples.Sort();
        Console.WriteLine($"Search hits {hits}/{samples.Count} median {(samples[7] + samples[8]) / 2:F2} max {samples[^1]:F2} ms");
        Assert(hits >= 14, "search usually missed the deadline");
        using (var provider = new ScriptedPlanner(q =>
        {
            Assert(q.History.Contains(remembered) && !q.History.Contains("SENTINEL") && q.History.Length <= Conversation.ModelBudget,
                "incorrect summary or private data");
            return Answer(response);
        }))
        {
            host.Submit(query);
            await Until(() => !host.Control.Running, "semantic question");
            provider.Verify(1);
            Assert(host.LastMessage == response, "semantic answer " + host.LastMessage);
        }
        host.Command(LocalCommand.End);
        await index.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(index.Count == 0 && host.SearchIndex == null && history.Count == 0, "session data retained");

        using var missing = new SessionIndex(Path.GetFullPath("tests/speech/absent-encoder.py"));
        await missing.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert((await missing.Find(records, query, true, default)).Length == 0, "unavailable model returned data");

        // Invalid floats from the local helper disable retrieval for this session.
        string worker = Path.GetFullPath("tests/speech/stalled_index.py");
        using var malformed = new SessionIndex(worker);
        await malformed.Find([records[0] with { Text = "invalid" }], query, false, default);
        await malformed.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(malformed.Count == 0, "accepted an invalid vector");

        // This subprocess sends one vector then refuses to read any more.
        using var stalled = host.SearchIndex = new SessionIndex(worker);
        await stalled.Find(records, query, false, default);
        await Until(() => stalled.Count == 1, "stalled encoder start");
        elapsed.Restart();
        var fallback = await stalled.Find(records, query, true, default);
        Assert(fallback.Length == 0 && elapsed.ElapsedMilliseconds < 500, "slow encoder blocked the planner");
        using var cancel = new CancellationTokenSource();
        var pending = stalled.Find(records, query, true, cancel.Token);
        cancel.Cancel();
        try { await pending; throw new InvalidOperationException("ignored cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        host.Activate();
        host.History.Remember(Speaker.Result, remembered);
        host.ChangeRules(() => host.Protection.Ignore(new(ExclusionType.Window, "test")));
        Assert(host.History.Count == 0 && host.SearchIndex == null, "stale search after revocation");
        await stalled.Completion.WaitAsync(TimeSpan.FromSeconds(2));
        Assert(stalled.Count == 0, "stalled index retained");
        host.Command(LocalCommand.End);
        Console.WriteLine("Session search PASS: context, cold start, absent, malformed and stalled worker, cancel, revoke and clear");
    }
}
