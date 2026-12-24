namespace Invoices;

internal sealed partial class Ledger
{
    readonly Dictionary<int, CheckBox> docs = [];
    readonly List<TextBox> fields = [];

    Panel Sheet(string title, int width, int height)
    {
        board?.Dispose();
        foreach (Control c in Controls) c.Visible = false;
        Text = title;
        ClientSize = new(width, height);
        board = new Panel { Dock = DockStyle.Fill };
        Controls.Add(board);
        board.BringToFront();
        return board;
    }

    void Record(string line)
    {
        if (log != null) File.AppendAllText(log, line + "\n");
    }

    void PrepareBatch(int mode)
    {
        docs.Clear();
        fields.Clear();
        var page = Sheet("Обработка документов", 1180, 620);
        page.Font = new Font("Segoe UI", 10);
        if (mode == 0)
        {
            foreach (string name in new[] { "Alpha", "Beta", "Gamma" })
            {
                var field = new TextBox
                {
                    Text = "old", AccessibleName = name, ReadOnly = name == "Gamma",
                    Bounds = new(100, 65 + fields.Count * 95, 310, 50)
                };
                fields.Add(field);
                field.TextChanged += (_, _) => Record($"{name} {field.Text}");
                page.Controls.Add(field);
            }
        }
        else
        {
            for (int i = 1; i <= 47; i++) AddDocument(page, i, mode);
        }
        Record($"batch {mode}");
    }

    void AddDocument(Panel page, int i, int mode)
    {
        var flag = new CheckBox
        {
            Text = $"Провести D{i:00} • {i + 100}" + (i is 23 or 42 ? " • расхождение" : ""),
            Bounds = new(18 + (i - 1) / 16 * 382, 18 + (i - 1) % 16 * 36, 370, 34)
        };
        flag.CheckedChanged += (_, _) =>
        {
            Record($"post {i} {flag.Text}");
            if (i == 4 && mode == 3) docs[30].Text += " изменено";
        };
        docs.Add(i, flag);
        page.Controls.Add(flag);
    }

    void Disturb(int mode)
    {
        if (mode == 0) fields[1].Text = "manual";
        if (mode == 1)
        {
            AddDocument(board!, 48, 1);
            (docs[48].Location, docs[3].Location) = (docs[3].Location, docs[48].Location);
            docs[3].Text = "Провести D03 • 600";
        }
        if (mode == 2) docs[3].Enabled = false;
        Record("disturbed");
    }
}
