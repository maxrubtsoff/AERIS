using System.Text;

namespace Aeris.Core;

public sealed record WebCell(int X, int Y, int W, int H, string Text);

// Coordinates are relative to the visible web viewport, in CSS pixels. A table
// is reported only if its visible boxes actually cover every row and column.
public sealed record PageLayout(int Width, int Height, WebCell[] Items)
{
    public bool Safe()
    {
        if (Width is < 1 or > 16384 || Height is < 1 or > 16384 || Items is not { Length: > 0 and <= 180 })
            return false;
        int length = 0;
        foreach (var cell in Items)
        {
            if (cell == null || cell.W < 5 || cell.H < 5 || cell.W > Width || cell.H > Height ||
                cell.X < cell.W / 2 || cell.X > Width - cell.W / 2 ||
                cell.Y < cell.H / 2 || cell.Y > Height - cell.H / 2 ||
                cell.Text == null || cell.Text.Length > 500 || cell.Text.Any(char.IsControl) ||
                cell.Text.Contains(Privacy.Hidden) || Privacy.Clean(cell.Text) != cell.Text ||
                Privacy.SensitiveField(cell.Text)) return false;
            length += cell.Text.Length;
        }
        return length <= 6000;
    }

    static int[] Axis(IEnumerable<int> values)
    {
        var axis = new List<int>();
        foreach (var value in values.Order())
            if (axis.Count == 0 || value - axis[^1] > 3) axis.Add(value);
        return axis.ToArray();
    }

    static string? Table(List<WebCell> cells)
    {
        var x = Axis(cells.Select(i => i.X));
        var y = Axis(cells.Select(i => i.Y));
        if (x.Length < 2 || y.Length < 2 || x.Length * y.Length != cells.Count) return null;
        var values = new string[y.Length, x.Length];
        foreach (var cell in cells)
        {
            int row = Array.FindIndex(y, v => Math.Abs(v - cell.Y) <= 3);
            int column = Array.FindIndex(x, v => Math.Abs(v - cell.X) <= 3);
            if (values[row, column] != null) return null;
            values[row, column] = cell.Text.Length == 0 ? "∅" : cell.Text.Replace('|', '¦');
        }
        var result = new StringBuilder($"Сетка {y.Length}×{x.Length}, x={string.Join(',', x)}\n");
        for (int row = 0; row < y.Length; row++)
        {
            result.Append($"y={y[row]} |");
            for (int col = 0; col < x.Length; col++) result.Append(values[row, col]).Append('|');
            result.Append('\n');
        }
        return result.ToString();
    }

    public string Describe()
    {
        if (!Safe()) return "";
        var result = new StringBuilder($"Страница {Width}×{Height}. Центры x,y от верхнего левого угла. ∅ — пустая ячейка.\n");
        var groups = new List<List<WebCell>>();
        foreach (var cell in Items.OrderBy(c => c.Y).ThenBy(c => c.X))
        {
            var group = groups.FirstOrDefault(g => Math.Abs(g[0].W - cell.W) <= 2 && Math.Abs(g[0].H - cell.H) <= 2);
            if (group == null) groups.Add([cell]);
            else group.Add(cell);
        }

        var rest = new List<WebCell>();
        foreach (var group in groups)
            if (group.Count >= 4 && Table(group) is { } table) result.Append(table);
            else rest.AddRange(group);
        foreach (var c in rest.OrderBy(c => c.Y).ThenBy(c => c.X))
            result.Append($"{c.X},{c.Y} {c.W}×{c.H} {(c.Text.Length == 0 ? "∅" : c.Text)}\n");
        return result.ToString().TrimEnd();
    }
}
