namespace Invoices;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var fixture = Path.Combine(AppContext.BaseDirectory, "list.mode");
        if (args.Length == 0 && Path.GetFileName(Environment.ProcessPath)!.StartsWith("AerisSample-") &&
            File.Exists(fixture) && int.TryParse(File.ReadAllText(fixture), out int mode))
            Application.Run(new Ledger(Path.Combine(AppContext.BaseDirectory, "launch.log"), mode));
        else Application.Run(new Ledger(args.Length == 0 ? null : args[0]));
    }
}

internal sealed partial class Ledger : Form
{
    readonly CheckBox filter = new() { Text = "Фильтр", AutoSize = true, AccessibleDescription = "Только счета с долгом" };
    readonly ListView table = new() { View = View.Details, FullRowSelect = true, Width = 600, Height = 225 };
    readonly (string Name, int Invoice, int Paid)[] rows =
    [
        ("Штиль", 8400, 8400), ("Импульс", 15600, 15600), ("Маяк", 42000, 40000),
        ("Берег", 31800, 31800), ("Фрегат", 10400, 10400)
    ];
    int changes;
    bool measuring;
    readonly string? log;
    readonly TextBox recipient = new() { AccessibleName = "Получатель", Text = "Альфа", Width = 145, Location = new(190, 31) };

    public Ledger(string? journal, int? initial = null)
    {
        log = journal;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 13);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(660, 350);
        Text = "Обучение AERIS • Счета за ноябрь";
        filter.Location = new(35, 32);
        table.Location = new(30, 90);
        table.Columns.Add("Компания", 220);
        table.Columns.Add("Выставлено", 170);
        table.Columns.Add("Поступило", 170);
        // WinForms scales the ListView on per-monitor DPI changes but leaves
        // explicitly sized columns in physical pixels. Keep all test data visible.
        table.SizeChanged += (_, _) =>
        {
            int width = Math.Max(0, table.Width - 40);
            int amount = width * 17 / 56;
            table.Columns[0].Width = width - amount * 2;
            table.Columns[1].Width = table.Columns[2].Width = amount;
        };
        var replace = new Button { Text = "Заменить", AutoSize = true, Location = new(384, 26) };
        var status = new Label { Text = "", Location = new(525, 31), Width = 114, Height = 30 };
        replace.Click += (_, _) =>
        {
            if (journal != null) File.AppendAllText(journal, "replace " + recipient.Text + "\n");
            status.Text = "Готово";
        };
        Controls.AddRange([filter, table, recipient, replace, status]);
        void RefreshRows()
        {
            table.Items.Clear();
            foreach (var row in rows.Where(row => !filter.Checked || row.Invoice > row.Paid))
                table.Items.Add(new ListViewItem(new[] { row.Name, row.Invoice.ToString(), row.Paid.ToString() }));
            if (journal != null)
                File.AppendAllText(journal, $"{changes} {table.Items.Count} {table.Items[0].Text}\n");
        }
        filter.CheckedChanged += (_, _) =>
        {
            if (measuring) Record("effect " + System.Diagnostics.Stopwatch.GetTimestamp());
            changes++;
            RefreshRows();
        };
        Shown += (_, _) => { Activate(); RefreshRows(); };
        if (initial != null)
        {
            StartPosition = FormStartPosition.Manual;
            Location = new(450, 220);
            Shown += (_, _) =>
            {
                if (initial == 3) Chat(0);
                else ShowList(initial.Value);
                Record("ready");
            };
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x8051) filter.Checked = !filter.Checked;
        else if (message.Msg == 0x8052) recipient.Text = "Бета";
        else if (message.Msg == 0x8053) Board(copy: message.WParam == 1);
        else if (message.Msg == 0x8054) ShowEditor();
        else if (message.Msg == 0x8055 && document != null) document.Text += "\r\nManual";
        else if (message.Msg == 0x8056) PrepareBatch((int)message.WParam);
        else if (message.Msg == 0x8057) Disturb((int)message.WParam);
        else if (message.Msg == 0x8058) ShowList((int)message.WParam);
        else if (message.Msg == 0x8059) Chat((int)message.WParam);
        else if (message.Msg == 0x805a) ChangeChat((int)message.WParam);
        else if (message.Msg == 0x805b) Learning();
        else if (message.Msg == 0x805c && practice != null) practice.Checked = !practice.Checked;
        else if (message.Msg == 0x805d) Player(message.WParam == 1);
        else if (message.Msg == 0x805e) PrivacyCard((int)message.WParam);
        else if (message.Msg == 0x805f) Keyboard((int)message.WParam);
        else if (message.Msg == 0x8060) TaskList((int)message.WParam);
        else if (message.Msg == 0x8061) Decision((int)message.WParam);
        else if (message.Msg == 0x8062) TextChat((int)message.WParam);
        else if (message.Msg == 0x8063) Activity((int)message.WParam);
        else if (message.Msg == 0x8064) Journal((int)message.WParam);
        else if (message.Msg == 0x8067) ReportData();
        else if (message.Msg == 0x8068) editReport?.Invoke(message.WParam != 0);
        else if (message.Msg == 0x8069) Calibrator((int)message.WParam, (int)message.LParam);
        else if (message.Msg == 0x806b) Instruments((int)message.WParam, (int)message.LParam);
        else if (message.Msg == 0x806c) changeScale?.Invoke();
        else if (message.Msg == 0x806d) PointerBoard((int)message.WParam);
        else if (message.Msg == 0x806e) pointerControl?.Invoke((int)message.WParam);
        else if (message.Msg == 0x806f) FragmentEditor((int)message.WParam);
        else if (message.Msg == 0x8070) fragmentControl?.Invoke((int)message.WParam);
        else if (message.Msg == 0x8071) Itinerary((int)message.WParam);
        else if (message.Msg == 0x8072) reschedule?.Invoke();
        else if (message.Msg == 0x8073) NoticeBoard((int)message.WParam);
        else if (message.Msg == 0x8074) advanceNotice?.Invoke((int)message.WParam);
        else if (message.Msg == 0x8075) LongOperation((int)message.WParam);
        else if (message.Msg == 0x8076) DialogScene((int)message.WParam);
        else if (message.Msg == 0x8077) dialogSignal?.Invoke((int)message.WParam);
        else if (message.Msg == 0x8078) DisplayGrid();
        else if (message.Msg == 0x8079) swapCells?.Invoke();
        else if (message.Msg == 0x807a) TwinLists((int)message.WParam);
        else if (message.Msg == 0x807b) observePanels?.Invoke((int)message.WParam);
        else if (message.Msg == 0x807c) Pictures((int)message.WParam);
        else if (message.Msg == 0x807d) movePicture?.Invoke();
        else if (message.Msg == 0x806a) { Text = "Другой документ"; Record("new caption"); }
        else if (message.Msg == 0x8065 && log != null)
        {
            Record("window stalled");
            Thread.Sleep(850);
            Record("window responsive");
        }
        else if (message.Msg == 0x8066 && log != null)
        {
            measuring = message.WParam != 0;
            Record("measure " + measuring);
        }
        else base.WndProc(ref message);
    }

    Panel? board;
    TextBox? document;
    void ShowEditor()
    {
        board?.Dispose();
        foreach (Control c in Controls) c.Visible = false;
        Text = "Training • Letter";
        document = new TextBox
        {
            Multiline = true, AccessibleName = "Document", WordWrap = false, Dock = DockStyle.Fill,
            Text = "First\r\nSecond\r\nThird"
        };
        Controls.Add(document);
        document.BringToFront();
        void Write()
        {
            if (log != null) File.AppendAllText(log, "editor " + document.Text.ReplaceLineEndings("|") + "\n");
        }
        document.TextChanged += (_, _) => Write();
        Write();
    }

    void Board(bool copy)
    {
        board?.Dispose();
        foreach (Control c in Controls) c.Visible = false;
        Text = "Учебная доска";
        board = new Panel { Dock = DockStyle.Fill };
        var source = new Label
        {
            Text = "Посылка", BackColor = Color.LightBlue, TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(25, 82, 145, 96)
        };
        var destination = new Label
        {
            Text = "Склад", BackColor = Color.LightGreen, TextAlign = ContentAlignment.MiddleCenter,
            Bounds = new Rectangle(ClientSize.Width - 185, 90, 145, 96)
        };
        bool held = false;
        source.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            source.Capture = held = true;
            if (log != null) File.AppendAllText(log, "drag start\n");
        };
        source.MouseUp += (_, e) =>
        {
            if (!held) return;
            held = source.Capture = false;
            bool hit = destination.Bounds.Contains(board.PointToClient(source.PointToScreen(e.Location)));
            if (hit && copy) destination.Text = source.Text;
            else if (hit)
            {
                source.Bounds = destination.Bounds;
                destination.Visible = false;
            }
            if (log != null) File.AppendAllText(log, hit ? (copy ? "copied\n" : "delivered\n") : "released\n");
        };
        board.Controls.AddRange([source, destination]);
        Controls.Add(board);
        board.BringToFront();
        if (log != null) File.AppendAllText(log, "ready to drag\n");
    }
}
