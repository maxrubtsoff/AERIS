using System.Text.RegularExpressions;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static object ReadingRow(string metric, string value = "", bool complete = true, bool confirm = false) => new
    {
        action = "status", target = metric, value, complete, confirm, risk = "low",
        reversible = true, others = false, reason = "Только показания системы"
    };

    static async Task SystemReadings()
    {
        Assert(ComputerStatus.ProcessorLoad(90, 92, 8) == 10 && ComputerStatus.ProcessorLoad(10, 10, 0) == 0 &&
            ComputerStatus.ProcessorLoad(0, 0, 5) == 100 && ComputerStatus.ProcessorLoad(0, 0, 0) == null &&
            ComputerStatus.ProcessorLoad(18, 8, 2) == null && ComputerStatus.ProcessorLoad(1, ulong.MaxValue, 1) == null,
            "CPU idle accounting");
        Assert(ComputerStatus.PowerReading(1, 128, 255)!.Contains("Батареи нет") &&
            ComputerStatus.PowerReading(1, 255, 255)!.Contains("Заряд батареи неизвестен") &&
            ComputerStatus.PowerReading(255, 255, 255) == null &&
            ComputerStatus.PowerReading(1, 8, 72)!.Contains("72%, идёт зарядка") &&
            !ComputerStatus.PowerReading(0, 255, 0)!.Contains("зарядка"), "unavailable battery");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await ComputerStatus.Measure(new(SystemMetric.Cpu), host.Screen, cancelled.Token);
            throw new InvalidOperationException("uncancellable measurement");
        }
        catch (OperationCanceledException) { }

        var settings = host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new(),
            Transfer = new(Transfer.Automatic, 110, 0) };
        host.Configure(settings);
        host.Activate();
        var cursor = Native.Cursor();
        var entries = JournalLines().Length;
        int cases = 0;
        async Task<string> Run(string goal, Reply reply, bool offered = true, bool measure = true)
        {
            int mark = events.Count;
            using var provider = new ScriptedPlanner(prompt =>
            {
                Assert(prompt.Available.Split(' ').Contains("status") == offered && prompt.Screen.Length == 0,
                    "system read needs no screen");
                return reply;
            });
            host.Submit(goal);
            await Until(() => !host.Control.Running || host.Pending != null, "system reading");
            provider.Verify(1);
            cases++;
            Assert(host.Pending == null && events.Skip(mark).Count(e => e.Event == "system-read") == (measure ? 1 : 0) &&
                !events.Skip(mark).Any(e => e.Event is "inspect-controls" or "dispatch" or "placement" or "device-write"),
                "unexpected system dispatch " + goal);
            return host.LastMessage ?? "";
        }
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            var result = await Run("Какое разрешение и масштаб у рабочего монитора?", PlanReply(ReadingRow("display")));
            Assert(result.Contains($"{screen.Bounds.Width}×{screen.Bounds.Height}") &&
                result.Contains($"{screen.Scale:P0}"), "different display");
        }
        host.Switch(Display.All()[0]);
        var onBattery = await Run("Проверь заряд без просмотра экрана", PlanReply(ReadingRow("battery")));
        Assert(onBattery.Contains("питани", StringComparison.OrdinalIgnoreCase), "anonymous power");
        var summary = await Run("Как поживают заряд, память и процессор?", PlanReply(
            ReadingRow("battery", complete: false), ReadingRow("memory", complete: false), ReadingRow("cpu")));
        var lines = summary.Split('\n');
        Assert(lines.Length == 3 && lines[0].Contains("питани", StringComparison.OrdinalIgnoreCase), "power");
        Assert(lines[1].StartsWith("Оперативная память") && lines[1].EndsWith("ГиБ.") &&
            Regex.IsMatch(lines[2], @"Загрузка процессора за \d+ мс — (?:100|\d{1,2})%\."), "RAM/CPU");
        string root = Path.GetPathRoot(Environment.SystemDirectory)!;
        string letter = root[..1];
        var space = await Run("Хватит ли места в системе?", PlanReply(ReadingRow("storage")));
        double total = new DriveInfo(root).TotalSize / 1073741824d;
        Assert(space.Contains($"Системный диск {letter}") && space.Contains($"{total:F2} ГиБ."), "system drive");
        space = await Run($"Сколько ещё можно записать на {letter}:?", PlanReply(ReadingRow("storage", letter.ToLowerInvariant())));
        Assert(space.StartsWith($"Диск {letter}") && space.Contains($"{total:F2} ГиБ."), "explicit drive");
        string other = letter == "D" ? "E" : "D";
        await Run($"Сколько места на {letter}:?", PlanReply(ReadingRow("storage", other)), measure: false);
        await Run($"Сколько места на {other}?", PlanReply(ReadingRow("storage")), measure: false);
        await Run("Сколько осталось?", PlanReply(ReadingRow("storage", @"\\host\share")), measure: false);
        await Run("Что с питанием?", PlanReply(ReadingRow("battery", confirm: true)), measure: false);
        await Run("Сколько свободно?", PlanReply(ReadingRow("memory", complete: false), ActionRow("click", "ОК")), measure: false);
        await Run("Только по памяти напомни, что мы обсуждали", PlanReply(ReadingRow("memory")), false, false);
        host.Configure(settings with { Tools = [Tool.Automation] });
        await Run("Много ли свободной памяти?", PlanReply(ReadingRow("memory")), false, false);
        host.Configure(settings);
        using (var provider = new ScriptedPlanner(_ => PlanReply(ReadingRow("cpu"))))
        {
            int mark = events.Count;
            host.Submit("Насколько занят процессор?");
            await Until(() => events.Skip(mark).Any(e => e.Event == "system-read"), "start cpu");
            host.Command(LocalCommand.Stop);
            string? stopped = host.LastMessage;
            await Task.Delay(350);
            Assert(!host.Control.Running && host.LastMessage == stopped, "late sample after stop");
            provider.Verify(1);
            cases++;
        }
        using (var provider = new ScriptedPlanner(_ => PlanReply(ReadingRow("memory", complete: false)), prompt =>
        {
            Assert(prompt.LastResult.StartsWith("Оперативная память") && prompt.Screen.Length == 0, "metrics feedback");
            return Answer("Измерение получено.");
        }))
        {
            int mark = events.Count;
            host.Submit("Прочитай доступную память и поясни показание");
            await Until(() => !host.Control.Running, "measurement and follow-up");
            provider.Verify(2);
            cases++;
            Assert(host.LastMessage == "Измерение получено." && !events.Skip(mark).Any(e => e.Event == "inspect-controls"),
                "model round trip unexpectedly inspected controls");
        }
        Assert(cursor == Native.Cursor() && entries == JournalLines().Length, "monitoring changed the window");
        host.Command(LocalCommand.End);
        Console.WriteLine($"System readings PASS: {cases} cases, display, power, storage, memory, CPU, denial, stop");
    }
}
