namespace Invoices;

internal sealed partial class Ledger
{
    TaskBox? tasks;

    sealed class TaskBox(Action<string> record) : ListBox
    {
        internal bool Watch;
        protected override void WndProc(ref Message message)
        {
            int id = message.Msg;
            base.WndProc(ref message);
            if (!Watch || id is not (0x115 or 0x20a or 0x197 or 0x18f)) return;
            var kind = id switch { 0x115 => "bar", 0x20a => "wheel", 0x18f => "lookup", _ => "index" };
            record(kind + " " + TopIndex + (id == 0x197 ? " " + System.Diagnostics.Stopwatch.GetTimestamp() : ""));
        }
    }

    void TaskList(int mode)
    {
        if (mode == 3)
        {
            Record($"visible {tasks!.TopIndex} {tasks.ClientSize.Height / tasks.ItemHeight}");
            return;
        }
        string title = mode switch { 2 => "Архив проб", >= 4 => "Линии", _ => "Задачи отдела" };
        var page = Sheet(title, 840, 620);
        tasks = new TaskBox(Record) { Font = new("Segoe UI", 18), Width = 735, Height = 493,
            Location = new(45, 70), AccessibleName = title };
        page.Controls.Add(tasks);
        if (mode >= 4)
        {
            for (int i = 0; i < 240; i++)
                tasks.Items.Add(mode == 6 && i == 16 ? "Линия 220" : $"Линия {i:D3}   Контроль");
        }
        else
        {
            for (int i = 0; i < 50; i++)
                tasks.Items.Add(mode == 2 ? $"Узел {(i == 5 ? 63310 : 6300 + i)}   Проверка состояния" :
                    $"Задача {(i == 2 ? 42170 : 4200 + i)}   Сверка документов");
        }
        tasks.TopIndex = mode switch { 1 => 29, 5 => 203, _ => 0 };
        tasks.Focus();
        tasks.Watch = true;
        Record("tasks " + mode);
    }
}
