namespace Invoices;

internal sealed partial class Ledger
{
    readonly System.Windows.Forms.Timer animation = new() { Interval = 42 };
    Label? documentHeading, movingSheet, alert;
    int position, movingMode;
    bool started;

    void Activity(int mode)
    {
        if (mode == 0)
        {
            animation.Stop();
            if (!started)
            {
                started = true;
                animation.Tick += (_, _) =>
                {
                    if (movingSheet == null || movingSheet.IsDisposed) { animation.Stop(); return; }
                    position++;
                    if (movingMode == 2) movingSheet.Top = 162 + (position * 8) % 152;
                    else movingSheet.Left = 85 + (position * 8) % 295;
                };
            }
            var page = Sheet("Документы отдела", 1020, 620);
            Label TextAt(string line, int x, int y, int width, int height)
            {
                var label = new Label { Text = line, BackColor = Color.White, Font = new("Segoe UI", 18),
                    Bounds = new(x, y, width, height), TextAlign = ContentAlignment.MiddleCenter };
                page.Controls.Add(label);
                return label;
            }
            documentHeading = TextAt("Накладная 4821   Парус   Сумма 7630", 40, 35, 930, 91);
            movingSheet = TextAt("Отдел снабжения", 85, 162, 520, 95);
            alert = TextAt("", 70, 460, 855, 106);
            alert.BackColor = Color.LightCyan;
            alert.Visible = false;
        }
        else if (mode is 2 or 3)
        {
            movingMode = mode;
            position = 0;
            animation.Start();
        }
        else if (mode == 4) animation.Stop();
        else if (mode == 5) alert!.Visible = false;
        else if (mode == 6) documentHeading!.Text = "План отгрузки 8952";
        else if (mode == 7) documentHeading!.Text = "Накладная 4821   Парус   Сумма 7630";
        else if (mode is >= 10 and <= 19)
        {
            alert!.Text = "Уведомление   Получено " + (mode + 18) + " мест";
            alert.Visible = true;
        }
        else if (mode == 20) movingSheet!.Text = "Отдел доставки";
        Refresh();
        Record("activity " + mode);
    }
}
