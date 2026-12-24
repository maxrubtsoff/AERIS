using System.Diagnostics;
using System.Text.Json;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ContextTests()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Cloud = new(), Limits = new(), Recording = new(), Exclusions = [] });
        await Scene(0x8063, 0, "activity 0");
        var received = new List<string>();
        var speaker = new float[Speakers.Dimension];
        speaker[9] = 1;
        var id = host.Voices.Save("Пример", [speaker, speaker, speaker]);
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            using var json = JsonDocument.Parse(request.Text[(request.Text.LastIndexOf('\n') + 1)..]);
            string history = json.RootElement.GetProperty("history").GetString()!;
            if (received.Count < 2)
                Assert(json.RootElement.GetProperty("screen").GetString() == "", "irrelevant window in memory request");
            Assert(request.Image == null && !request.Text.Contains("SENTINEL") && !request.Text.Contains("EXCLUDED"),
                "unexpected source");
            received.Add(history);
            var result = !history.Contains("Вега") ? "Уточните, о каком соглашении идёт речь?" :
                history.Contains("19 августа") && history.Contains("Парус") ? "Продление 19 августа. Текущий договор — Парус." :
                "Учитываю данные.";
            return Task.FromResult(Answer(result));
        });
        async Task<string> Request(string text)
        {
            int before = received.Count;
            var clock = Stopwatch.StartNew();
            host.Submit(text);
            await Until(() => !host.Control.Running, "context decision");
            Assert(received.Count == before + 1, "wrong call count " + host.LastMessage);
            Console.WriteLine($"Context request {received.Count} chars={received[^1].Length} ms={clock.Elapsed.TotalMilliseconds:F2}");
            return received[^1];
        }
        async Task Idle(int duration)
        {
            var before = await host.StatementAsync(Period.Session);
            int n = received.Count;
            await Task.Delay(duration);
            var after = await host.StatementAsync(Period.Session);
            Assert(before.Estimate == after.Estimate && before.Requests == after.Requests && received.Count == n, "charged idle");
        }
        const string first = "Запомни обозначение Вега для этого сеанса.";
        const string second = "Какое обозначение выбрано?";
        Assert(await Request(first) == "User | " + first + "\n", "short entry");
        await Idle(610);
        string shortHistory = await Request(second);
        Assert(shortHistory == $"User | {first}\nAssistant | Учитываю данные.\nUser | {second}\n", "short history changed");

        var filler = string.Concat(Enumerable.Repeat("Сверены условия поставки. ", 132));
        var note = $"Первый договор 7228. {filler}Срок продления 19 августа. Пункт 42 предусматривает два этапа. " +
            $"{filler}Вега подтверждена.";
        await Request(note);
        var excluded = new Surface("shop", "7991");
        host.Protection.Ignore(new(ExclusionType.Window, excluded.Window));
        host.History.Remember(Speaker.Observation, "Срок продления первого договора EXCLUDED", excluded);
        host.History.Remember(Speaker.Observation, "Срок продления первого договора.\nПароль: SENTINEL");
        await Request("Нет, вместо первого теперь выбери второй договор с компанией Парус.");
        for (int i = 0; i < 215; i++)
            host.History.Remember(Speaker.Result, $"Выполнен этап {i} проверки образцов в ячейке {i + 1}.");
        host.History.Remember(Speaker.Result, "Проверка 215 окончена.");
        var plain = host.History.ForModel("Текущая ситуация");
        Assert(!plain.Contains("19 августа") && plain.Contains("Парус"), "detail was not separate from summary");
        await Idle(610);
        string related = await Request("Каков срок продления первого контракта 7228?");
        Assert(related.Length <= 6000 && related.Contains("19 августа") && related.Contains("Пункт 42") &&
            related.Contains("Correction | Нет") && related.Contains("Парус") && related.Contains("Проверка 215") &&
            host.LastMessage!.Contains("19 августа"), "no retrieval " + host.LastMessage);
        host.OnSpeech(new("utterance", Start: Environment.TickCount64, Embedding: speaker, Words: [], Final: true,
            Text: "Что я говорил про срок продления первого договора 7228?"));
        Assert(host.LastMessage!.Contains("19 августа") && received.Count == 5, "speaker quotation " + host.LastMessage);
        var bill = await host.StatementAsync(Period.Session);
        Assert(bill.Requests == 5 && bill.Estimate == 5 * (280 * .10m + 20 * .50m) / 1_000_000m, "simulated cost");
        host.Command(LocalCommand.End);
        Assert(host.History.Count == 0 && host.History.Recall("договор") == null, "end did not clear terms");
        await Task.Delay(100);
        host.Submit("Что я говорил про срок продления первого договора 7228?");
        Assert(host.LastMessage!.Contains("не нашёл") && received.Count == 5, "cross-session quotation");
        string other = await Request("Когда продлевался тот контракт?");
        Assert(!other.Contains("19 августа") && !other.Contains("Парус") && !other.Contains("Вега") &&
            host.LastMessage!.StartsWith("Уточните"), "old terms in new conversation");
        Assert((await host.StatementAsync(Period.Session)).Requests == 1, "session meter");
        host.Command(LocalCommand.End);
        host.Voices.Delete(id);
        host.SimulatedProvider = null;
        Console.WriteLine("Context PASS: exact short transcript, mid-turn retrieval, correction, user quote, idle, end and usage");
    }
}
