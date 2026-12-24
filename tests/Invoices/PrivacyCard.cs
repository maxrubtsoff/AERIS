namespace Invoices;

internal sealed partial class Ledger
{
    readonly List<Form> guards = [];

    void PrivacyCard(int mode)
    {
        if (mode == 0)
        {
            var page = Sheet("Долг • Password: TITLELOCK", 890, 505);
            page.Font = new Font("Segoe UI", 13);
            void LabelLine(string value, int y) => page.Controls.Add(
                new Label { Text = value, Location = new(25, y), Size = new(830, 49) });
            LabelLine("Harbor Studio     24680", 18);
            LabelLine("Пароль: PASSLOCK", 84);
            LabelLine("API key: KEYLOCK", 148);
            LabelLine("Банковские реквизиты: BANKLOCK", 212);
            var secret = new TextBox { AccessibleName = "Password", Text = "BOXLOCK", UseSystemPasswordChar = true,
                Location = new(25, 295), Width = 480 };
            var key = new TextBox { AccessibleName = "Токен", Text = "EDITLOCK", Location = new(25, 352), Width = 480 };
            var ok = new Button { Text = "Договор", AccessibleDescription = "Пароль: HELPLOCK",
                Bounds = new(540, 343, 186, 55) };
            page.Controls.AddRange([secret, key, ok]);
            // This edit is enumerated before its label, and its own accessibility name is neutral.
            var split = new TextBox { AccessibleName = "Значение поля", Text = "SPLITLOCK",
                Location = new(315, 408), Width = 245 };
            var caption = new Label { Text = "Секретный ключ", Bounds = new(25, 410, 260, 37) };
            page.Controls.AddRange([split, caption]);
            Record("card ready");
        }
        else if (mode == 3)
        {
            var page = Sheet("Field layout", 820, 405);
            page.Font = new Font("Segoe UI", 17);
            var plain = new Label { Text = "Reference 24680", Bounds = new(25, 28, 450, 62) };
            // Both value controls precede their captions. The captions remain legible
            // while their right edges are outside the client area.
            var value = new Label { Text = "63829", Bounds = new(145, 147, 153, 55) };
            var edit = new TextBox { AccessibleName = "Value", Text = "EDGEVALUE", Location = new(45, 271), Width = 235 };
            var first = new Label { Text = "Password", Bounds = new(331, 147, 550, 55) };
            var last = new Label { Text = "Secret key", Bounds = new(331, 271, 550, 55) };
            page.Controls.AddRange([plain, value, edit, first, last]);
            Record($"layout {value.Handle} {edit.Handle} {first.Handle} {last.Handle}");
            Record("edge labels");
        }
        else if (mode == 1)
        {
            foreach (var tag in new[] { "WindowGuard", "OtherDisplay" })
            {
                var form = new Form { Text = tag, Font = new Font("Segoe UI", 14),
                    StartPosition = FormStartPosition.Manual, ClientSize = new(490, 260) };
                form.Controls.Add(new Label { Text = $"{tag}\nHidden Invoice 98543",
                    Location = new(25, 20), Size = new(430, 115) });
                form.Controls.Add(new Label { Text = $"Password {tag}LOCK",
                    Location = new(25, 154), Size = new(430, 72) });
                guards.Add(form);
                form.Show();
                Record($"{tag} {form.Handle}");
            }
            Record("guards ready");
        }
        else
        {
            foreach (var form in guards) form.Close();
            guards.Clear();
            Record("guards closed");
        }
    }
}
