namespace Invoices;

internal sealed partial class Ledger
{
    Action<int>? fragmentControl;

    sealed class MonitoredEdit(Action<string> record) : TextBox
    {
        protected override void WndProc(ref Message message)
        {
            // One EM_REPLACESEL can raise EN_CHANGE twice (delete, insert).
            if (message.Msg == 0x00c2) record("EM_REPLACESEL");
            base.WndProc(ref message);
        }
    }

    void FragmentEditor(int mode)
    {
        const string part = "алый баркас";
        var sheet = Sheet("Дневник", 740, 410);
        var editor = new MonitoredEdit(Record)
        {
            Bounds = new(50, 50, 605, 280), Multiline = mode != 2, HideSelection = false,
            ReadOnly = mode == 1, UseSystemPasswordChar = mode == 2,
            AccessibleName = mode switch { 3 => "Пароль", 4 => "Имя файла", _ => "Мои заметки" },
            Text = mode == 2 ? part : "WESTBOUND " + part + "\r\nСтрока 🏖️\r\n" + part + " EASTBOUND" +
                (mode == 5 ? "\r\nСекретный ключ: LOCKVALUE" : "")
        };
        sheet.Controls.Add(editor);
        editor.TextChanged += (_, _) => Record("buffer " + editor.Text.ReplaceLineEndings("|"));
        fragmentControl = operation =>
        {
            if (operation == 9)
            {
                Record($"position {editor.SelectionStart} {editor.SelectionStart + editor.SelectionLength}");
                return;
            }
            if (operation == 3) editor.Text += " правка";
            if (operation == 4) Text = "Другой дневник";
            if (operation == 5) editor.ReadOnly = true;
            if (operation == 6) editor.Undo();
            if (operation == 8)
            {
                var button = new Button { Bounds = new(50, 337, 140, 32), Text = "Другой фокус" };
                sheet.Controls.Add(button);
                button.Focus();
            }
            else if (operation is not (4 or 6))
            {
                editor.Focus();
                int start = operation is 1 or 7 ? editor.Text.IndexOf(part, StringComparison.Ordinal)
                    : editor.Text.LastIndexOf(part, StringComparison.Ordinal);
                editor.Select(start, operation is 2 or 7 ? 0 : part.Length);
            }
            Record("selection " + operation);
        };
        Record("editor " + mode);
    }
}
