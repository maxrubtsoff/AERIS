using System.Globalization;

namespace Aeris.Probes;

internal static partial class Program
{
    // Adding a planner or a service tier does not authorize another paid probe.
    static readonly Model[] probeModels = [Model.Luna, Model.Flash, Model.Nano];

    static async Task<int> Probe(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var budget = NightBudget.Live();
        var entries = budget.Inspect();
        if (args is ["--status"])
        {
            foreach (var e in entries)
                Console.WriteLine($"{e.Ticket.Model.Id()} {e.Status}, {e.Ms} ms, " +
                    $"USD reserved {e.Ticket.Reserve}, estimate {e.Estimate?.ToString() ?? "unknown"}, " +
                    $"input {e.Usage?.Input}, cached {e.Usage?.Cached}, output {e.Usage?.Output}, audio {e.Usage?.AudioOutput}");
            return 0;
        }
        if (args is not ["--live", var name]) return 4;
        if (probeModels.Where(m => m.Id() == name).ToArray() is not [var model]) return 4;
        var previous = entries.Where(e => e.Ticket.Model == model).ToArray();
        if (previous.Length > 0 && !(model == Model.Nano &&
            previous is [{ Ticket.Reserve: .55m, Status: ChargeStatus.Failed }])) return 2;
        Credentials.Check(model);
        using var connection = new ProviderConnection(budget);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try
        {
            var reply = await connection.AskAsync(Request(model), timeout.Token);
            bool ok = reply.Text.TrimEnd('.') == "4";
            Console.WriteLine($"{name} {(ok ? "correct" : "no match")}");
        }
        catch (HttpRequestException ex) { Console.WriteLine($"{name} HTTP {(int?)ex.StatusCode} {ex.HttpRequestError}"); }
        catch (OperationCanceledException) { Console.WriteLine($"{name} cancelled"); }
        catch (InvalidDataException) { Console.WriteLine($"{name} invalid reply"); }
        _ = budget.Inspect();
        return 0;
    }
}
