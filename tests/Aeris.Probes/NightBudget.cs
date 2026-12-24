using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aeris.Probes;

// This policy is only linked into the autonomous development probe, never the product.
// One Windows account, one file for all four providers, no reset, refund or date partition.
internal sealed class NightBudget(string root, TimeProvider time, Func<Model, decimal> price) : IAccounting
{
    internal sealed record Entry(Ticket Ticket, ChargeStatus Status = ChargeStatus.Reserved,
        Usage? Usage = null, decimal? Estimate = null, long? Ms = null);
    private sealed record Journal(Guid Id, List<Entry> Entries);
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private string Marker => Path.Combine(root, "night-budget.started");
    internal string FileName => Path.Combine(root, "bench", "night-budget.json");
    private string Next => FileName + ".next";

    // Live entry point pins the location, payload and limit. Tests use disposable roots.
    internal static NightBudget Live() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS"),
        TimeProvider.System, ProbeCost);

    internal static decimal ProbeCost(Model model) => model switch
    {
        Model.Luna => .90m,
        Model.Flash => .90m,
        // The corrected low request has one shared context window (prompt + completion).
        // Even pricing all 1,048,576 tokens as output costs at most $0.3145728.
        Model.Nano => .38m,
        Model.Live => .98m,
        _ => throw new InvalidDataException()
    };

    internal const string Prompt = "2+2? Reply 4.";
    internal static int Cap(Model model) => model switch
    {
        Model.Luna or Model.Flash => 32,
        Model.Nano => 128,
        Model.Live => 64,
        _ => throw new InvalidDataException()
    };

    // Never called implicitly, including if either file disappears.
    internal void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        if (File.Exists(FileName) || File.Exists(Next)) throw new IOException("Журнал уже существует.");
        using var marker = new FileStream(Marker, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        Write(marker, new Journal(Guid.NewGuid(), []), false);
    }

    private FileStream Exclusive()
    {
        for (int n = 0; ; ++n)
        {
            try { return new FileStream(Marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (n < 500 && (ex.HResult & 0xFFFF) == 32) { Thread.Sleep(10); }
        }
    }

    private Journal Read(FileStream marker)
    {
        if (marker.Length != 32 || File.Exists(Next)) throw new InvalidDataException();
        Span<byte> expected = stackalloc byte[32];
        marker.ReadExactly(expected);
        byte[] bytes = File.ReadAllBytes(FileName);
        if (!CryptographicOperations.FixedTimeEquals(expected, SHA256.HashData(bytes)))
            throw new InvalidDataException("Потерян или изменён журнал. Запрос запрещён.");

        var journal = JsonSerializer.Deserialize<Journal>(bytes, Json) ?? throw new InvalidDataException();
        var rows = journal.Entries;
        if (journal.Id == Guid.Empty || rows.Any(row => !Enum.IsDefined(row.Ticket.Model)
            || row.Ticket.Reserve <= 0 || !Enum.IsDefined(row.Status) || row.Estimate > row.Ticket.Reserve)
            || rows.DistinctBy(row => row.Ticket.Id).Count() != rows.Count
            || rows.GroupBy(row => row.Ticket.Model).Any(g => g.Sum(row => row.Ticket.Reserve) > 1m))
            throw new InvalidDataException();
        return journal;
    }

    private void Write(FileStream marker, Journal journal, bool replace)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(journal, Json);
        using (var pending = new FileStream(Next, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            pending.Write(bytes);
            pending.Flush(true);
        }
        // A crash between replacement and marker update blocks future payments.
        File.Move(Next, FileName, replace);
        marker.Position = 0;
        marker.Write(SHA256.HashData(bytes));
        marker.Flush(true);
        marker.Position = 0;
        _ = Read(marker);
    }

    internal Entry[] Inspect()
    {
        using var marker = Exclusive();
        return Read(marker).Entries.ToArray();
    }

    public Ticket Reserve(Query query)
    {
        if (query.Text != Prompt || query.Instructions != null || query.Image != null || query.Video != null || query.Structured ||
            query.ResponseSchema != null || query.MaxOutput != Cap(query.Model))
            throw new InvalidDataException("Разрешена только фиксированная синтетическая проба.");
        using var marker = Exclusive();
        var journal = Read(marker);
        decimal amount = price(query.Model);
        decimal spent = journal.Entries.Where(r => r.Ticket.Model == query.Model).Sum(r => r.Ticket.Reserve);
        if (amount <= 0 || amount > 1m - spent)
            throw new LimitException("Бюджет модели исчерпан.", amount);
        var ticket = new Ticket(Guid.NewGuid(), query.Model, time.GetUtcNow(), amount);
        journal.Entries.Add(new Entry(ticket));
        Write(marker, journal, true);
        return ticket;
    }

    public void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds)
    {
        using var marker = Exclusive();
        var journal = Read(marker);
        int i = journal.Entries.FindIndex(e => e.Ticket == ticket && e.Status == ChargeStatus.Reserved);
        if (i < 0 || result == ChargeStatus.Reserved || milliseconds < 0)
            throw new InvalidDataException();
        decimal? estimate = usage == null ? null : ticket.Model.Estimate(usage, ticket.At);
        journal.Entries[i] = new Entry(ticket, result, usage, estimate, milliseconds);
        Write(marker, journal, true);
    }
}
