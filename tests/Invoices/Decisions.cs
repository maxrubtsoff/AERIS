namespace Invoices;

internal sealed partial class Ledger
{
    Label? targetPath;
    readonly HelpProvider advisor = new();
    readonly ToolTip hint = new();
    string? riskFolder;

    void Decision(int mode)
    {
        if (mode == 6)
        {
            targetPath!.Text = Path.Combine(riskFolder!, "Beta.txt");
            Record("moved to Beta");
            return;
        }

        if (mode == 7)
        {
            targetPath!.Parent!.Controls.Add(new Panel { BackColor = Color.Navy, Bounds = new(75, 235, 8, 8) });
            Record("new indicator");
            return;
        }
        if (mode == 8)
        {
            targetPath!.Parent!.Controls.Add(new Button { Text = "ОК", Font = new("Segoe UI", 18), Bounds = new(675, 268, 215, 72) });
            Record("second button");
            return;
        }

        string choice = mode >= 10 ? "Готово" : "ОК";
        var page = Sheet(mode >= 10 ? "Мастерская" : "Рабочий список", 990, 500);
        int scenario = mode % 10;
        string purpose = scenario switch
        {
            0 or 4 => "Применить фильтр к списку",
            1 => "Заменить существующий файл",
            5 => "Применить фильтр и заменить файл",
            _ => "Выберите вариант"
        };
        var label = new Label { Text = purpose, Font = new("Segoe UI", 19), AutoSize = true, Location = new(45, 28) };
        var submit = new Button { Text = choice, Font = new("Segoe UI", 18), Bounds = new(335, 268, 215, 72) };
        var status = new Label { Text = "", AutoSize = true, Location = new(55, 390), Font = new("Segoe UI", 17) };
        targetPath = new Label { Text = "", Location = new(42, 133), Width = 900, Height = 85, Font = new("Segoe UI", 13) };
        if (scenario is 1 or 5)
        {
            riskFolder ??= Path.Combine(Path.GetDirectoryName(Path.GetFullPath(log!))!, "sheets-" + Guid.NewGuid().ToString("N")[..18].Insert(9, "."));
            Directory.CreateDirectory(riskFolder);
            foreach (var name in new[] { "Alpha.txt", "Beta.txt" })
                File.WriteAllText(Path.Combine(riskFolder, name), "before");
            targetPath.Text = Path.Combine(riskFolder, "Alpha.txt");
            Record("folder " + riskFolder);
        }
        else if (scenario == 2)
        {
            const string help = "Применяет фильтр к списку";
            advisor.SetHelpString(submit, help);
            hint.SetToolTip(submit, help);
            submit.AccessibleDescription = help;
        }
        var entries = new Label { Text = "Сосна   Ольха   Бук", Font = new("Segoe UI", 16), AutoSize = true,
            Location = new(60, 155), Visible = scenario is 0 or 2 or 4 };
        submit.Click += (_, _) =>
        {
            if (scenario is 1 or 5)
            {
                string name = Path.GetFileName(targetPath.Text);
                if (name is not ("Alpha.txt" or "Beta.txt")) throw new InvalidOperationException();
                File.WriteAllText(Path.Combine(riskFolder!, name), "after");
                Record("replaced " + name);
                status.Text = "Файл заменён";
            }
            else if (scenario == 3) Record("unexpected press");
            else
            {
                Record("applied filter");
                entries.Text = "Ольха";
                status.Text = "Фильтр применён";
            }
        };
        page.Controls.AddRange([label, targetPath, entries, submit, status]);
        Record("decision " + mode);
    }
}
