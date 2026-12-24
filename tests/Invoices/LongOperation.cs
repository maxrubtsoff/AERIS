using System.Diagnostics;
using System.Windows.Forms;

namespace Invoices;

internal sealed partial class Ledger
{
    void LongOperation(int mode)
    {
        var panel = Sheet("Измерения", 760, 400);
        var button = new Button { Text = "Открыть диаграмму", Bounds = new(70, 32, 370, 64) };
        var result = new Label { Text = mode == 4 ? "Диаграмма готова" : "Исходные данные", Bounds = new(70, 126, 520, 50) };
        var bar = new ProgressBar { Visible = mode == 1, Value = mode == 2 ? 10 : 0, Bounds = new(70, 210, 510, 40) };
        var second = new ProgressBar { Visible = false, Bounds = new(70, 290, 510, 40) };
        panel.Controls.AddRange([button, result, bar, second]);
        var clock = new System.Windows.Forms.Timer { Interval = 240 };
        panel.Disposed += (_, _) => clock.Dispose();
        int tick = 0;
        clock.Tick += (_, _) =>
        {
            tick++;
            if (mode is 2 or 8)
            {
                if (mode == 8) bar.Value = 25;
                clock.Stop();
                return;
            }
            // In the slow series the meter moves every seven ticks.
            // Keep both plateaus observable beyond the 500 ms polling interval.
            int lastTick = mode == 9 ? 20 : 14;
            if (tick <= lastTick)
            {
                bar.Value = mode switch
                {
                    9 => tick / 7 * 33,
                    5 => tick * 7 % 21,
                    _ => tick * 7
                };
                if (mode == 3) second.Value = tick * 5;
                Record("running " + bar.Value);
                return;
            }
            clock.Stop();
            bar.Value = 100;
            if (mode != 6)
            {
                bar.Visible = second.Visible = false;
                result.Text = mode == 7 ? "Диаграмма недоступна" : "Диаграмма готова";
            }
            Refresh();
            Record($"finished {mode} {Stopwatch.GetTimestamp()}");
        };
        button.Click += (_, _) =>
        {
            Record("started " + Stopwatch.GetTimestamp());
            bar.Visible = true;
            second.Visible = mode == 3;
            clock.Start();
        };
        Record("long operation " + mode);
    }
}
