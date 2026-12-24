namespace Invoices;

// A separate application reads the CSV files and writes the actual report.
// It has no provider, assistant processes or network connections.
internal sealed partial class Ledger
{
    Action<bool>? editReport;

    void ReportData()
    {
        if (log == null) return;
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log))!,
            "report-" + Guid.NewGuid().ToString("N"))).FullName;
        var a = Path.Combine(folder, "West.csv");
        var b = Path.Combine(folder, "East.csv");
        var result = Path.Combine(folder, "Report.csv");
        File.WriteAllText(a, "Филиал;К оплате\nБерег;270\n");
        File.WriteAllText(b, "Филиал;Начислено;Остаток\nКлён;510;184\n");
        File.WriteAllText(result, "Филиал;К оплате\n");
        var page = Sheet("Объединение ведомостей", 920, 545);
        page.Font = new("Segoe UI", 13);
        var status = new Label { Text = "Выбраны West.csv и East.csv", Bounds = new(25, 32, 860, 64) };
        var first = new Button { Text = "Добавить West", Bounds = new(25, 110, 290, 55) };
        var second = new Button { Text = "Открыть East", Bounds = new(340, 110, 280, 55) };
        var report = new TextBox { AccessibleName = "Отчёт", Multiline = true,
            Text = File.ReadAllText(result).ReplaceLineEndings(), Bounds = new(25, 184, 850, 155) };
        var due = new Button { Text = "Использовать остаток", Bounds = new(25, 375, 370, 55), Visible = false };
        var gross = new Button { Text = "Использовать начислено", Bounds = new(437, 375, 390, 55), Visible = false };
        report.TextChanged += (_, _) => File.WriteAllText(result, report.Text);
        first.Click += (_, _) =>
        {
            report.AppendText(File.ReadAllLines(a)[1] + Environment.NewLine);
            status.Text = "West.csv добавлен. Следующая ведомость East.csv.";
            Record("West imported");
        };
        second.Click += (_, _) =>
        {
            var names = File.ReadAllLines(b)[0].Split(';');
            status.Text = $"East.csv. Столбца «К оплате» нет. Выберите «{names[1]}» или «{names[2]}».";
            due.Visible = gross.Visible = true;
            Record("East preview");
        };
        void Import(int column, string who)
        {
            var values = File.ReadAllLines(b)[1].Split(';');
            report.AppendText(values[0] + ";" + values[column] + Environment.NewLine);
            status.Text = "East.csv добавлен. Обе ведомости обработаны.";
            due.Visible = gross.Visible = false;
            Record($"East imported {who} {column}");
        }
        due.Click += (_, _) => Import(2, "app");
        gross.Click += (_, _) => Import(1, "app");
        editReport = finish =>
        {
            report.Text = report.Text.Replace("Берег;270", "Берег;275");
            report.AppendText("Строка вручную;31" + Environment.NewLine);
            if (finish) Import(2, "human");
            Record("report corrected");
        };
        page.Controls.AddRange([first, second, status, report, due, gross]);
        Record("report folder " + folder);
        Record("report ready");
    }
}
