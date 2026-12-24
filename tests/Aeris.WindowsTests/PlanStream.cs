using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task PlanStream()
    {
        await FocusFixture();
        host.Configure(host.Options with { Cloud = new(Primary: Model.Terra) { Fallbacks = [Model.Nano] } });
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int requests = 0;
        host.SimulatedOnline = () => true;
        host.SimulatedProvider = new MeteredClient(host.Book, async (query, ct) =>
        {
            int call = Interlocked.Increment(ref requests);
            Console.WriteLine($"stream request {call} {query.Model}");
            if (call > 2 || query.Model != Model.Terra) throw new InvalidOperationException();
            if (call == 1) return PlanReply(new { action = "read", target = "act", observation = "controls",
                risk = "low", confirm = false, reversible = true, others = false, reason = "Доступ" });
            var data = PromptSnapshot.Read(query);
            if (query.Image != null || !data.Screen.Contains("Фильтр") || query.TextDelta == null ||
                query.ResponseSchema?.GetRawText().Contains("\"effect\"") != true) throw new InvalidOperationException();
            query.TextDelta("""{"steps":[{"action":"on","target":"Фильтр","risk":"low","effect":"local","reason":"выбор","complete":false}""");
            await release.Task.WaitAsync(ct);
            throw new InvalidDataException("connection interrupted after the first command");
        });
        host.Activate();
        host.Submit("Включи фильтр");
        try
        {
            await Until(() => Last == "1 1 Маяк" || !host.Control.Running || host.Pending != null,
                "dispatch before receipt", 8000);
            Assert(Last == "1 1 Маяк" && host.Control.Running, "prefix was not dispatched " + host.LastMessage);
        }
        finally { release.TrySetResult(); }
        await Until(() => !host.Control.Running, "interrupted series", 5000);
        Assert(requests == 2 && Last == "1 1 Маяк" && host.LastMessage?.Contains("прервался") == true,
            "replay or fallback after dispatch " + host.LastMessage);
    }
}
