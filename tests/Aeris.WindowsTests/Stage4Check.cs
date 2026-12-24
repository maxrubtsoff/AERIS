using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Stage4UniversalCapabilitiesCheck()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with
        {
            Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Cloud = new(true, Model.Terra),
            Transfer = new(Transfer.Automatic, 150, 0)
        });
        host.Activate();

        // 1. Real window edit replacement + Ctrl+Z via AERIS
        await Scene(0x8054, 0, "editor First|Second|Third");
        await FocusFixture();
        await Task.Delay(200);
        int call = 0;
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            call++;
            var snap = PromptSnapshot.Read(q);
            if (call == 1)
            {
                var editLine = snap.Screen.Split('\n').First(l => l.Contains(" Edit #") || l.Contains(" Document #") || l.Contains(" Edit @") || l.Contains(" Document @"));
                var reference = editLine.Split(' ').First(w => w.StartsWith('#') || w.StartsWith('@'));
                return Task.FromResult(PlanReply(new
                {
                    action = "write", target = reference, value = "Обновлённый текст", expect = "", complete = true,
                    risk = "low", effect = "local", reason = "Замена текста"
                }));
            }
            if (call == 2)
            {
                // Verify SessionContext already carries the previous edit result on Turn 1 of the next utterance!
                Assert(snap.History.Contains("Обновлённый текст") || snap.History.Contains("Текст изменён"),
                    "SessionContext missing prior edit: " + snap.History);
                Assert(snap.Screen.Contains("Обновлённый текст"), "Safe Edit value not visible in Describe: " + snap.Screen);
                var editLine = snap.Screen.Split('\n').First(l => l.Contains(" Edit #") || l.Contains(" Document #") || l.Contains(" Edit @") || l.Contains(" Document @"));
                var reference = editLine.Split(' ').First(w => w.StartsWith('#') || w.StartsWith('@'));
                return Task.FromResult(PlanReply(new
                {
                    action = "click", target = reference, value = "", expect = "", complete = false,
                    risk = "low", effect = "local", reason = "Фокус в поле"
                }, new
                {
                    action = "key", target = "ctrl+z", value = "", expect = "visual", complete = true,
                    risk = "low", effect = "local", reason = "Отмена правки"
                }));
            }
            return Task.FromResult(Answer("Готово"));
        });

        host.Submit("Замени текст в поле на Обновлённый текст");
        await Until(() => !host.Control.Running, "stage4 write", 10000);
        Assert(host.LastMessage!.Contains("Текст изменён"), "stage4 write failed: " + host.LastMessage);

        host.Submit("Отмени последнюю правку");
        await Until(() => !host.Control.Running, "stage4 ctrl+z", 10000);
        Assert(host.LastMessage!.Contains("изменилось") || host.LastMessage.Contains("Проверено"),
            "stage4 ctrl+z failed: " + host.LastMessage);

        // 2. Human brief mouse motion during planning does not abort a routine step (R09)
        await Scene(0x8054, 0, "editor First|Second|Third");
        await FocusFixture();
        await Task.Delay(200);
        bool motionInjected = false;
        host.SimulatedProvider = new MeteredClient(host.Book, async (q, ct) =>
        {
            var snap = PromptSnapshot.Read(q);
            if (!motionInjected)
            {
                motionInjected = true;
                host.Control.HumanInput(true);
                await Task.Delay(180, ct);
            }
            var editLine = snap.Screen.Split('\n').First(l => l.Contains(" Edit #") || l.Contains(" Document #") || l.Contains(" Edit @") || l.Contains(" Document @"));
            var reference = editLine.Split(' ').First(w => w.StartsWith('#') || w.StartsWith('@'));
            return PlanReply(new
            {
                action = "write", target = reference, value = "После движения мыши", expect = "", complete = true,
                risk = "low", effect = "local", reason = "Замена после движения мыши"
            });
        });

        host.Submit("Впиши После движения мыши");
        await Until(() => !host.Control.Running, "stage4 motion recovery", 10000);
        Assert(host.LastMessage!.Contains("Текст изменён"), "motion recovery failed: " + host.LastMessage);

        // 3. On-the-fly correction revokes old tail and preserves SessionContext (R08)
        int revCalls = 0;
        var startedFirst = new TaskCompletionSource();
        host.SimulatedProvider = new MeteredClient(host.Book, async (q, ct) =>
        {
            int n = Interlocked.Increment(ref revCalls);
            var snap = PromptSnapshot.Read(q);
            if (n == 1)
            {
                startedFirst.TrySetResult();
                await Task.Delay(5000, ct); // interrupted by on-the-fly correction
            }
            Assert(snap.History.Contains("Нет, лучше"), "correction missing in SessionContext: " + snap.History);
            var editLine = snap.Screen.Split('\n').First(l => l.Contains(" Edit #") || l.Contains(" Document #") || l.Contains(" Edit @") || l.Contains(" Document @"));
            var reference = editLine.Split(' ').First(w => w.StartsWith('#') || w.StartsWith('@'));
            return PlanReply(new
            {
                action = "write", target = reference, value = "Итоговая поправка", expect = "", complete = true,
                risk = "low", effect = "local", reason = "Применение поправки"
            });
        });

        host.Submit("Напиши Черновик А");
        await startedFirst.Task.WaitAsync(TimeSpan.FromSeconds(5));
        host.Submit("Нет, лучше Итоговая поправка");
        await Until(() => !host.Control.Running, "stage4 correction", 10000);
        Assert(host.LastMessage!.Contains("Текст изменён"), "on-the-fly correction failed: " + host.LastMessage);

        // 4. Immediate local Stop latency (< 50 ms) (R10)
        var waitingStop = new TaskCompletionSource();
        host.SimulatedProvider = new MeteredClient(host.Book, async (_, ct) =>
        {
            waitingStop.TrySetResult();
            await Task.Delay(10000, ct);
            return Answer("Не должно выполниться");
        });
        host.Submit("Сделай длинную операцию");
        await waitingStop.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var sw = Stopwatch.StartNew();
        host.Command(LocalCommand.Stop);
        double stopMs = sw.Elapsed.TotalMilliseconds;
        Assert(!host.Control.Running && stopMs < 50, $"Stop too slow: {stopMs:F2} ms");
        Console.WriteLine($"Stage 4 PASS: edit+ctrl+z, motion recovery, on-the-fly correction, local Stop={stopMs:F2}ms");

        host.Command(LocalCommand.End);
        host.SimulatedProvider = null;
    }
}
