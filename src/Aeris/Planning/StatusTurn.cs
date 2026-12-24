using Aeris.Core;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        async Task<Report?> SystemStatus(IReadOnlyList<Step> steps, View view)
        {
            if (!desk.Unrestricted && !desk.Matches(view) ||
                !desk.Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
            if (!desk.Unrestricted && steps.Any(step => !progress.TryStart(step, "system")))
                return new(last + " Эти показатели уже проверены. Какие сведения нужны ещё?", true);

            var permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
            var ct = job.Cancellation;
            desk.Trace?.Invoke("system-read");
            // Disk queries can block. No polling continues after these readings.
            string?[] values;
            try
            {
                values = await Task.WhenAll(steps.Select(step =>
                    Task.Run(() => ComputerStatus.Measure(step.Query!, view.Screen, ct), ct)))
                    .WaitAsync(TimeSpan.FromSeconds(4), ct);
            }
            catch (TimeoutException) { return new("Windows не успела вернуть показания.", true); }
            if (!desk.Control.Valid(permit) || !desk.Matches(view) || !desk.Options.Tools.Contains(Tool.Integration))
                return new("Условия изменились. Запросите актуальные показания.", true);
            last = string.Join("\n", values.Select((reading, i) => reading ?? Unavailable(steps[i].Query!)));
            if (values.Any(value => value == null)) return new(last, true);
            if (steps[^1].Complete) return Report.Confirmed(last) with { Speak = true };
            verified += steps.Count;
            desk.History.Remember(Speaker.Result, last);
            return null;
        }

        static string Unavailable(SystemQuery query) => query.Metric switch
        {
            SystemMetric.Storage => "Не удалось проверить диск. Доступны только локальные несъёмные диски.",
            SystemMetric.Memory => "Windows не сообщила объём памяти.",
            SystemMetric.Battery => "Не удалось прочитать состояние питания.",
            SystemMetric.Cpu => "Недостаточно данных для оценки загрузки процессора.",
            _ => "Показания недоступны."
        };
    }
}
