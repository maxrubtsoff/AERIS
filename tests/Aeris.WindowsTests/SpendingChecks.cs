using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpendingChecks()
    {
        host.Switch(Display.All()[0]);
        var profile = new float[Speakers.Dimension];
        profile[41] = 1;
        var id = host.Voices.Save("Пример", [profile, profile, profile]);
        var settings = host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Cloud = new CloudSettings { Fallbacks = [Model.Nano, Model.Flash] }, Limits = new(), Consent = new(),
            Recording = new(), Exclusions = [] };
        host.Configure(settings);
        host.SimulatedOnline = () => true;
        host.SimulatedBalance = _ => Task.FromResult<IReadOnlyList<Balance>>([new("USD", 17.25m)]);
        Assert((await host.BalanceAsync()).Contains($"{17.25m} USD"), "visible balance");
        host.SimulatedBalance = _ => Task.FromResult<IReadOnlyList<Balance>>([]);
        Assert(await host.BalanceAsync() == "Баланс недоступен.", "fabricated zero");
        host.SimulatedBalance = _ => throw new HttpRequestException();
        Assert(await host.BalanceAsync() == "Баланс недоступен.", "error balance");
        host.SimulatedBalance = null;

        var calls = new ConcurrentQueue<Query>();
        const string goal = "Подготовь краткое описание текущего окна. Пример Кварц.";
        const string result = "Окно проверено.";
        var usage = new Usage(1000, 100);
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (calls.Count == 1) throw new HttpRequestException();
            return Task.FromResult((calls.Count == 2 ? PlanReply(ActionRow("look", "")) : Answer(result)) with { Usage = usage });
        });
        var dayBefore = await host.StatementAsync(Period.Day);
        await FocusFixture();
        host.Submit(goal);
        await Until(() => !host.Control.Running, "price and switching");
        Assert(host.LastMessage == result && calls.Select(q => q.Model).SequenceEqual([Model.Luna, Model.Nano, Model.Luna]),
            "unmetered task " + host.LastMessage);
        // Independently count both text parts and the schema on the unanswered request.
        var first = calls.First();
        using var wire = JsonDocument.Parse(((JsonAdapter)Adapters.For(first)).Encode(first));
        var schema = wire.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema");
        var rules = wire.RootElement.GetProperty("instructions").GetString()!;
        var data = wire.RootElement.GetProperty("input")[0].GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert(!rules.Contains("Кварц") && data.Contains("Кварц"), "rules mixed with working data");
        var bytes = Encoding.UTF8.GetByteCount(rules) + Encoding.UTF8.GetByteCount(data) +
            Encoding.UTF8.GetByteCount(schema.GetRawText());
        decimal held = decimal.Ceiling(((bytes + 1024) * .125m + 900m) * 1.21m) / 1000000m;
        foreach (var period in new[] { Period.Session, Period.Task })
        {
            var statement = await host.StatementAsync(period);
            Assert(statement.Requests == 3 && statement.Held == held && statement.Estimate == .000285m &&
                statement.Items.Single(i => i.Model == Model.Luna) == new Subtotal(Model.Luna, 2, 1000, 100, .00015m, held) &&
                statement.Items.Single(i => i.Model == Model.Nano) == new Subtotal(Model.Nano, 1, 1000, 100, .000135m, 0),
                "incorrect totals in " + period);
        }
        async Task Question(string words, long expected)
        {
            int mark = events.Count;
            var old = host.LastTaskId;
            host.OnSpeech(new("utterance", Text: words, Start: Environment.TickCount64, Embedding: profile, Final: true, Words: []));
            await Until(() => events.Skip(mark).Any(e => e.Event == "notification"), "spending notification");
            Assert(host.LastTaskId == old && calls.Count == 3 && host.LastMessage!.Contains("оценке") &&
                host.LastMessage.Contains("резерве") && host.LastMessage.Contains("Запросов — " + expected),
                "price voice " + host.LastMessage);
        }
        await Question("Сколько стоила последняя задача?", 3);
        await Question("Сколько потратили за день?", dayBefore.Requests + 3);
        Assert(Desktop.SpokenTotal(new([new(Model.Luna, 1, 0, 0, .0001m, .02m)], TimeSpan.Zero))
            .Contains("меньше одного цента. За запросы без полной статистики в резерве 2 цента"), "small amount");
        Assert(Desktop.SpokenTotal(new([new(Model.Nano, 1, 0, 0, 21.139m, 0)], TimeSpan.Zero))
            .Contains("21 доллар 14 центов"), "declension");
        host.Command(LocalCommand.End);
        host.Activate();
        var later = await host.StatementAsync(Period.Day);
        Assert((await host.StatementAsync(Period.Session)).Requests == 0 &&
            later.Requests == dayBefore.Requests + 3 && later.Held == dayBefore.Held + held &&
            later.Estimate == dayBefore.Estimate + .000285m && host.History.Count == 0, "account survived separately");
        Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(host.DataDirectory, "usage.sqlite")))
            .Contains("Кварц"), "stored task content");
        host.Command(LocalCommand.End);
        Console.WriteLine($"Spending PASS: 3 requests, 2000 input 200 output, estimate 0.000285, held {held}, balance and spoken questions");

        const string query = "Что такое синтетический пример?";
        calls.Clear();
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            return Task.FromResult(Answer("Контрольный пример.") with { Usage = usage });
        });
        host.Submit(query);
        await Until(() => !host.Control.Running, "probe estimate");
        var reserve = Spending.Forecast(calls.Single());
        Assert(calls.Single().Image == null && calls.Single().Model == Model.Luna, "initial forecast");
        host.Command(LocalCommand.End);
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (q.Model == Model.Luna) throw new HttpRequestException();
            return Task.FromResult(Answer("Запрос выполнен.") with { Usage = usage });
        });
        async Task<Review> Limit(Model model)
        {
            await Until(() => host.Pending != null || !host.Control.Running, "price gate");
            Assert(host.Pending is { Risk: Risk.Significant } consent && consent.Items.Single().Target.Contains(model.Id()) &&
                host.LastMessage!.Contains("сверх лимита"), "limit before " + model + " " + host.LastMessage);
            return host.Pending!;
        }
        foreach (var period in new[] { Period.Session, Period.Day, Period.Month })
        foreach (string outcome in new[] { "decline", "stop", "once" })
        {
            calls.Clear();
            host.Configure(settings);
            host.Activate();
            var before = await host.StatementAsync(period);
            var ceiling = before.Estimate + before.Held + reserve;
            var cap = period switch
            {
                Period.Session => new SpendingLimits(Session: ceiling),
                Period.Day => new SpendingLimits(Day: ceiling),
                _ => new SpendingLimits(Month: ceiling)
            };
            host.Configure(settings with { Limits = cap });
            host.Submit(query);
            var blocked = await Limit(Model.Nano);
            await Until(() => host.Panel.BudgetStatus.Visibility == Visibility.Visible, "threshold notice");
            Assert(calls.Count == 1 && calls.First().Model == Model.Luna && host.Panel.BudgetStatus.Text.Contains("лимит"),
                "unapproved fallback");
            if (outcome == "stop") host.Command(LocalCommand.Stop);
            else host.Respond(blocked.Id, outcome == "once");
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != blocked.Id, "gate");
            int expected = outcome == "once" ? 2 : 1;
            var after = await host.StatementAsync(period);
            Assert(host.Pending == null && !host.Control.Running && calls.Count == expected && calls.All(q => q.Model != Model.Flash)
                && after.Requests == before.Requests + expected && after.Held == before.Held + reserve &&
                after.Estimate == before.Estimate + (outcome == "once" ? .000135m : 0), "gate result " + host.LastMessage);
            host.Respond(blocked.Id, true);
            await Task.Delay(130);
            Assert(calls.Count == expected, "replayed old grant");
            host.Submit(query);
            var again = await Limit(Model.Luna);
            Assert(calls.Count == expected, "grant bypassed main");
            host.Respond(again.Id, false);
            await Until(() => !host.Control.Running, "refusal");
            host.Command(LocalCommand.End);
            Assert(host.Panel.BudgetStatus.Visibility == Visibility.Collapsed, "warning survived end");
            if (period != Period.Session)
            {
                host.Submit(query);
                var otherSession = await Limit(Model.Luna);
                Assert(calls.Count == expected, "reset period on end");
                host.Respond(otherSession.Id, false);
                await Until(() => !host.Control.Running, "new session decline");
                host.Command(LocalCommand.End);
            }
            Console.WriteLine($"Limit PASS: {period} {outcome}, {expected} mock requests, no unauthorized fallback");
        }
        host.Configure(settings with { Cloud = new CloudSettings(), Limits = new() });
        host.Voices.Delete(id);
        host.SimulatedProvider = null;
        host.SimulatedOnline = null;
    }
}
