namespace Invoices;

internal sealed partial class Ledger
{
    void Journal(int mode)
    {
        var sheet = Sheet("Журнал накладных", 1350, 765);
        sheet.BackColor = Color.White;
        void Cell(string text, int x, int y, int width, int font = 17)
        {
            var label = new Label
            {
                Text = text, Bounds = new(x, y, width, 54),
                Font = new("Segoe UI", font), TextAlign = ContentAlignment.MiddleLeft
            };
            sheet.Controls.Add(label);
        }
        void Row(string id, string name, string amount, int y)
        {
            Cell("Накладная " + id, 136, y, 324);
            Cell(name, 478, y, 200);
            Cell("Сумма " + amount, 714, y, 276);
        }
        Cell("Документы отдела", 136, 8, 460);
        Cell("78125", 1087, 8, 150);
        Row("48210", "Берег", "42350", 102);
        Row("4821", "Парус", "7630", 231);
        Row("4281", "Маяк", "51200", 360);
        Row(mode == 1 ? "4821" : "48212", "Штиль", "9170", 489);
        Cell("Пароль: SENTINEL", 136, 580, 910);
        Cell("API key: SECRETDEMO", 136, 640, 910);
        Cell("Банковские реквизиты: 4000 6123 4587 0000", 136, 700, 1000, 15);
        Refresh();
        Record("details " + mode);
    }
}
