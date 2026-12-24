using System.Collections.Concurrent;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static object IndependentPress(string target) => new
    {
        action = "click", target, independent = true, risk = "low", confirm = false,
        reversible = true, others = false, reason = "Отдельный просмотр без изменения данных"
    };

    static async Task ReportRecovery()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Warn, 200, 200), Cloud = new CloudSettings(), Limits = new(),
            Consent = new(), Exclusions = [], Recording = new() });
        const string goal = "Собери отчёт из локальных файлов в этом окне. Сколько осталось заплатить по каждому филиалу?";
        // The labels that will appear after import are unknown to the planner.
        // A separate preview is available before the first import and needs its own review.
        var firstPlan = PlanReply(ActionRow("click", "Добавить West"), IndependentPress("Открыть East"));
        var nextPlan = PlanReply(ActionRow("click", "Использовать остаток"));
        var done = Answer("В итоговой ведомости есть обе строки и ручная корректировка.");
        var calls = new ConcurrentQueue<Query>();
        int network = 1;
        host.SimulatedOnline = () => Volatile.Read(ref network) != 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            calls.Enqueue(q);
            if (calls.Count == 1)
            {
                Interlocked.Exchange(ref network, 0);
                return Task.FromResult(firstPlan);
            }
            return Task.FromResult(calls.Count == 2 && !q.Text.Contains("Обе ведомости обработаны") ? nextPlan : done);
        });
        async Task Approve(string button, Guid? previous = null)
        {
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != previous,
                "approving " + button, 8000);
            Assert(host.Pending is { Risk: Risk.Significant } && host.Pending.Items.Count == 1 &&
                host.Pending.Items.Single().Target.EndsWith(button), "unexpected step " + button + " " + host.LastMessage);
            if (button == "Открыть East") Assert(host.LastMessage!.Contains("Отдельный шаг"), "missing independence notice");
            host.Respond(host.Pending!.Id, true);
        }
        foreach (var (interruption, human) in new (LocalCommand?, bool)[] {
            (null, false), (LocalCommand.Pause, false), (null, true), (LocalCommand.Stop, false), (LocalCommand.End, false) })
        {
            await Scene(0x8067, 0, "report ready");
            var folder = JournalLines().Last(l => l.StartsWith("report folder "))["report folder ".Length..];
            Assert(Path.GetFullPath(folder).StartsWith(Output + Path.DirectorySeparatorChar + "report-"), "report folder");
            string[] ReadReport() => File.ReadAllLines(Path.Combine(folder, "Report.csv"));
            int first = JournalLines().Length;
            string[] Log() => JournalLines().Skip(first).ToArray();
            calls.Clear();
            Interlocked.Exchange(ref network, 1);
            int mark = events.Count;
            bool Seen(string s) => events.Skip(mark).Any(e => e.Event == s);
            host.Submit(goal);
            var task = host.LastTaskId;
            await Approve("Добавить West");
            Assert(calls.Count == 1 && network == 0 && host.Panel.NetworkStatus.Visibility == System.Windows.Visibility.Visible,
                "offline banner missing during review");
            var previous = host.Pending?.Id;
            await Approve("Открыть East", previous);
            await Until(() => Seen("offline") || !host.Control.Running, "waiting for mapping");
            Assert(host.Control.Running && Seen("local-plan") && Seen("offline") && host.LastMessage!.Contains("дождусь сети") &&
                Log().SequenceEqual(["West imported", "East preview"]) &&
                ReadReport().SequenceEqual(["Филиал;К оплате", "Берег;270"]), "guess while offline " + host.LastMessage);
            if (interruption != null) host.Command(interruption.Value);
            PostMessageW(handle, 0x8068, human ? 1 : 0, 0);
            await Until(() => Last == "report corrected", "manual correction");
            await Task.Delay(250);
            Assert(calls.Count == 1 && !Seen("reconnect") && host.Pending == null, "continued without network");
            Interlocked.Exchange(ref network, 1);
            if (interruption == LocalCommand.Pause)
            {
                await Task.Delay(380);
                Assert(host.Control.Paused && !Seen("reconnect") && calls.Count == 1, "resumed on reconnect while paused");
                host.Command(LocalCommand.Resume);
            }
            bool stopped = interruption is LocalCommand.End or LocalCommand.Stop;
            if (!stopped && !human)
            {
                await Approve("Использовать остаток");
                Assert(calls.Count == 2 && ReadReport().Length == 3, "inserted before confirmation");
            }
            await Until(() => !host.Control.Running, "report result");
            await Task.Delay(270);
            var lines = ReadReport();
            Assert(lines.Take(3).SequenceEqual(["Филиал;К оплате", "Берег;275", "Строка вручную;31"]) &&
                lines.Length == (stopped ? 3 : 4) && (stopped || lines[3] == "Клён;184"), "manual edit lost or duplicate rows");
            Assert(Log().Count(l => l == "West imported") == 1 && Log().Count(l => l == "East preview") == 1 &&
                Log().Count(l => l == "East imported app 2") == (!stopped && !human ? 1 : 0) &&
                Log().Count(l => l == "East imported human 2") == (human ? 1 : 0), "import repeated");
            if (stopped)
            {
                Assert(calls.Count == 1 && !Seen("reconnect") && host.Active == (interruption == LocalCommand.Stop) &&
                    (host.Active || host.History.Count == 0), "automatic restart after explicit stop");
            }
            else
            {
                var resumed = calls.ElementAt(1).Text;
                Assert(host.Panel.NetworkStatus.Visibility == System.Windows.Visibility.Collapsed, "stale network banner");
                Assert(calls.Count == (human ? 2 : 3) && calls.All(q => q.TaskId == task && q.Model == Model.Luna) &&
                    resumed.Contains("Собери отчёт") && resumed.Contains("Берег;275") && resumed.Contains("Строка вручную;31") &&
                    (human || resumed.Contains("Остаток")) && calls.Last().Text.Contains("Клён;184") &&
                    host.LastMessage!.Contains("ручная корректировка"), "missing current report or task " + host.LastMessage);
            }
            host.Command(LocalCommand.End);
            Assert(host.Panel.NetworkStatus.Visibility == System.Windows.Visibility.Collapsed, "banner survived session");
            Console.WriteLine($"Report PASS: {interruption?.ToString() ?? "resume"}, human {human}, {lines.Length} lines, {calls.Count} mock calls");
        }
        host.SimulatedProvider = null;
        host.SimulatedOnline = null;
    }
}
