namespace Invoices;

internal sealed partial class Ledger
{
    TextBox? typing, adjacent;

    void Keyboard(int mode)
    {
        if (mode == 3)
        {
            adjacent!.Focus();
            Record("moved");
            return;
        }
        var page = Sheet("Редактор • Черновик", 900, 390);
        page.Controls.Add(new Label { Text = "Заголовок", AutoSize = true, Location = new(70, 32), Font = new("Segoe UI", 18) });
        typing = new TextBox { Location = new(70, 96), Width = 730, Font = new("Segoe UI", 22),
            UseSystemPasswordChar = mode == 1, Text = mode == 2 ? "Existing" : "" };
        typing.TextChanged += (_, _) => Record("typed " + typing.Text);
        adjacent = new TextBox { Location = new(70, 225), Width = 730, Font = new("Segoe UI", 22) };
        adjacent.TextChanged += (_, _) => Record("wrong " + adjacent.Text);
        page.Controls.Add(typing);
        page.Controls.Add(adjacent);
        typing.Focus();
        typing.SelectionStart = 0;
        typing.SelectionLength = 0;
        Record("keyboard " + mode);
    }
}
