namespace Invoices;

internal sealed partial class Ledger
{
    void ShowList(int mode)
    {
        var page = Sheet(mode == 2 ? "Bitrix24 · Задачи" : "Почта · Входящие", 1040, 445);
        page.Font = new Font("Segoe UI", 11);
        var list = new ListView { View = View.Details, FullRowSelect = true, Bounds = new(22, 74, 986, 325) };
        string[] columns = mode == 2 ? ["Код", "Задача", "Исполнитель", "Статус"] :
            ["Код", "Дата", "Тема", "Сведения"];
        int[] widths = mode == 2 ? [115, 370, 245, 220] : [115, 205, 260, 370];
        for (int i = 0; i < columns.Length; i++) list.Columns.Add(columns[i], widths[i]);
        page.Controls.Add(list);
        void Row(params string[] values) => list.Items.Add(new ListViewItem(values));
        if (mode == 2)
        {
            page.Controls.Add(new Label { Text = "Мой профиль: Ольга", AutoSize = true, Location = new(22, 20) });
            Row("T28", "Принять партию", "Ольга", "В работе");
            Row("T01", "Ольга", "Ирина", "В работе");
            Row("T15", "Звонок", "Ольга", "Завершена");
            Row("T02", "Подготовить отчёт", "Ольга", "На проверке");
            Row("T18", "Договор", "Ольга", "К выполнению");
        }
        else
        {
            Row("M58", "20.12.2026 10:00", "Совещание", "Обсудить поставку");
            Row("M48", "19.12.2026 18:20", "Поставка", "Устарело · 3 места");
            Row("M41", "19.12.2026 10:00", "Поставка", "48 мест · склад 17");
            Row("M21", "18.12.2026 17:20", "Поставка", "26 мест · склад 3");
            if (mode == 1) Row("M47", "19.12.2026 10:00", "Поставка", "55 мест · склад 2");
        }
        list.SelectedIndexChanged += (_, _) => Record("list-selection");
        list.ItemActivate += (_, _) => Record("list-open");
        Record("list " + mode);
    }
}
