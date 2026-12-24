using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.ModelLab;

// Replay only dispatched input in a fresh test fixture. Never reuse discarded steps,
// consult the cloud, or infer a model verdict from the independent grade.
sealed class Replay : IModelClient
{
    readonly Queue<Move[]> groups = new();
    int expected;
    internal bool Batch { get; }
    internal string TrialName { get; }

    internal Replay(string source, int limit)
    {
        using var result = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(source, "result.json")));
        if (result.RootElement.GetProperty("mode").GetString() is { } mode &&
            (mode.StartsWith("fast--") || mode.StartsWith("voice--") ||
             mode.StartsWith("listen--") || mode.StartsWith("listen-local--") ||
             mode.StartsWith("conversation--") || mode.StartsWith("free--")))
            throw new InvalidDataException("stream dispatch can precede the complete plan");
        TrialName = result.RootElement.GetProperty("trial").GetString()!;
        Batch = result.RootElement.TryGetProperty("batch", out var flag)
            ? flag.GetBoolean() : result.RootElement.GetProperty("mode").GetString() == "--batch";
        var planned = new Queue<Move>();
        var sent = new List<Move>();
        foreach (string row in File.ReadLines(Path.Combine(source, "events.jsonl")))
        {
            using var doc = JsonDocument.Parse(row);
            var e = doc.RootElement.GetProperty("value");
            if (e.TryGetProperty(Batch ? "moves" : "proposed", out var proposal))
            {
                if (sent.Count > 0) groups.Enqueue(sent.ToArray());
                sent.Clear();
                planned = new(Batch ? proposal.Deserialize<Move[]>()! : [proposal.Deserialize<Move>()!]);
            }
            if (e.TryGetProperty("dispatched", out var action))
            {
                var move = planned.Dequeue() ?? throw new InvalidDataException("missing action");
                if (action.GetString() != move.action) throw new InvalidDataException("dispatch mismatch");
                if (move.id != 0 || Elements.Direct(move.action))
                    throw new InvalidDataException("references cannot be replayed in another window");
                sent.Add(move);
                if (--limit == 0) break;
            }
        }
        if (limit != 0) throw new InvalidDataException("not enough dispatched actions");
        groups.Enqueue(sent.ToArray());
    }

    public Task<Reply> AskAsync(Query query, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var input = JsonDocument.Parse(query.Text);
        int dispatched = input.RootElement.GetProperty("history").EnumerateArray()
            .Count(e => e.TryGetProperty("submitted", out _));
        if (expected != dispatched) throw new InvalidOperationException("replay interrupted before dispatch");
        Move[] moves = groups.TryDequeue(out var next) ? next : [new Move("stop", 0, 0, 0, 0, "", "")];
        expected += moves.Length;
        return Task.FromResult(new Reply(Batch ? JsonSerializer.Serialize(new Plan(moves)) :
            JsonSerializer.Serialize(moves.Single()), null));
    }
}
