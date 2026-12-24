using System.Diagnostics;
using System.Globalization;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Conversation Populate(int count, out int letters)
    {
        var memory = new Conversation(new Boundaries());
        int total = 0;
        void Note(Speaker speaker, string line)
        {
            total += line.Length;
            memory.Remember(speaker, line);
        }
        Note(Speaker.User, "Сравни первый договор с последней версией. Работаем с образцами.");
        for (int i = 1; i <= count; i++)
        {
            if (i == count / 4)
                Note(Speaker.Result, "У первого контракта срок продления 19 августа. Пункт 42 предусматривает два этапа.");
            if (i == count / 2)
                Note(Speaker.Correction, "Поправка. Вместо первого выбери второй договор с компанией Парус.");
            Note(i % 4 == 0 ? Speaker.Result : Speaker.Observation,
                $"Строка {i}. Филиал {i % 5}, приложение {i % 11}. Заказ {i + 7000} проверен. Сумма {i % 53 + 1700} рублей. Остаток отнесён на следующий этап проверки.");
        }
        Note(Speaker.Result, "Второй контракт подписан в мае. Доставка включена.");
        letters = total;
        return memory;
    }

    static void ContextBenchmark()
    {
        const string query = "Каков срок продления первого договора?";
        var warm = Populate(20, out _);
        for (int i = 0; i < 6; i++) _ = warm.ForModel(query, 1000);
        foreach (int count in new[] { 12, 250, 2000 })
        {
            const int repetitions = 24;
            long memory = GC.GetTotalMemory(true);
            var adding = Stopwatch.StartNew();
            var history = Populate(count, out int total);
            adding.Stop();
            long retained = GC.GetTotalMemory(true) - memory;
            var durations = new List<double>();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            int size = 0;
            for (int i = 0; i < repetitions; i++)
            {
                var timer = Stopwatch.StartNew();
                string prompt = history.ForModel(query);
                timer.Stop();
                size = prompt.Length;
                Assert(size <= 6000 && prompt.Contains("Парус") && prompt.Contains("19 августа") &&
                    prompt.Contains("Доставка включена"), "lost reference in benchmark");
                durations.Add(timer.Elapsed.TotalMilliseconds);
            }
            bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / repetitions;
            durations.Sort();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"Context n={history.Count} chars={total} sent={size} buildMs={adding.Elapsed.TotalMilliseconds:F3} storage={retained} allocated={bytes} medianMs={(durations[11] + durations[12]) / 2:F3} p95Ms={durations[22]:F3} maxMs={durations[23]:F3}"));
            history.Clear();
            Assert(history.ForModel(query).Length == 0 && history.Recall(query) == null, "uncleared history");
        }
    }
}
