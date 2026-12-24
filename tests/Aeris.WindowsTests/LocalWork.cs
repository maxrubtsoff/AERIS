using System.Diagnostics;
using System.Text.Json;
using Aeris.Cloud;
using Aeris.Core;

namespace Aeris.WindowsTests;

// No UI, audio or provider. The same calls are made in the same order on every run.
internal static class LocalWork
{
    internal static void Run()
    {
        Phrases();
        Accounting();
    }

    static void Phrases()
    {
        string[] samples =
        [
            "Включи фильтр", "Что видно на экране?", "Перенеси окно к правому краю.", "Верни прежний текст",
            "Замени второй абзац на «Парк».", "Что менялось в таблице?", "Открой окно с подборкой",
            "Было бы удобнее расположить эти два окна рядом", "Добавь абзац с текстом «Пример»"
        ];
        for (int cycle = 0; cycle <= 6; cycle++)
        {
            foreach (var sample in samples)
            {
                string text = sample;
                long bytes = GC.GetAllocatedBytesForCurrentThread();
                long first = Stopwatch.GetTimestamp();
                Commands.Addressed("Аэрис", text, out var body);
                if (body != text) throw new InvalidDataException("commands");
                long edit = Stopwatch.GetTimestamp();
                var input = Plan.Agent(body, "", "", "", "", AccessPlan.InitialTools(false), default, 0, 0, null, "");
                long other = Stopwatch.GetTimestamp();
                if (JsonElement.Parse(input.Data).GetProperty("request").GetString() != text)
                    throw new InvalidDataException("request");
                long end = Stopwatch.GetTimestamp();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
                Console.WriteLine(JsonSerializer.Serialize(new { type = "phrase", cycle, allocated,
                    total = Stopwatch.GetElapsedTime(first, end).TotalMilliseconds,
                    start = Stopwatch.GetElapsedTime(first, edit).TotalMilliseconds,
                    editor = Stopwatch.GetElapsedTime(edit, other).TotalMilliseconds,
                    other = Stopwatch.GetElapsedTime(other, end).TotalMilliseconds }));
            }
        }
    }

    static void Accounting()
    {
        const int rounds = 24;
        var folder = Path.GetFullPath("artifacts/night/spending/" + Guid.NewGuid().ToString("N"));
        var book = new Spending(folder);
        Query query = new(Guid.NewGuid(), Guid.NewGuid(), Model.Luna, "Изолированный замер", 1200);
        var now = DateTimeOffset.Now;
        using var barrier = new Barrier(2);
        var activity = Task.Factory.StartNew(() =>
        {
            for (int i = 0; i <= rounds; i++)
            {
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                book.Activity(query.Session, now, now.AddMilliseconds(25));
                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        for (int i = 0; i <= rounds; i++)
        {
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            long start = Stopwatch.GetTimestamp();
            var ticket = book.Reserve(query);
            long commit = Stopwatch.GetTimestamp();
            book.Complete(ticket, ChargeStatus.Received, new Usage(280, 20), 1);
            long end = Stopwatch.GetTimestamp();
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Console.WriteLine(JsonSerializer.Serialize(new { type = "accounting", cycle = i, total = elapsed,
                reserve = Stopwatch.GetElapsedTime(start, commit).TotalMilliseconds,
                complete = Stopwatch.GetElapsedTime(commit, end).TotalMilliseconds,
                reply = Stopwatch.GetElapsedTime(start, end).TotalMilliseconds }));
        }
        activity.GetAwaiter().GetResult();
        var report = new Spending(folder).Read(Period.Session, query.Session);
        if (report.Held != 0 || report.Requests != rounds + 1 || report.Estimate <= 0 ||
            report.Active != TimeSpan.FromMilliseconds(25 * (rounds + 1)) ||
            report.Items.Single().Input != 280 * (rounds + 1) || report.Items.Single().Output != 20 * (rounds + 1))
            throw new InvalidDataException("ledger");
        Console.Error.WriteLine("Local work PASS: 84 phrases, 25 simultaneous local reservations and activity records, all persisted");
    }
}
