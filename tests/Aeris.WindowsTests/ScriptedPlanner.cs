using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Test double at the provider boundary. Every request still passes through normal
    // context assembly, privacy, the spending ledger, plan validation and the live executor.
    sealed record PromptSnapshot(string Available, string Request, string History, string Screen, string LastResult)
    {
        internal sealed record Choice(string Action, string Target, string Value = "", double? Amount = null, string? Rank = null);
        public SourceNote[] Sources { get; init; } = [];
        public Choice[] Choices { get; init; } = [];
        public Choice[] Verified { get; init; } = [];
        public string[] Changes { get; init; } = [];
        internal bool HasMedia { get; init; }
        internal bool CanRead => Available.Split(' ').Contains("read");
        internal static PromptSnapshot Read(Query request)
        {
            var json = request.Text[(request.Text.LastIndexOf('\n') + 1)..];
            return JsonSerializer.Deserialize<PromptSnapshot>(json, JsonSerializerOptions.Web)! with
                { HasMedia = request.Image != null || request.Video != null };
        }
    }

    sealed class ScriptedPlanner : IDisposable
    {
        readonly CloudSettings original = host.Options.Cloud;
        readonly Queue<Func<PromptSnapshot, Reply>> answers;
        readonly List<PromptSnapshot> requests = [];
        public IReadOnlyList<PromptSnapshot> Requests => requests;
        bool inspect;
        int observations;
        Exception? failure;

        // Explicit opt-in for scenarios that need a list of live labels. The
        // observation travels through the same provider and ledger as a step.
        public static ScriptedPlanner FromScreen(params Func<PromptSnapshot, Reply>[] script) =>
            new(script) { inspect = true };

        public ScriptedPlanner(params Func<PromptSnapshot, Reply>[] script)
        {
            answers = new(script);
            host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
            {
                var snapshot = PromptSnapshot.Read(request);
                requests.Add(snapshot);
                Console.WriteLine($"Model fixture {requests.Count} · {snapshot.Request} · screen {snapshot.Screen.Length}");
                if (inspect && snapshot.CanRead)
                {
                    observations++;
                    return Task.FromResult(PlanReply(ActionRow("read", "act")));
                }
                try
                {
                    if (!answers.TryDequeue(out var reply)) throw new InvalidOperationException("Unexpected model request");
                    return Task.FromResult(reply(snapshot));
                }
                catch (Exception ex)
                {
                    // The desktop handles provider failures. A fixture assertion must
                    // still fail the test, even when the expected outcome is no input.
                    failure ??= ex;
                    Console.WriteLine("Fixture error: " + ex.Message);
                    throw;
                }
            });
            host.SimulatedOnline = () => true;
            if (!original.Enabled) host.Configure(host.Options with { Cloud = new() });
        }

        public void Verify(int count)
        {
            if (inspect) Console.WriteLine($"Model fixture total {requests.Count} including {observations} observations");
            Assert(answers.Count == 0 && requests.Count == count + observations,
                $"script: {requests.Count} requests, {observations} observations, {answers.Count} unused");
        }

        public void Dispose()
        {
            host.SimulatedOnline = null;
            host.SimulatedProvider = null;
            if (host.Options.Cloud != original) host.Configure(host.Options with { Cloud = original });
            if (failure != null) throw new InvalidOperationException("Planner fixture failed", failure);
        }
    }

    static Reply SingleControl(string action, string target, string expect) =>
        PlanReply(new { action, target, expect, complete = true, risk = "low", confirm = false,
            reversible = true, others = false, reason = "Обратимое изменение представления" });

    static Func<PromptSnapshot, Reply> Execute(string action, string target, string expect = "", string? previous = null)
    {
        return request =>
        {
            Assert(request.Available.Contains(action) && request.Screen.Contains(target),
                "missing tool or actual control " + target + " in " + request.Screen);
            if (previous != null) Assert(request.History.Contains(previous), "lost session reference " + previous);
            return SingleControl(action, target, expect);
        };
    }

    // The test double can propose the exact label the user just named. Verification
    // of its presence and state is still the job of the Windows executor.
    static Reply NamedControl(PromptSnapshot request, string action, string target)
    {
        Assert(request.Available.Split(' ').Contains(action) && ScreenQuote.Contains(request.Request, target),
            "missing tool or explicit control " + target);
        Assert(request.Screen == "" || request.Screen == target, "excessive observation " + request.Screen);
        return SingleControl(action, target, "");
    }

    static Reply ForgottenReference(PromptSnapshot request)
    {
        Assert(!request.History.Contains("Зимний сад") && !request.History.Contains("Северный берег"), "old session data");
        return PlanReply(ActionRow("ask", "", "Какой вариант выбрать? В этом сеансе нет такой ссылки."));
    }
}
