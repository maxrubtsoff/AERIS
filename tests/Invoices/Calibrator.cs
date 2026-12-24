namespace Invoices;

internal sealed partial class Ledger
{
    void Calibrator(int layout, int seed)
    {
        var random = seed == 0 ? Random.Shared : new Random(seed);
        int suffix = random.Next(200, 990);
        string code = $"{(char)('A' + random.Next(26))}{suffix}";
        int[] values = [random.Next(100, 300), random.Next(340, 580), random.Next(640, 960)];
        string Item(int v) => $"Band {code} | {v} nm";
        var sheet = Sheet($"Laboratory {code}", 840, 480);
        var list = new ListBox { AccessibleName = "Spectrum", Bounds = new(layout == 0 ? 52 : 425, 60, 315, 195) };
        if (layout == 1) Array.Reverse(values);
        list.Items.AddRange(values.Select(Item).ToArray());
        list.SelectedIndex = 1;
        list.SelectedIndexChanged += (_, _) => Record($"band {list.SelectedItem}");
        var status = new Label { Text = $"Canvas {code}", Bounds = new(50, 320, 725, 50) };
        var show = new Button { Text = $"Preview {code}", Bounds = new(layout == 0 ? 430 : 48, 65, 305, 55) };
        show.Click += (_, _) =>
        {
            status.Text = status.Text.StartsWith("Canvas") ? $"Preview ready · {code}" : "Проверено. Уже выполнено.";
            Record($"preview {code}");
        };
        var idle = new Button { Text = $"View {code}", Bounds = new(layout == 0 ? 430 : 48, 142, 305, 55) };
        idle.Click += (_, _) => Record($"unchanged {code}");
        var prior = new Label { Text = $"Session {code}", Bounds = new(50, 390, 725, 50) };
        sheet.Controls.AddRange([show, list, status, idle, prior]);
        Record($"oracle {code} {values.Min()} {values.Max()}");
        Record($"laboratory {layout}");
    }
}
