namespace Invoices;

// The independent journal records real mouse events. No journal contents or
// screen coordinates are supplied to AERIS as part of the task.
internal sealed partial class Ledger
{
    Action<int>? pointerControl;

    void PointerBoard(int mode)
    {
        pointerControl?.Invoke(0);
        string code = $"{(char)('A' + Random.Shared.Next(26))}{Random.Shared.Next(100, 999)}";
        var sheet = Sheet($"Pointer {code}", 840, 440);
        int a = mode % 2 == 0 ? 45 : 455, b = 500 - a;
        var list = new ListBox { Bounds = new(a, 50, 340, 250), AccessibleName = "Swatches",
            SelectionMode = mode == 11 ? SelectionMode.MultiExtended : SelectionMode.One };
        var marker = new Label { Bounds = new(45, 332, 725, 74), Text = "Standby" };
        var tree = new TreeView { Bounds = new(b, 45, 310, 156), AccessibleName = "Shelves" };
        var root = tree.Nodes.Add("Shelf " + code);
        root.Nodes.Add("Leaf " + code);
        tree.AfterExpand += (_, _) => Record("opened tree " + root.Text);
        var button = new Button { Bounds = new(b, 240, 260, 56), Text = "Action " + code };
        button.Click += (_, _) => Record("unexpected button");
        string target = "Cobalt " + code;
        string other = "Saffron " + code;
        string[] labels = ["Amber " + code, mode == 2 ? target : other, target, "Violet " + code];
        if (mode % 2 != 0) Array.Reverse(labels);
        list.Items.AddRange(labels);
        list.SelectedIndex = 0;
        string RowAt(Point p)
        {
            int index = list.IndexFromPoint(p);
            return index < 0 ? "none" : list.Items[index]!.ToString()!;
        }

        Form? dialog = null;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Preview " + code, null, (_, _) => Record("unexpected menu choice"));
        menu.Items.Add("Rename " + code);
        menu.Opened += (_, _) => Record("opened menu " + code);
        menu.Closed += (_, _) => Record("closed menu " + code);
        sheet.Disposed += (_, _) => menu.Dispose();
        if (mode != 6) list.ContextMenuStrip = menu;
        // MouseHover belongs to the whole control. Track changes of the
        // physical row separately, even when the pointer never left the list.
        string? row = null;
        long entered = 0;
        list.MouseMove += (_, e) =>
        {
            string hit = RowAt(e.Location);
            if (hit == row) return;
            row = hit;
            entered = Environment.TickCount64;
        };
        list.MouseLeave += (_, _) => row = null;
        list.MouseHover += (_, _) => Record("hover " + RowAt(list.PointToClient(Cursor.Position)));
        list.MouseEnter += (_, _) =>
        {
            if (mode == 9) { list.Items[list.Items.IndexOf(target)] = "Cloud " + code; Record("replaced on hover"); }
        };
        list.MouseDown += (_, e) => Record($"down {e.Button} {RowAt(e.Location)}");
        list.MouseUp += (_, e) =>
        {
            Record($"up {e.Button} {RowAt(e.Location)}");
            if (e.Button != MouseButtons.Left) return;
            if (mode == 3 && list.Items.Contains(target))
            {
                list.Items[list.Items.IndexOf(target)] = "Cloud " + code;
                Record("replaced after first");
            }
            if (mode == 4 && dialog == null)
            {
                dialog = new Form { Text = "Interruption", StartPosition = FormStartPosition.CenterParent,
                    Width = 380, Height = 210 };
                dialog.MouseDown += (_, _) => Record("unexpected dialog");
                dialog.Show(this);
                dialog.Activate();
                Record("another foreground");
            }
        };
        list.MouseDoubleClick += (_, e) =>
        {
            string label = RowAt(e.Location);
            Record("double " + label);
            if (mode != 5) marker.Text = "Opened · " + (mode == 8 ? other : label);
        };
        pointerControl = command =>
        {
            if (command == 1) { list.Left += 30; Record("moved list"); }
            else if (command == 2)
            {
                string hit = RowAt(list.PointToClient(Cursor.Position));
                long elapsed = hit == row ? Environment.TickCount64 - entered : -1;
                Record($"dwell {hit} {elapsed}");
            }
            else
            {
                menu.Close();
                dialog?.Close();
                Record("dismiss");
            }
        };
        sheet.Controls.AddRange([list, tree, marker, button]);
        Record("code " + code);
        Record($"pointer {mode}");
    }
}
