using Aeris.Core;
using Aeris.Windows;

namespace Aeris.Vision;

// Quote and highlight the same group of cells that was shown to the planner.
// Sorting by geometry also works for OCR and for controls returned out of reading order.
internal sealed record ScreenRow(string Text, string Description, Box Bounds, bool IsStatus = false)
{
    internal static ScreenRow[] Arrange(IEnumerable<Caption> labels)
    {
        // Buttons, menus and other controls often align with unrelated data cells
        // (for example a scrollbar). Never use them as evidence for a cell value.
        static bool Cell(Caption c) =>
            c.Kind is "" or "Text" or "HeaderItem" or "ListItem" or "DataItem" or "Custom" or "Hyperlink";
        var visible = labels.Where(c => c.Bounds.Height > 0 && c.Text.Length > 0 && !c.Text.Contains(Privacy.Hidden)).ToArray();
        var ordered = visible.Where(Cell).OrderBy(c => c.Bounds.Center.Y).ToArray();
        var rows = new List<ScreenRow>();
        foreach (var control in visible.Where(c => !Cell(c)))
            rows.Add(new(control.Text, $"{control.Kind} {control.Text}", control.Bounds, control.Kind == "StatusBar"));
        for (int first = 0; first < ordered.Length;)
        {
            var anchor = ordered[first].Bounds;
            int next = first + 1;
            while (next < ordered.Length)
            {
                var cell = ordered[next].Bounds;
                if (cell.Center.Y - anchor.Center.Y >= Math.Max(5, Math.Min(anchor.Height, cell.Height) / 2)) break;
                next++;
            }
            var cells = ordered[first..next].OrderBy(c => c.Bounds.Left).ToArray();
            var bounds = new Box(cells.Min(c => c.Bounds.Left), cells.Min(c => c.Bounds.Top),
                cells.Max(c => c.Bounds.Right), cells.Max(c => c.Bounds.Bottom));
            var text = string.Join(" | ", cells.Select(c => c.Text));
            var description = string.Join(" | ", cells.Select(c => c.Kind.Length == 0 ? c.Text : $"{c.Kind} {c.Text}"));
            rows.Add(new(text, description, bounds, cells is [{ Kind: "Text" }]));
            first = next;
        }
        return [.. rows.OrderBy(r => r.Bounds.Top).ThenBy(r => r.Bounds.Left)];
    }
}
