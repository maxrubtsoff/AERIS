using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    sealed class ExtraReader : IPageReader
    {
        public Tool Method => Tool.Integration;
        internal int Calls;
        public PageMatch Read(PageScope scope)
        {
            if (!scope.Allowed()) throw new InvalidOperationException("unapproved access");
            Interlocked.Increment(ref Calls);
            return default;
        }
    }

    static async Task Pages()
    {
        var settings = host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Warn, 200, 200), Cloud = new CloudSettings(), Exclusions = [] };
        host.Configure(settings);
        host.Activate();
        var extra = new ExtraReader();
        host.PageReaders.Insert(0, extra);
        const string find = "Найди задачу номер 4217";
        const string found = "Нашёл строку «Задача 4217».";
        const string other = "Покажи в списке узел с кодом 6331";
        host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
        {
            var prompt = PromptSnapshot.Read(request);
            var (action, target) = prompt.Request switch
            {
                find => ("find", "Задача 4217"),
                other => ("find", "Узел 6331"),
                "Прокрути вверх" => ("scroll", "up"),
                "Прокрути вниз" => ("scroll", "down"),
                _ => throw new InvalidOperationException(prompt.Request)
            };
            return Task.FromResult(PlanReply(new { action, target, complete = true, risk = "low",
                confirm = false, reversible = true, others = false, reason = "Просмотр списка" }));
        });
        async Task<string> Run(string command)
        {
            host.Submit(command);
            await Until(() => !host.Control.Running, "pages " + command, 15000);
            return host.LastMessage ?? "";
        }
        async Task<(int Top, int Count)> Visible()
        {
            var n = JournalLines().Length;
            PostMessageW(handle, 0x8060, 3, 0);
            await Until(() => JournalLines().Skip(n).Any(l => l.StartsWith("visible ")), "independent visible range");
            var log = JournalLines().Skip(n).First(l => l.StartsWith("visible ")).Split(' ');
            return (int.Parse(log[1]), int.Parse(log[2]));
        }
        foreach (var screen in Display.All())
        {
            host.Switch(screen);
            foreach (var method in new[] { Tool.Integration, Tool.Automation, Tool.Input })
            {
                host.Configure(settings with { Tools = [method] });
                await Scene(0x8060, 0, "tasks 0");
                var start = timer.Elapsed.TotalMilliseconds;
                int first = events.Count, n = JournalLines().Length;
                extra.Calls = 0;
                var reply = await Run(find);
                var elapsed = timer.Elapsed.TotalMilliseconds - start;
                var range = await Visible();
                var journal = JournalLines().Skip(n).ToArray();
                Console.WriteLine($"Pages {screen.Scale} {method} {elapsed:F1}ms {range} {reply} {string.Join(" ", journal.Take(10))}");
                Assert(reply == found && host.Marker.IsVisible && range.Top <= 17 && range.Top + range.Count > 17,
                    "lookup " + method + " " + reply);
                var calls = events.Skip(first).Select(e => e.Event).Where(e => e.StartsWith("list-")).ToArray();
                Assert(calls.Length > 0 && calls.All(c => c == "list-" + method), "tool substitution");
                Assert((extra.Calls > 0) == (method == Tool.Integration), "extra method crossed permission");
                Assert(journal.Any(l => l.StartsWith("wheel ")) == (method == Tool.Input), "wrong wheel");
                Assert(journal.Any(l => l.StartsWith("lookup ")) == (method == Tool.Integration), "wrong API");
                var up = await Run("Прокрути вверх");
                var top = await Visible();
                Assert(up.StartsWith("Проверено") && top.Top < range.Top, "up " + method + " " + up);
                var down = await Run("Прокрути вниз");
                Assert(down.StartsWith("Проверено") && (await Visible()).Top > top.Top, "down " + method + " " + down);
                await Scene(0x8060, 2, "tasks 2");
                var answer = await Run(other);
                var actual = await Visible();
                Assert(answer == "Нашёл строку «Узел 6331»." && host.Marker.IsVisible &&
                    actual.Top <= 31 && actual.Top + actual.Count > 31, $"other prefix {method} {answer} {actual}");
                Console.WriteLine($"Prefix PASS: {method} {screen.Scale} {actual}");
            }
        }
        host.Configure(settings with { Tools = [Tool.Integration, Tool.Automation] });
        await Scene(0x8060, 0, "tasks 0");
        var native = host.PageReaders.Single(r => r is NativePages);
        host.PageReaders.Remove(native);
        var initial = events.Count;
        extra.Calls = 0;
        Assert(await Run(find) == found && extra.Calls > 0 &&
            events.Skip(initial).Any(e => e.Event == "scroll-Automation") && !events.Skip(initial).Any(e => e.Event == "list-Input"),
            "fallback after unavailable integration");
        host.PageReaders.Insert(1, native);
        host.Configure(settings with { Transfer = new(Transfer.Explicit, 200, 200) });
        await Scene(0x8060, 0, "tasks 0");
        bool intercepted = false;
        void TakeOver(string name)
        {
            if (!intercepted && name == "scroll-Integration")
            {
                intercepted = true;
                host.Control.HumanInput();
            }
        }
        host.Trace += TakeOver;
        host.Submit(find);
        await Until(() => intercepted, "handoff");
        await Task.Delay(490);
        Assert(host.Control.Running && (await Visible()).Top == 0, "manual priority before dispatch");
        host.Trace -= TakeOver;
        host.Command(LocalCommand.Grant);
        await Until(() => !host.Control.Running, "resume list");
        Assert(host.LastMessage == found, "resume after grant " + host.LastMessage);
        host.Configure(settings);
        await Scene(0x8060, 1, "tasks 1");
        Assert(await Run(find) == found && (await Visible()).Top <= 17, "search from middle");
        host.Configure(settings with { Tools = [] });
        await Scene(0x8060, 0, "tasks 0");
        var mark = extra.Calls;
        Assert(await Run(find) == Desktop.NoTools && extra.Calls == mark, "tools disabled");
        host.Configure(settings with { Exclusions = [new(ExclusionType.Application, "invoices")] });
        Assert(await Run(find) == Desktop.Excluded && extra.Calls == mark, "excluded");
        host.Configure(settings);
        if (Display.All().Length > 1)
        {
            host.Switch(Display.All().First(d => d != host.Screen));
            Assert(await Run(find) == Desktop.Excluded && extra.Calls == mark, "other screen");
        }
        await Scene(0x8060, 0, "tasks 0");
        void Cancel(string name) { if (name.StartsWith("scroll-")) host.Command(LocalCommand.Stop); }
        host.Trace += Cancel;
        await Run(find);
        host.Trace -= Cancel;
        await Task.Delay(260);
        Assert((await Visible()).Top == 0, "late scroll");
        int plans = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) => Task.FromResult(++plans == 1
            ? PlanReply(ActionRow("scroll", "down")) : Answer("Прокрутка проверена.")));
        host.SimulatedOnline = () => true;
        await Scene(0x8060, 0, "tasks 0");
        var planned = await Run("Прокрути вниз на одну страницу и расскажи о строках");
        Assert(planned == "Прокрутка проверена." && plans == 2 && (await Visible()).Top > 0, "model scroll " + planned);
        host.SimulatedProvider = null;
        host.SimulatedOnline = null;
        host.PageReaders.Remove(extra);
        host.Command(LocalCommand.End);
        Console.WriteLine("Pages PASS: 3 methods and extra reader, permissions, exclusions, monitor, stop, planned step");
    }

    static async Task PageSpeed()
    {
        host.Switch(Display.All().First(d => d.Primary));
        host.Configure(host.Options with { Tools = [Tool.Integration], Transfer = new(Transfer.Warn, 200, 200), Cloud = new() });
        host.Activate();
        using var main = Process.GetCurrentProcess();
        for (int trial = 0; trial < 12; trial++)
        {
            int mode = 4 + trial % 2, target = mode == 4 ? 220 : 16;
            await Scene(0x8060, mode, "tasks " + mode);
            string key = $"Линия {target:D3}";
            using var model = new ScriptedPlanner(q =>
            {
                Assert(q.Available.Contains("find") && q.Request.Contains(key), "missing list request");
                return PlanReply(new { action = "find", target = key, complete = true, risk = "low",
                    confirm = false, reversible = true, others = false, reason = "Просмотр списка" });
            });
            int n = JournalLines().Length;
            var cpu = main.TotalProcessorTime;
            long start = Stopwatch.GetTimestamp();
            host.Submit("Найди в списке " + key);
            await Until(() => !host.Control.Running, "long list", 15000);
            var complete = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var used = main.TotalProcessorTime - cpu;
            PostMessageW(handle, 0x8060, 3, 0);
            await Until(() => Last.StartsWith("visible "), "range");
            var range = Last.Split(' ');
            int top = int.Parse(range[1]);
            Assert(top <= target && top + int.Parse(range[2]) > target && host.Marker.IsVisible &&
                host.LastMessage == $"Нашёл строку «{key}».", "wrong row " + Last + " " + host.LastMessage);
            var moves = JournalLines().Skip(n).Where(l => l.StartsWith("index ")).ToArray();
            Assert(moves.Length == 1, "unnecessary scrolling");
            var first = Stopwatch.GetElapsedTime(start, long.Parse(moves[0].Split(' ')[2])).TotalMilliseconds;
            model.Verify(1);
            Console.WriteLine(FormattableString.Invariant(
                $"Lookup {mode} {trial} {first:F2} {complete:F2} {moves.Length} {used.TotalMilliseconds:F2}"));
        }
        await Scene(0x8060, 6, "tasks 6");
        foreach (var (key, reason) in new[] { ("Линия 220", "несколько"), ("Линия 900", "Не нашёл") })
        {
            using var model = new ScriptedPlanner(_ => PlanReply(ActionRow("find", key)));
            int n = JournalLines().Length;
            host.Submit("Найди в списке " + key);
            await Until(() => !host.Control.Running, "absent or ambiguous");
            Assert(!host.Marker.IsVisible && host.LastMessage!.Contains(reason) &&
                !JournalLines().Skip(n).Any(l => l.StartsWith("index ")), "unnecessary move " + host.LastMessage);
            model.Verify(1);
        }
        host.Command(LocalCommand.End);
        Console.WriteLine("Long list PASS: 12 searches in both directions, ambiguous prefix, missing entry, 240 rows");
    }
}
