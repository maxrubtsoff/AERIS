using Microsoft.Data.Sqlite;

namespace Aeris.Cloud;

public sealed record SpendingLimits(decimal? Session = null, decimal? Day = null, decimal? Month = null);
public enum Period { Session, Day, Week, Month, Task }
public sealed record Subtotal(Model Model, long Calls, long Input, long Output, decimal Estimated, decimal Held)
{
    public string Label { get; init; } = Model.Label();
}
public sealed record Statement(IReadOnlyList<Subtotal> Items, TimeSpan Active)
{
    public long Requests => Items.Sum(i => i.Calls);
    public decimal Estimate => Items.Sum(i => i.Estimated);
    public decimal Held => Items.Sum(i => i.Held);
    public decimal? PerHour => Active.TotalSeconds <= 0 ? null : Estimate * TimeSpan.TicksPerHour / Active.Ticks;
}

// Daily usage and monotonic activity intervals are independent of session memory.
// Windows' SQLite serializes reservations across concurrent callers/processes.
public sealed class Spending : IAccounting
{
    const decimal Scale = 1_000_000_000_000m;
    readonly string connection;
    readonly TimeProvider time;
    // The local activity writer, reservation and receipt share one SQLite file.
    // Enter only for a database operation. Never hold this lock during transport
    // or when granting one request from the dispatcher.
    readonly Lock database = new();
    readonly Lock approval = new();
    WeakReference<Query>? authorized;
    public SpendingLimits Limits { get; set; } = new();

    static Spending() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    public Spending(string directory, TimeProvider? time = null)
    {
        this.time = time ?? TimeProvider.System;
        Directory.CreateDirectory(directory);
        connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "usage.sqlite"), Pooling = false, DefaultTimeout = 3
        }.ConnectionString;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS calls(
              id TEXT NOT NULL PRIMARY KEY, session TEXT NOT NULL, job TEXT NOT NULL, day INTEGER NOT NULL,
              model INTEGER NOT NULL, status INTEGER NOT NULL, amount INTEGER NOT NULL CHECK(amount>0),
              estimate INTEGER, input INTEGER, output INTEGER, ms INTEGER);
            CREATE INDEX IF NOT EXISTS by_day ON calls(day);
            CREATE INDEX IF NOT EXISTS by_session ON calls(session);
            CREATE INDEX IF NOT EXISTS by_job ON calls(job);
            CREATE TABLE IF NOT EXISTS profiles(
              id TEXT NOT NULL PRIMARY KEY REFERENCES calls(id), label TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS activity(
              session TEXT NOT NULL, day INTEGER NOT NULL, ticks INTEGER NOT NULL, PRIMARY KEY(session, day));
            """;
        command.ExecuteNonQuery();
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    static int Day(DateTimeOffset t) => DateOnly.FromDateTime(t.DateTime).DayNumber;
    static int Month(DateTimeOffset t) => new DateOnly(t.Year, t.Month, 1).DayNumber;
    static int Monday(DateTimeOffset t) => Day(t) - ((int)t.DayOfWeek + 6) % 7;
    static long Units(decimal value) => (long)decimal.Ceiling(value * Scale);

    public static decimal Forecast(Query q)
    {
        // Preflight estimate, not the development budget. Count bytes rather than words
        // to allow for tokenization, the chat envelope, media, reasoning and peak rates.
        int n = q.TextBytes + q.SchemaBytes + 1024 + ((q.Image == null ? 0 : 1) + q.AgentImageCount) * 32_768;
        if (q.Video != null) n += 2048 * Video.Frames;
        var estimate = q.Model switch
        {
            Model.Luna or Model.LunaFast or Model.Terra =>
                q.Model.Estimate(new Usage(n, q.MaxOutput, Written: n), DateTimeOffset.UnixEpoch) * 1_100_000m,
            Model.Flash => n * .30m + q.MaxOutput * 1.2m,
            Model.Nano => n * .105m + q.MaxOutput * .30m,
            // Reserve for uncompressed images, all 30 seconds of mono speech
            // and the single text response. No conversation history on this socket.
            Model.Qwen => (n + OmniInput.FrameLimit * 1280) * .23m +
                          OmniInput.Seconds * 7 * .93m + q.MaxOutput * .70m,
            Model.Live => n * 1m + q.MaxOutput * 12m,
            Model.Custom when q.Profile != null => q.Profile.Cost(n, q.MaxOutput),
            _ => throw new InvalidDataException()
        };
        return decimal.Ceiling(estimate * 1.10m) / 1_000_000m;
    }

    public void PermitOnce(Query query)
    {
        lock (approval) authorized = new(query);
    }

    public Ticket Reserve(Query query)
    {
        query.Validate();
        return Reserve(query.Session, query.TaskId, Forecast(query), query.Profile?.Label, query);
    }

    internal Ticket ReserveSpeech(Guid session, Guid task) =>
        Reserve(session, task, Inworld.Price(30_000), Inworld.Label, null);

    Ticket Reserve(Guid session, Guid task, decimal amount, string? label, Query? query)
    {
        lock (database)
        {
            bool permitted;
            lock (approval)
            {
                permitted = query != null && authorized != null && authorized.TryGetTarget(out var allowed) && ReferenceEquals(query, allowed);
                if (permitted) authorized = null;
            }
            var at = time.GetLocalNow();
            var ticket = new Ticket(Guid.NewGuid(), query?.Model ?? Model.Custom, at, amount) { Profile = query?.Profile };
            using var db = Open();
            using var tx = db.BeginTransaction(deferred: false);
            var limits = Limits;
            void Check(decimal? limit, string where, object value, string period)
            {
                if (ticket.Reserve == 0 || permitted || limit == null) return;
                using var read = db.CreateCommand();
                read.Transaction = tx;
                read.CommandText = $"SELECT COALESCE(SUM(COALESCE(estimate,amount)),0) FROM calls WHERE {where}";
                read.Parameters.AddWithValue("$v", value);
                decimal spent = Convert.ToInt64(read.ExecuteScalar()) / Scale;
                if (spent >= limit || spent + ticket.Reserve > limit)
                    throw new LimitException(CloudLocale.T(
                        $"Лимит на {period} — {limit:0.#########} USD. С учётом резервов уже занято {spent:0.#########} USD.",
                        $"Spending limit for {period} is {limit:0.#########} USD. {spent:0.#########} USD already used (including held)."), ticket.Reserve);
            }
            Check(limits.Session, "session=$v", session.ToString("N"), CloudLocale.T("сеанс", "session"));
            Check(limits.Day, "day=$v", Day(at), CloudLocale.T("день", "day"));
            Check(limits.Month, "day>=$v", Month(at), CloudLocale.T("месяц", "month"));
            using var row = db.CreateCommand();
            row.Transaction = tx;
            row.CommandText = """
                INSERT INTO calls(id,session,job,day,model,status,amount,estimate)
                VALUES($id,$session,$job,$day,$model,$status,$amount,$known)
                """;
            row.Parameters.AddWithValue("$id", ticket.Id.ToString("N"));
            row.Parameters.AddWithValue("$session", session.ToString("N"));
            row.Parameters.AddWithValue("$job", task.ToString("N"));
            row.Parameters.AddWithValue("$day", Day(at));
            row.Parameters.AddWithValue("$model", (int)ticket.Model);
            row.Parameters.AddWithValue("$status", (int)ChargeStatus.Reserved);
            // Existing databases require amount > 0. A free local call always has a known zero estimate.
            row.Parameters.AddWithValue("$amount", Math.Max(1L, Units(ticket.Reserve)));
            row.Parameters.AddWithValue("$known", ticket.Reserve == 0 ? 0 : DBNull.Value);
            row.ExecuteNonQuery();
            if (label != null)
            {
                row.CommandText = "INSERT INTO profiles(id,label) VALUES($id,$label)";
                row.Parameters.AddWithValue("$label", label);
                row.ExecuteNonQuery();
            }
            tx.Commit();
            return ticket;
        }
    }

    public void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds) =>
        Complete(ticket, result, usage, milliseconds, null);

    internal void CompleteSpeech(Ticket ticket, ChargeStatus result, long elapsed, int? audioMs) =>
        Complete(ticket, result, null, elapsed, audioMs is int ms ? Inworld.Price(ms) : null);

    void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds, decimal? cost)
    {
        if (result == ChargeStatus.Reserved || milliseconds < 0) throw new InvalidOperationException();
        using var access = database.EnterScope();
        using var db = Open();
        using var row = db.CreateCommand();
        row.CommandText = """
            UPDATE calls SET status=$result, estimate=$estimate, input=$input, output=$output, ms=$ms
            WHERE id=$id AND model=$model AND amount=$amount AND status=$pending
            """;
        row.Parameters.AddWithValue("$id", ticket.Id.ToString("N"));
        row.Parameters.AddWithValue("$model", (int)ticket.Model);
        row.Parameters.AddWithValue("$amount", Math.Max(1L, Units(ticket.Reserve)));
        row.Parameters.AddWithValue("$pending", (int)ChargeStatus.Reserved);
        row.Parameters.AddWithValue("$result", (int)result);
        row.Parameters.AddWithValue("$ms", milliseconds);
        object estimate = cost.HasValue ? Units(cost.Value) : ticket.Reserve == 0 ? 0L : DBNull.Value;
        if (usage is { Valid: true } && result == ChargeStatus.Received)
            estimate = Units(ticket.Profile is { } profile ? profile.Cost(usage.Input, usage.Output) / 1_000_000m
                : ticket.Model.Estimate(usage, ticket.At));
        row.Parameters.AddWithValue("$estimate", estimate);
        row.Parameters.AddWithValue("$input", (object?)usage?.Input ?? DBNull.Value);
        row.Parameters.AddWithValue("$output", (object?)usage?.Output ?? DBNull.Value);
        if (row.ExecuteNonQuery() != 1) throw new InvalidDataException("Нет действующего резерва.");
    }

    public void Activity(Guid session, DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from || session == Guid.Empty) return;
        using var access = database.EnterScope();
        using var db = Open();
        using var tx = db.BeginTransaction();
        while (from < to)
        {
            var local = TimeZoneInfo.ConvertTime(from, time.LocalTimeZone);
            var midnight = local.Date.AddDays(1);
            var next = new DateTimeOffset(midnight, time.LocalTimeZone.GetUtcOffset(midnight));
            var end = next < to ? next : to;
            if (end <= from) throw new InvalidDataException();
            using var row = db.CreateCommand();
            row.Transaction = tx;
            row.CommandText = """
                INSERT OR REPLACE INTO activity(session,day,ticks) VALUES(
                    $session,$day,$ticks+COALESCE((SELECT ticks FROM activity WHERE session=$session AND day=$day),0))
                """;
            row.Parameters.AddWithValue("$session", session.ToString("N"));
            row.Parameters.AddWithValue("$day", Day(local));
            row.Parameters.AddWithValue("$ticks", (end - from).Ticks);
            row.ExecuteNonQuery();
            from = end;
        }
        tx.Commit();
    }

    public Statement Read(Period period, Guid session, Guid? job = null)
    {
        using var access = database.EnterScope();
        var now = time.GetLocalNow();
        using var db = Open();
        using var read = db.CreateCommand();
        string where = period switch
        {
            Period.Session => "session=$v",
            Period.Task => "job=$v",
            _ => "day BETWEEN $v AND $end"
        };
        read.Parameters.AddWithValue("$v", period switch
        {
            Period.Task => (job ?? Guid.Empty).ToString("N"),
            Period.Session => session.ToString("N"),
            Period.Day => Day(now),
            Period.Week => Monday(now),
            Period.Month => Month(now),
            _ => throw new ArgumentOutOfRangeException(nameof(period))
        });
        if (period is not (Period.Session or Period.Task)) read.Parameters.AddWithValue("$end", Day(now));
        read.CommandText = $"""
            SELECT model, COUNT(*), SUM(COALESCE(input,0)), SUM(COALESCE(output,0)),
              SUM(COALESCE(estimate,0)), SUM(CASE WHEN estimate IS NULL THEN amount ELSE 0 END), label
            FROM calls LEFT JOIN profiles USING(id) WHERE {where} GROUP BY model,label ORDER BY model,label
            """;
        var totals = new List<Subtotal>();
        using (var rows = read.ExecuteReader())
            while (rows.Read())
                totals.Add(new((Model)rows.GetInt32(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3),
                    rows.GetInt64(4) / Scale, rows.GetInt64(5) / Scale)
                { Label = rows.IsDBNull(6) ? ((Model)rows.GetInt32(0)).Label() : rows.GetString(6) });
        if (period == Period.Task) return new(totals, TimeSpan.Zero);
        read.CommandText = $"SELECT COALESCE(SUM(ticks),0) FROM activity WHERE {where}";
        return new(totals, TimeSpan.FromTicks(Convert.ToInt64(read.ExecuteScalar())));
    }
}
