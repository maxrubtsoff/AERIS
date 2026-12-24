using System.Diagnostics;

namespace Aeris.Probes;

internal static partial class Program
{
    internal static Query Request(Model model) =>
        new(Guid.NewGuid(), Guid.NewGuid(), model, NightBudget.Prompt, NightBudget.Cap(model));

    static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--child", var dir, var mode])
            {
                if (!Guid.TryParseExact(dir, "N", out _)) return 3;
                var budget = new NightBudget(Temporary(dir), TimeProvider.System, _ => .10m);
                try
                {
                    _ = budget.Reserve(Request(Model.Luna));
                    if (mode == "interrupt") Environment.Exit(33);
                    return 0;
                }
                catch (LimitException) { return 2; }
            }
            if (args is ["--bench-pipeline", ..])
            {
                await PipelineBenchmark.Run(args.Skip(1).ToArray());
                return 0;
            }
            if (args is ["--native-probe"])
                return await NativeProbe.Run();
            if (args.Length != 0) return await Probe(args);
            await VerifyGate();
            return 0;
        }
        catch (Exception ex)
        {
            // No request payloads, response bodies, headers or keys in diagnostics.
            Console.Error.WriteLine("Stopped: " + ex.GetType().Name);
            return 1;
        }
    }

    static string Temporary(string id) => Path.GetFullPath(Path.Combine("artifacts/night/budget-tests", id));
    static Process Child(string id, string mode)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "--child", id, mode }
        };
        return Process.Start(info) ?? throw new InvalidOperationException();
    }

    sealed class Tomorrow : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(1);
    }

    static void Check(bool success)
    {
        if (!success) throw new InvalidOperationException();
    }

    static async Task Expect<T>(Func<Task> run) where T : Exception
    {
        try { await run(); }
        catch (T) { return; }
        throw new InvalidOperationException();
    }

    static async Task VerifyGate()
    {
        string id = Guid.NewGuid().ToString("N");
        string path = Temporary(id);
        var budget = new NightBudget(path, TimeProvider.System, _ => .10m);
        budget.Initialize();
        byte[] empty = File.ReadAllBytes(budget.FileName);
        using (var child = Child(id, "interrupt"))
        {
            await child.WaitForExitAsync();
            Check(child.ExitCode == 33);
        }
        Check(budget.Inspect().Single().Status == ChargeStatus.Reserved);
        var retry = Request(Model.Luna);
        for (int i = 0; i < 7; i++) _ = budget.Reserve(retry);
        var children = Enumerable.Range(0, 12).Select(_ => Child(id, "reserve")).ToArray();
        await Task.WhenAll(children.Select(c => c.WaitForExitAsync()));
        Check(children.Count(c => c.ExitCode == 0) == 2 && children.Count(c => c.ExitCode == 2) == 10);
        foreach (var child in children) child.Dispose();
        var resumed = new NightBudget(path, new Tomorrow(), _ => .10m);
        Check(resumed.Inspect().Sum(e => e.Ticket.Reserve) == 1m);
        int sends = 0;
        var client = new MeteredClient(resumed, (_, _) =>
        {
            sends++;
            return Task.FromResult(new Reply("4", new Usage(7, 1)));
        });
        await Expect<LimitException>(() => client.AskAsync(retry, default));
        Check(sends == 0);
        _ = await client.AskAsync(Request(Model.Flash), default);
        Check(sends == 1 && resumed.Inspect()[^1] is { Estimate: > 0, Status: ChargeStatus.Received });
        var timeout = new MeteredClient(resumed, async (_, token) =>
            { await Task.Delay(Timeout.Infinite, token); return new Reply("", null); });
        using var cts = new CancellationTokenSource(100);
        await Expect<OperationCanceledException>(() => timeout.AskAsync(Request(Model.Nano), cts.Token));
        Check(resumed.Inspect()[^1] is { Estimate: null, Status: ChargeStatus.Cancelled, Ticket.Reserve: .10m });
        var missing = new MeteredClient(resumed, (_, _) => Task.FromResult(new Reply("4", new Usage(-1, 0))));
        await missing.AskAsync(Request(Model.Live), default);
        Check(resumed.Inspect()[^1] is { Estimate: null, Status: ChargeStatus.Incomplete, Ticket.Reserve: .10m });
        var next = Request(Model.Flash);
        foreach (var invalid in new[] { next with { Text = "other" }, next with { MaxOutput = 999 },
                                       next with { Image = new byte[10] }, next with { Structured = true },
                                       next with { Structured = true, Instructions = "extra" },
                                       Request(Model.Luna) with { Structured = true,
                                           ResponseSchema = System.Text.Json.JsonSerializer.SerializeToElement(new { type = "object" }) },
                                       Request(Model.Live) with { Video = new Video(_ => throw new Exception(), () => true) } })
            await Expect<AccountingException>(() => client.AskAsync(invalid, default));
        byte[] saved = File.ReadAllBytes(budget.FileName);
        Check(!System.Text.Encoding.UTF8.GetString(saved).Contains(NightBudget.Prompt));
        File.WriteAllBytes(budget.FileName, empty);
        await Expect<AccountingException>(() => client.AskAsync(next, default));
        File.WriteAllBytes(budget.FileName, saved[..10]);
        await Expect<AccountingException>(() => client.AskAsync(next, default));
        File.Delete(budget.FileName);
        await Expect<AccountingException>(() => client.AskAsync(next, default));
        await Expect<IOException>(() => Task.Run(budget.Initialize));
        File.WriteAllBytes(budget.FileName, saved);
        File.Delete(Path.Combine(path, "night-budget.started"));
        await Expect<AccountingException>(() => client.AskAsync(next, default));
        Check(sends == 1);
        string simulate = Temporary(Guid.NewGuid().ToString("N"));
        var initial = new NightBudget(simulate, TimeProvider.System, _ => .55m);
        initial.Initialize();
        initial.Complete(initial.Reserve(Request(Model.Nano)), ChargeStatus.Failed, null, 384);
        var full = new NightBudget(simulate, TimeProvider.System, NightBudget.ProbeCost);
        // The isolated ledger still needs to read a complete historical run.
        foreach (var model in probeModels.Append(Model.Live))
        {
            var q = Request(model);
            var t = full.Reserve(q);
            full.Complete(t, ChargeStatus.Received, new Usage(100, 1), 0);
            await Expect<LimitException>(() => Task.Run(() => full.Reserve(q)));
        }
        Check(full.Inspect().Length == 5);
        Check(full.Inspect().Where(e => e.Ticket.Model == Model.Nano).Sum(e => e.Ticket.Reserve) == .93m);
        Console.WriteLine("PASS budget: 2/12 concurrent requests admitted at $0.80, 10 denied. " +
            "Crash, next day, retry, timeout, alternate providers, invalid usage and missing or stale ledger checked. No network.");
    }
}
