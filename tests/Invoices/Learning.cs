namespace Invoices;

internal sealed partial class Ledger
{
    CheckBox? practice;

    void Learning()
    {
        var page = Sheet("Галерея • Пробный просмотр", 830, 420);
        practice = new CheckBox { Text = "Фильтр", Location = new(70, 105), Width = 235, Height = 50 };
        var step = new Button { Text = "Следующий пример", Bounds = new(60, 220, 320, 66) };
        var note = new Label { Text = "Шаг 1", Bounds = new(410, 110, 310, 80) };
        step.Click += (_, _) => { note.Text = "Шаг 2"; Record("next lesson"); };
        practice.CheckedChanged += (_, _) => Record(practice.Checked ? "student on" : "student off");
        page.Controls.AddRange([practice, step, note]);
        Record("lesson ready");
    }
}
