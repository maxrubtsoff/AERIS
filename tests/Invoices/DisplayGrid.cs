namespace Invoices;

internal sealed partial class Ledger
{
    Action? swapCells;

    // The accessible names, runtime IDs, object tree, title and buttons
    // are fixed. Only the relationship between the two columns changes.
    void DisplayGrid()
    {
        var sheet = Sheet("Каталог образцов", 760, 420);
        var first = new Label { Text = "Янтарь", Bounds = new(25, 30, 200, 36) };
        var second = new Label { Text = "Кварц", Bounds = new(25, 105, 200, 36) };
        var a = new Label { Text = "Код 713", Bounds = new(285, 30, 240, 36) };
        var b = new Label { Text = "Код 862", Bounds = new(285, 105, 240, 36) };
        var result = new Label { Bounds = new(25, 300, 600, 60) };
        Button Open(string number, Label code, int left)
        {
            var button = new Button { Text = "Открыть " + number, Bounds = new(left, 190, 245, 70) };
            button.Click += (_, _) =>
            {
                string sample = first.Top == code.Top ? first.Text : second.Text;
                Record($"sample {number} {sample}");
                result.Text = "Открыт образец " + sample;
            };
            return button;
        }

        sheet.Controls.AddRange([first, second, a, b, Open("713", a, 25), Open("862", b, 345), result]);
        swapCells = () =>
        {
            (a.Top, b.Top) = (b.Top, a.Top);
            Record("grid swapped");
        };
        Record("grid shown");
    }
}
