using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task LateProvider()
    {
        host.Configure(host.Options with { Cloud = new CloudSettings { Fallbacks = [Model.Nano] } });
        var calls = new ConcurrentQueue<Model>();
        var lost = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            calls.Enqueue(request.Model);
            return calls.Count == 1 ? lost.Task : Task.FromResult(calls.Count == 2 ?
                PlanReply(ActionRow("on", "Фильтр", expect: "Маяк")) : Answer("Фильтр проверен."));
        });
        int first = JournalLines().Length;
        var clock = Stopwatch.StartNew();
        host.Submit("Измени отбор счетов и покажи долг на экране");
        await Until(() => calls.Count == 1, "late provider received");
        await Until(() => calls.Count > 1 || !host.Control.Running, "35 second production timeout", 48000);
        double delay = clock.Elapsed.TotalMilliseconds;
        await Until(() => !host.Control.Running, "fresh result");
        Assert(delay >= 34000 && calls.SequenceEqual([Model.Luna, Model.Nano, Model.Luna]) &&
            Last == "1 1 Маяк" && host.LastMessage == "Фильтр проверен.", "timeout path " + host.LastMessage);
        lost.SetResult(PlanReply(ActionRow("off", "Фильтр")));
        await Task.Delay(420);
        Assert(JournalLines().Skip(first).SequenceEqual(["1 1 Маяк"]) && !host.Control.Running &&
            host.LastMessage == "Фильтр проверен.", "late reply changed the window");
        var report = await host.StatementAsync(Period.Task);
        Assert(report.Requests == 3 && report.Held > 0 && report.Estimate == .0000734m,
            $"late accounting {report.Requests} {report.Estimate} {report.Held}");
        Console.WriteLine($"Late provider PASS: retry observed {delay:F2} ms from submit, once, primary restored");
        host.Command(LocalCommand.End);
        host.SimulatedProvider = null;
    }

    static async Task Routing()
    {
        await SetCards();
        var calls = new ConcurrentQueue<Query>();
        var switches = new List<Model>();
        var banners = new List<string>();
        const string goal = "Подготовь справку о задолженности по карточке на экране.";
        host.ProviderChanged += switches.Add;
        void Observe(string name)
        {
            if (name == "provider") banners.Add(host.Panel.ProviderStatus.Text);
        }
        host.Trace += Observe;
        host.SimulatedOnline = () => true;
        host.History.Remember(Speaker.User, "Справка для отдела в Мурманске. Пароль: TOOLLOCK");
        host.History.Remember(Speaker.Correction, "Поправка. Отдел в Калуге. БИК HistoryLock");
        foreach (var backups in new[] { new[] { Model.Flash, Model.Nano }, new[] { Model.Nano, Model.Flash } })
        foreach (int failures in new[] { 1, 2 })
        {
            calls.Clear();
            switches.Clear();
            banners.Clear();
            var models = new CloudSettings { Fallbacks = [..backups] };
            host.Configure(host.Options with { Cloud = models });
            host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
            {
                calls.Enqueue(q);
                if (calls.Count <= failures) throw new HttpRequestException();
                return Task.FromResult(calls.Count == failures + 1 ?
                    PlanReply(ActionRow("look", "24680")) : Answer("Справка для Калуги готова."));
            });
            var elapsed = Stopwatch.StartNew();
            host.Submit(goal);
            await Until(() => !host.Control.Running, "return to primary", 10000);
            var finished = elapsed.Elapsed.TotalMilliseconds;
            Model winner = backups[failures - 1];
            Assert(calls.Select(q => q.Model).SequenceEqual(models.Order.Select(m => m.Kind).Take(failures + 1).Append(Model.Luna)) &&
                switches.SequenceEqual([winner, Model.Luna]) && banners.Count == 2 && banners[0].Contains(winner.Id()) &&
                banners[1].Contains(Model.Luna.Id()) && host.Panel.ProviderStatus.IsVisible, "order or switch indication");
            Assert(calls.All(q => q.Structured && q.ResponseSchema.HasValue == (q.Model is Model.Luna or Model.Nano) &&
                (q.ResponseSchema == null || !q.ResponseSchema.Value.GetRawText().Contains("24680"))),
                "schema must follow each provider and contain no observed values");
            Assert(calls.All(q => q.Model != Model.Live && q.Text.Contains("Калуге") &&
                q.Text.Contains("Harbor Studio") && q.Text.Contains("24680") && CleanView(q.Text)) &&
                calls.Last().Image is { Length: > 0 } && CleanView(await RawOcr(calls.Last().Image!)), "fallback privacy");
            Console.WriteLine($"Route PASS: {string.Join(" -> ", calls.Select(q => q.Model))}, {finished:F2} ms");
        }
        var available = new CloudSettings { Fallbacks = [Model.Flash, Model.Nano] };
        host.Configure(host.Options with { Cloud = available });
        const string complete = "Доступ восстановлен, текущий экран учтён.";
        calls.Clear();
        int down = 1, probes = 0;
        host.SimulatedReachable = m =>
        {
            Assert(m != Model.Live, "probe forbidden model");
            probes++;
            return down != 2;
        };
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (Volatile.Read(ref down) != 0) throw new HttpRequestException();
            return Task.FromResult(Answer(complete));
        });
        int start = events.Count;
        int Offline() => events.Skip(start).Count(e => e.Event == "offline");
        host.Submit(goal);
        await Until(() => Offline() == 2 || !host.Control.Running, "all models failed");
        await Task.Delay(450);
        Assert(Offline() == 2 && host.Control.Running && calls.Count == 6 &&
            calls.Select(q => q.Model).SequenceEqual(available.Order.Concat(available.Order).Select(m => m.Kind)),
            "automatic paid loop");
        Volatile.Write(ref down, 2);
        int before = probes;
        await Until(() => probes >= before + 3, "free checks of allowed providers");
        host.Command(LocalCommand.Pause);
        Volatile.Write(ref down, 0);
        await Task.Delay(400);
        Assert(host.Control.Paused && calls.Count == 6, "paid retry during pause");
        host.Command(LocalCommand.Resume);
        await Until(() => !host.Control.Running, "provider came back");
        Assert(calls.Count == 7 && host.LastMessage == complete && calls.Last().Text.Contains("Калуге") &&
            calls.All(q => q.Model != Model.Live && CleanView(q.Text)), "lost context when all services failed");
        Console.WriteLine($"Route outage PASS: two failed rounds, {probes} probes, pause, automatic return");

        calls.Clear();
        int denied = 1;
        start = events.Count;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (Volatile.Read(ref denied) != 0) throw new FileNotFoundException();
            return Task.FromResult(Answer(complete));
        });
        host.Submit(goal);
        await Until(() => Offline() == 1, "invalid credentials");
        Volatile.Write(ref denied, 0);
        await Task.Delay(450);
        Assert(calls.Count == 3 && host.Control.Running, "automatic replay for missing keys");
        var button = host.Panel.Choices.Children.OfType<Button>().Single(b => b.Content.Equals("Проверить связь"));
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !host.Control.Running, "re-check");
        Assert(calls.Count == 4 && host.LastMessage == complete, "manual retry");
        calls.Clear();
        var local = new ModelProfile("local-a", ModelApi.ChatCompletions, "http://127.0.0.1:1234/v1/chat/completions", 0, 0);
        host.Configure(host.Options with { Cloud = new CloudSettings(Primary: new PlannerRef(Model.Custom, "A"))
        {
            Profiles = new() { ["A"] = local, ["B"] = local with { Id = "local-b" } },
            Fallbacks = [new PlannerRef(Model.Custom, "B")]
        } });
        host.SimulatedOnline = () => false;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (q.ModelId == "local-a") throw new HttpRequestException();
            return Task.FromResult(Answer(complete));
        });
        host.Submit(goal);
        await Until(() => !host.Control.Running, "local fallback offline");
        Assert(calls.Select(q => q.ModelId).SequenceEqual(["local-a", "local-b"]) &&
            calls.All(q => q.Structured && q.Image == null && q.ResponseSchema == null) &&
            host.LastMessage == complete, "local providers must share the same planner without Internet");
        host.SimulatedOnline = () => true;
        host.Configure(host.Options with { Cloud = available });
        host.Command(LocalCommand.End);
        Assert(host.Panel.ProviderStatus.Visibility == Visibility.Collapsed && host.Panel.ProviderStatus.Text == "",
            "provider indicator survived end");
        host.ProviderChanged -= switches.Add;
        host.Trace -= Observe;
        host.SimulatedReachable = null;
        await ClearCards();
        Console.WriteLine("Route permission PASS: no automatic retry after missing credentials, caller may retry");
    }
}
