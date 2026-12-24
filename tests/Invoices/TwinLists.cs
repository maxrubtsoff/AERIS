using System.Runtime.InteropServices;

namespace Invoices;

internal sealed partial class Ledger
{
    Action<int>? observePanels;

    [StructLayout(LayoutKind.Sequential)]
    struct ScrollInfo
    {
        public uint Size, Mask;
        public int Minimum, Maximum;
        public uint Page;
        public int Position, Track;
    }

    [DllImport("user32")]
    static extern bool GetScrollInfo(nint window, int bar, ref ScrollInfo info);

    // Independent measurement in the application, using the system scrollbar
    // and list position rather than the automation provider's reported percent.
    static string Offset(ListBox list)
    {
        var info = new ScrollInfo { Size = (uint)Marshal.SizeOf<ScrollInfo>(), Mask = 7 };
        if (!GetScrollInfo(list.Handle, 0, ref info)) return "no-bar";
        int last = info.Maximum + 1 - (int)info.Page;
        return $"{list.TopIndex} {list.ClientSize.Height / list.ItemHeight} {info.Position} {last} {list.SelectedIndex}";
    }

    void TwinLists(int layout)
    {
        var sheet = Sheet("Каталоги", 900, 470);
        ListBox Make(string title, string prefix, int left)
        {
            var list = new ListBox
            {
                AccessibleName = title, Bounds = new(left, 50, 365, 345), HorizontalScrollbar = true,
                HorizontalExtent = 2500
            };
            for (int i = 0; i < 80; i++)
                list.Items.Add(i == 1 ? "Общая строка" : $"{prefix} {i:D3}");
            sheet.Controls.Add(list);
            return list;
        }
        var a = Make("Южный зал", "Аметист", layout == 0 ? 35 : 485);
        var b = Make("Северный зал", "Топаз", layout == 0 ? 485 : 35);
        observePanels = operation =>
        {
            if (operation == 1) b.TopIndex = 42;
            if (operation == 2) (a.AccessibleName, b.AccessibleName) = (b.AccessibleName, a.AccessibleName);
            Record($"panels {Offset(a)} {Offset(b)}");
        };
        Record("panels shown " + layout);
    }
}
