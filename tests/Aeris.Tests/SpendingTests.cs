using System.Net;
using System.Text;
using Aeris.Cloud;

namespace Aeris.Tests;

public class SpendingTests
{
    static string DirectoryForTest()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path.Name != "artifacts") path = path.Parent ?? throw new DirectoryNotFoundException();
        return Path.Combine(path.FullName, "night", "spending", Guid.NewGuid().ToString("N"));
    }

    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Value = new(2026, 11, 29, 23, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Value;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    const string Canary = "no-personal-content-in-stats";
    static Query Q(Model model = Model.Luna) => new(Guid.NewGuid(), Guid.NewGuid(), model, Canary, 128);

    [Fact]
    public void CustomRatesAndNamesSurviveModelChanges()
    {
        var directory = DirectoryForTest();
        var book = new Spending(directory);
        var profile = new ModelProfile("first", ModelApi.ChatCompletions, "https://example.org/v1/chat/completions", 2, 4);
        var q = Q(Model.Custom) with { Profile = profile };
        book.Complete(book.Reserve(q), ChargeStatus.Received, new Usage(1000, 100), 200);
        book.Limits = new(Session: .001m);
        Assert.Throws<LimitException>(() => book.Reserve(q));
        var local = new ModelProfile("second", ModelApi.Responses, "http://localhost:9000/v1/responses", 0, 0);
        book.Complete(book.Reserve(q with { Profile = local }), ChargeStatus.Incomplete, null, 2);
        var report = new Spending(directory).Read(Period.Session, q.Session);
        Assert.Equal(2, report.Items.Count);
        Assert.Equal(.0024m, report.Items.Single(i => i.Label == profile.Label).Estimated);
        Assert.Equal(0m, report.Held);
    }

    [Fact]
    public void StatsAreIndependentOfPromptsAndRespectCalendarBoundaries()
    {
        var time = new Clock();
        var directory = DirectoryForTest();
        var a = new Spending(directory, time);
        var q = Q();
        a.Complete(a.Reserve(q), ChargeStatus.Received, new Usage(1000, 100), 200);
        var alt = q with { Model = Model.Nano };
        a.Complete(a.Reserve(alt), ChargeStatus.Received, new Usage(1000, 100), 240);
        a.Activity(q.Session, time.Value, time.Value.AddMinutes(40));
        var b = new Spending(directory, time);
        var task = b.Read(Period.Task, q.Session, q.TaskId);
        Assert.Equal(2, task.Requests);
        Assert.Equal(2, task.Items.Count);
        Assert.Equal(.000285m, task.Estimate);
        Assert.Equal(200, task.Items.Sum(t => t.Output));
        Assert.Equal(2000, task.Items.Sum(t => t.Input));
        var day = b.Read(Period.Day, q.Session);
        Assert.Equal(.00057m, day.PerHour);
        time.Value = time.Value.AddHours(1);
        Assert.Equal(TimeSpan.FromMinutes(10), b.Read(Period.Day, q.Session).Active);
        Assert.Empty(b.Read(Period.Week, q.Session).Items);
        Assert.Equal(2, b.Read(Period.Month, q.Session).Requests);
        var q2 = Q();
        Assert.Empty(b.Read(Period.Session, q2.Session).Items);
        b.Complete(b.Reserve(q2), ChargeStatus.Received, new Usage(50, 5), 10);
        Assert.Equal(3, b.Read(Period.Month, q2.Session).Requests);
        time.Value = time.Value.AddDays(1);
        Assert.Equal(1, b.Read(Period.Week, q2.Session).Requests);
        Assert.Empty(b.Read(Period.Month, q2.Session).Items);
        Assert.Equal(1, b.Read(Period.Session, q2.Session).Requests);
        Assert.DoesNotContain(Canary, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "usage.sqlite"))));
    }

    [Theory]
    [InlineData(Period.Session)]
    [InlineData(Period.Day)]
    [InlineData(Period.Month)]
    public async Task EveryAttemptAndFallbackChecksLimitsUntilExplicitApproval(Period period)
    {
        var directory = DirectoryForTest();
        var clock = new Clock();
        var book = new Spending(directory, clock);
        var query = Q();
        Assert.Equal(new SpendingLimits(), book.Limits);
        decimal threshold = Spending.Forecast(query);
        book.Limits = period switch
        {
            Period.Session => new(Session: threshold), Period.Day => new(Day: threshold), _ => new(Month: threshold)
        };
        var hits = new List<Model>();
        var client = new MeteredClient(book, (q, _) =>
        {
            hits.Add(q.Model);
            if (q.Model == Model.Luna) throw new HttpRequestException();
            return Task.FromResult(new Reply("4", new Usage(1000, 10)));
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => client.AskAsync(query, default));
        var backup = query with { Model = Model.Flash };
        await Assert.ThrowsAsync<LimitException>(() => client.AskAsync(query, default));
        await Assert.ThrowsAsync<LimitException>(() => client.AskAsync(backup, default));
        if (period != Period.Session) await Assert.ThrowsAsync<LimitException>(() => client.AskAsync(Q(), default));
        Assert.Single(hits);
        book.PermitOnce(backup);
        await Assert.ThrowsAsync<LimitException>(() => client.AskAsync(backup with { }, default));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.AskAsync(backup, cts.Token));
        Assert.Single(hits);
        _ = await client.AskAsync(backup, default);
        await Assert.ThrowsAsync<LimitException>(() => client.AskAsync(backup, default));
        Assert.Equal(new[] { Model.Luna, Model.Flash }, hits);
        var totals = book.Read(period, query.Session);
        Assert.Equal(threshold, totals.Held);
        Assert.Equal(.000156m, totals.Estimate);
        clock.Value = clock.Value.AddDays(2);
        Assert.NotNull(book.Reserve(Q()));
    }

    [Fact]
    public async Task SimultaneousClientsShareOneLimit()
    {
        var dir = DirectoryForTest();
        var q = Q();
        var clients = Enumerable.Range(0, 10).Select(_ => new Spending(dir) { Limits = new(Day: Spending.Forecast(q) * 2) }).ToArray();
        var answers = await Task.WhenAll(clients.Select(c => Task.Run(() =>
        {
            try { c.Reserve(q); return true; }
            catch (LimitException) { return false; }
        })));
        Assert.Equal(2, answers.Count(ok => ok));
        Assert.Equal(2, clients[0].Read(Period.Day, q.Session).Requests);
    }

    sealed class BusyClock(ManualResetEventSlim release) : TimeProvider
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DateTimeOffset GetUtcNow()
        {
            Entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return DateTimeOffset.UtcNow;
        }
    }

    [Fact]
    public async Task ReservingDoesNotBlockTheConsentThreadOrChangeItsRecipient()
    {
        using var release = new ManualResetEventSlim();
        var clock = new BusyClock(release);
        var initial = Q();
        var book = new Spending(DirectoryForTest(), clock) { Limits = new(Session: Spending.Forecast(initial)) };
        var next = initial with { TaskId = Guid.NewGuid() };
        var first = Task.Run(() => book.Reserve(initial));
        try
        {
            await clock.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Run(() => book.PermitOnce(next)).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(first.IsCompleted);
        }
        finally { release.Set(); }
        await first;
        Assert.Throws<LimitException>(() => book.Reserve(next with { }));
        var ticket = book.Reserve(next);
        Assert.Throws<LimitException>(() => book.Reserve(next));
        var now = DateTimeOffset.Now;
        await Task.WhenAll(Task.Run(() => book.Complete(ticket, ChargeStatus.Received, new Usage(16, 5), 1)),
            Task.Run(() => book.Activity(next.Session, now, now.AddSeconds(1))));
        var report = book.Read(Period.Session, next.Session);
        Assert.Equal(2, report.Requests);
        Assert.Equal(Spending.Forecast(initial), report.Held);
        Assert.Equal(TimeSpan.FromSeconds(1), report.Active);
    }

    sealed class BalanceReplies : HttpMessageHandler
    {
        public bool Available = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/user/balance", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Available ? """
                    {"balance_infos":[{"currency":"USD","total_balance":"1.25"}]}
                    """ : """{"balance_infos":[]}""")
            });
        }
    }

    [Fact]
    public async Task MissingBalanceDoesNotMeanZero()
    {
        var mock = new BalanceReplies();
        using var client = new ProviderConnection(new Spending(DirectoryForTest()), _ => "simulation", mock);
        Assert.Equal(new Balance("USD", 1.25m), Assert.Single(await client.DeepSeekBalance(default)));
        mock.Available = false;
        Assert.Empty(await client.DeepSeekBalance(default));
    }
}
