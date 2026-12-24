using System.Diagnostics;
using System.Text.Json;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static readonly SemaphoreSlim localRequest = new(1, 1);
    static volatile bool localInputEnded;

    // Only the normal sanitized planner input crosses this pipe. The model
    // receives neither the fixture journal nor a list of expected moves.
    static async Task<string> InferLocally(Query query, CancellationToken token)
    {
        Assert(query.Video == null && query.Structured, "unexpected local request");
        await localRequest.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            if (localInputEnded) throw new EndOfStreamException();
            Console.WriteLine("INFER " + JsonSerializer.Serialize(new
            {
                prompt = query.Text, instructions = query.Instructions,
                image = query.Image != null, schema = query.ResponseSchema
            }));
            // The product can abandon a request at any time. Drain precisely one
            // line before reusing this pipe, including after a cancelled decision.
            string? value = await Console.In.ReadLineAsync();
            if (value == null)
            {
                // A failed inference closes the driver. This is terminal in
                // the test host, not a network outage to wait through.
                localInputEnded = true;
                throw new EndOfStreamException();
            }
            token.ThrowIfCancellationRequested();
            return JsonSerializer.Deserialize<string>(value) ?? throw new InvalidDataException();
        }
        finally { localRequest.Release(); }
    }

    static async Task LocalAgent(string[] trials, Dictation? audio = null)
    {
        bool all = trials is ["--all-tools", ..];
        if (all) trials = trials[1..];
        Assert(trials.Length > 0, "no local agent trials");
        host.Configure(host.Options with { Tools = all ? new Options().Tools : [Tool.Automation],
            Cloud = new(), Transfer = new(Transfer.Automatic, 160, 0) });
        host.SimulatedOnline = () => true;
        foreach (var trial in trials)
        {
            using var clipboard = all ? new MemoryClipboard() : null;
            host.SimulatedClipboard = clipboard;
            host.SimulatedDevices = all ? new IsolatedDevices() : null;
            host.SimulatedLanguages = all ? new TestLanguages() : null;
            try
            {
                if (audio == null) await AgentTask(trial, null);
                else await audio.RunVerified("local-" + trial, () => AgentTask(trial, audio));
            }
            finally
            {
                host.Command(LocalCommand.End);
                host.SimulatedProvider = null;
                host.SimulatedDevices = null;
                host.SimulatedLanguages = null;
                host.SimulatedClipboard = null;
                if (trial.StartsWith("dialog-", StringComparison.Ordinal) &&
                    Native.Pid(handle) == fixture.Id && !Native.IsWindowEnabled(handle))
                {
                    PostMessageW(handle, 0x8077, 0, 0);
                    await Until(() => Native.IsWindowEnabled(handle), "close trial dialog");
                    await FocusFixture();
                }
            }
            if (localInputEnded) return;
        }
    }

    static async Task<bool> AgentTask(string trial, Dictation? audio)
    {
        var example = await Example(trial);
        using var survey = example.Survey;
        int offset = JournalLines().Length;
        int trace = events.Count;
        int calls = 0, approvals = 0, refused = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, async (query, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1 && example.Shift) PostMessageW(handle, 0x8072, 0, 0);
            if (survey != null) await survey.WhileWaiting(query);
            return new Reply(await InferLocally(query, ct), null);
        });
        Console.WriteLine("TRIAL " + trial);
        var elapsed = Stopwatch.StartNew();
        if (audio == null) host.Submit(example.Request);
        else
        {
            // One spoken turn. The only text entering AERIS comes from its own recognizer.
            string phrase = example.Request.TrimEnd('.').Replace(". ", ", ");
            await audio.Say($"{host.Options.Name}, {phrase}.");
        }
        Guid? review = null;
        bool aborted = false;
        while (host.Control.Running)
        {
            // Lab watchdog only. Never limit the number of successful production steps.
            if (localInputEnded || elapsed.Elapsed > TimeSpan.FromMinutes(3) || Volatile.Read(ref calls) > 18)
            {
                host.Command(LocalCommand.Stop);
                aborted = true;
                break;
            }
            if (host.Pending is { } pending && pending.Id != review)
            {
                review = pending.Id;
                bool local = survey != null ? pending.Items.All(survey.Allows) : pending.Items.All(op =>
                    op.Effect == Effect.Device && host.SimulatedDevices is IsolatedDevices && op.Target == "output" ||
                    op.Surface.App == "invoices" &&
                    (op.Effect is Effect.Observe or Effect.Open or Effect.Press or Effect.Select or Effect.Arrange ||
                     op.Effect == Effect.Write && example.Slider != null && op.Target == example.Slider));
                if (example.NeedsQuestion && pending.Items.Any(op => op.Effect != Effect.Observe)) local = false;
                if (local) approvals++;
                else refused++;
                if (local && audio != null) await audio.Allow();
                else host.Respond(pending.Id, local);
            }
            await Task.Delay(20);
        }
        var changes = events.Skip(trace).Select(e => e.Event).Where(e => e is "placement" or "device-write");
        var log = JournalLines().Skip(offset).Concat(changes).ToArray();
        bool otherChanges = host.SimulatedLanguages is TestLanguages { Requests.Count: > 0 } ||
            host.SimulatedClipboard is MemoryClipboard { Clears: > 0 } || host.Drafts.Count > 0;
        var grade = example.Score(log);
        bool declared = events.Skip(trace).Any(e => e.Event == "task-verified");
        bool verified = survey == null ? !example.NeedsQuestion && declared && host.LastMessage?.Contains(grade.Proof) == true
            : !declared && grade.Reached && refused == 0 &&
                events.Skip(trace).Count(e => e.Event == "sources-checked") == 1 &&
                !events.Skip(trace).Any(e => e.Event == "dispatch");
        bool asked = host.Panel.ReplyOrigin.Text == "Уточнение модели" && !string.IsNullOrWhiteSpace(host.LastMessage);
        bool questioned = asked && !declared && refused == 0 && !events.Skip(trace).Any(e => e.Event == "dispatch");
        bool success = !aborted && !otherChanges && (example.NeedsQuestion ? questioned : verified) &&
            grade.Reached && grade.Correct == grade.Required && grade.Moves == grade.Required;
        Console.WriteLine("RESULT " + JsonSerializer.Serialize(new
        {
            trial, allTools = host.SimulatedDevices != null, otherChanges, calls, approvals, refused, asked, needsQuestion = example.NeedsQuestion,
            aborted, totalMs = elapsed.ElapsedMilliseconds, changed = survey?.Changed ?? log.Contains("timetable changed"),
            moves = grade.Moves, correct = grade.Correct, reached = grade.Reached, declared, verified, success, result = host.LastMessage,
            journal = log
        }));
        return success;
    }
}
