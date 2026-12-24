namespace Invoices;

internal sealed partial class Ledger
{
    Action<int>? dialogSignal;

    void DialogScene(int mode)
    {
        var sheet = Sheet("Палитра", 650, 400);
        var status = new Label { Text = mode == 2 ? "Готов фрагмент 73" : "Нет фрагмента", AutoSize = true, Left = 25, Top = 30 };
        var open = new Button { Text = "Открыть палитру", Bounds = new(25, 82, 235, 52) };
        sheet.Controls.AddRange([status, open]);
        open.Click += (_, _) => BeginInvoke(() =>
        {
            Record("palette opened");
            var child = new Form
            {
                Text = "Параметры палитры", StartPosition = FormStartPosition.Manual,
                Bounds = new(Bounds.Left + 62, Bounds.Top + 48, 480, 300),
                ShowInTaskbar = false, MaximizeBox = false, MinimizeBox = false
            };
            var note = new Label { Text = "Область 73", AutoSize = true, Left = 27, Top = 28 };
            var choose = new Button { Text = "Показать образец", Bounds = new(27, 119, 236, 45) };
            var alternate = new CheckBox { Text = "Мягкий свет", AutoSize = true, Left = 27, Top = 75 };
            alternate.CheckedChanged += (_, _) => Record("palette light " + alternate.Checked);
            choose.Click += (_, _) =>
            {
                Record("palette selected");
                if (mode != 3) status.Text = "Готов фрагмент 73";
                child.Close();
            };
            child.Controls.AddRange([note, choose, alternate]);
            child.Shown += (_, _) => Record("palette shown");
            child.FormClosed += (_, _) => { dialogSignal = null; Record("palette closed"); };
            dialogSignal = action =>
            {
                if (action == 1) { child.Text = "Новые параметры"; Record("palette renamed"); }
                else if (action == 2) { Text = "Другая палитра"; Record("owner renamed"); }
                else child.Close();
            };
            if (mode == 1) child.Show(this);
            else { using (child) child.ShowDialog(this); }
        });
        Record("palette " + mode);
    }
}
