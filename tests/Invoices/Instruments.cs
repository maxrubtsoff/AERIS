using System.Windows.Automation;
using System.Windows.Forms.Integration;
using Wpf = System.Windows.Controls;

namespace Invoices;

internal sealed partial class Ledger
{
    Action? changeScale;

    void Instruments(int layout, int seed)
    {
        var random = seed == 0 ? Random.Shared : new Random(seed);
        string code = $"{(char)('A' + random.Next(26))}{random.Next(100, 999)}";
        var sheet = Sheet($"Instrument {code}", 930, 500);
        int a = layout == 0 ? 50 : 490, b = 540 - a;
        changeScale = null;
        switch (layout)
        {
            case 2: MultiSelect(sheet, a, code); break;
            case 3: NativeControls(sheet, a, b, code); break;
            default: MixedControls(sheet, a, b, code); break;
        }
        Record("code " + code);
        Record($"instruments {layout}");
    }

    void MultiSelect(Panel sheet, int a, string code)
    {
        var list = new ListBox { AccessibleName = "Samples", Bounds = new(a, 35, 375, 210),
            SelectionMode = SelectionMode.MultiExtended };
        list.Items.AddRange([$"Blue {code}", $"Cyan {code}", $"Yellow {code}"]);
        list.SetSelected(0, true);
        list.SetSelected(1, true);
        sheet.Controls.Add(list);
        list.SelectedIndexChanged += (_, _) => Record($"selected {list.SelectedItems.Count}");
    }

    void NativeControls(Panel sheet, int a, int b, string code)
    {
        var knob = new TrackBar { AccessibleName = $"Marker {code}", Bounds = new(b, 70, 355, 60),
            Minimum = -30, Maximum = 50, Value = -10, TickFrequency = 10 };
        knob.ValueChanged += (_, _) => Record($"marker {knob.Value}");
        var book = new TabControl { Bounds = new(a, 287, 380, 160) };
        book.TabPages.Add($"Paper {code}");
        book.TabPages.Add($"Canvas {code}");
        book.SelectedIndexChanged += (_, _) => Record($"page {book.SelectedIndex}");
        sheet.Controls.AddRange([knob, book]);
    }

    void MixedControls(Panel sheet, int a, int b, string code)
    {
        var tree = new TreeView { AccessibleName = "Catalog", Bounds = new(a, 35, 375, 215), HideSelection = false };
        var root = tree.Nodes.Add($"Album {code}");
        root.Nodes.Add($"North {code}");
        root.Nodes.Add($"South {code}");
        tree.SelectedNode = root;
        tree.AfterExpand += (_, e) => Record("expand " + e.Node!.Text);
        tree.AfterCollapse += (_, e) => Record("collapse " + e.Node!.Text);
        tree.AfterSelect += (_, e) => Record("node " + e.Node!.Text);

        var slider = new Wpf.Slider { Minimum = -30, Maximum = 50, Value = -10, TickFrequency = 10,
            SmallChange = 1, LargeChange = 10, TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight };
        AutomationProperties.SetName(slider, $"Offset {code}");
        slider.ValueChanged += (_, _) => Record($"scale {slider.Value}");
        changeScale = () => slider.Value = slider.Value == -8 ? -6 : -8;
        var scale = new ElementHost { Bounds = new(b, 70, 355, 60), Child = slider };
        var fields = new TextBox { AccessibleName = $"Title {code}", Bounds = new(b, 170, 355, 40) };
        fields.GotFocus += (_, _) => Record("focus " + code);
        var modes = new Wpf.TabControl { FontSize = 17 };
        modes.Items.Add(new Wpf.TabItem { Header = $"Studio {code}" });
        modes.Items.Add(new Wpf.TabItem { Header = $"Stage {code}" });
        modes.SelectedIndex = 0;
        modes.SelectionChanged += (_, _) => Record($"tab {modes.SelectedIndex}");
        var tabs = new ElementHost { Bounds = new(a, 287, 380, 160), Child = modes };
        var group = new GroupBox { Text = $"Mode {code}", Bounds = new(b, 290, 350, 150) };
        var slow = new RadioButton { Text = $"Full {code}", Bounds = new(25, 30, 275, 46), Checked = true };
        var fast = new RadioButton { Text = $"Quick {code}", Bounds = new(25, 85, 275, 46) };
        fast.CheckedChanged += (_, _) => Record($"quick {fast.Checked}");
        group.Controls.AddRange([slow, fast]);
        sheet.Controls.AddRange([tree, scale, fields, tabs, group]);
    }
}
