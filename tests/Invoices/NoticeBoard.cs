namespace Invoices;

internal sealed partial class Ledger
{
    Action<int>? advanceNotice;

    void NoticeBoard(int layout)
    {
        var panel = Sheet("Учебный журнал", 820, 450);
        int left = layout == 0 ? 50 : 460, right = 510 - left;
        var ready = new Label { Text = "Сводка 480", Bounds = new(left, 40, 300, 45) };
        var other = new Label { Text = "Сводка 48", Bounds = new(left, 100, 300, 45), Visible = false };
        var option = new CheckBox { Text = "Сверка", Bounds = new(left, 170, 300, 65) };
        var button = new Button { Text = "Открыть подробности", Bounds = new(left, 270, 300, 64), Enabled = false };
        var list = new ListBox { Bounds = new(right, 70, 300, 200) };
        list.Items.AddRange(["Справка", "Расписание"]);
        list.SelectedIndex = 0;
        list.SelectedIndexChanged += (_, _) => Record("notice select " + list.SelectedIndex);
        option.CheckedChanged += (_, _) => Record("notice flag " + option.Checked);
        button.Click += (_, _) => Record("notice pressed");
        panel.Controls.AddRange([ready, other, option, button, list]);
        advanceNotice = state =>
        {
            switch (state)
            {
                case 1: ready.Text = "Сводка 48"; break;
                case 2: button.Enabled = true; break;
                case 3: option.Checked = true; break;
                case 4: option.Checked = false; break;
                case 5: list.SelectedIndex = 1; break;
                case 6: ready.Text = "Сводка 48"; other.Visible = true; break;
                case 7: ready.Text = "Сводка 481"; break;
            }
            Refresh();
            Record($"notice change {state} {System.Diagnostics.Stopwatch.GetTimestamp()}");
        };
        Record("notice ready");
    }
}
