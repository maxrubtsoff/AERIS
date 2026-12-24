namespace Aeris.Core;

// The model sees only the permitted crop. Its coordinates can never address
// the desktop, a different monitor, or an arbitrary window handle.
public sealed class ScreenPath
{
    readonly Pixel[] points;
    public int? Color { get; }
    public MouseOperation? Button { get; }

    readonly bool uniform;
    ScreenPath(Pixel[] points, int? color, bool uniform, MouseOperation? button = null) =>
        (this.points, Color, this.uniform, Button) = (points, color, uniform, button);

    public static ScreenPath? Parse(ActionKind action, string target, string value, PathCoordinates? coordinates = null, bool lenient = false)
    {
        if (action is not (ActionKind.Tap or ActionKind.Highlight or ActionKind.Wheel or ActionKind.Stroke or ActionKind.Drag)) return null;
        if (lenient && action == ActionKind.Wheel) target = target.Trim().ToLowerInvariant();
        if (action == ActionKind.Wheel && target is not ("up" or "down")) return null;
        if (!lenient && action == ActionKind.Drag && (string.IsNullOrWhiteSpace(target) || target.Any(char.IsControl) || target.Contains(Privacy.Hidden)))
            return null;
        int? color = null;
        if (action == ActionKind.Stroke && target != "auto")
        {
            if (target.Length != 7 || target[0] != '#' || !target.Skip(1).All(char.IsAsciiHexDigit))
            {
                if (!lenient) return null;
            }
            else color = Convert.ToInt32(target[1..], 16);
        }
        MouseOperation? button = null;
        if (lenient) value = value.Trim();
        if (action == ActionKind.Tap)
        {
            if (lenient)
            {
                var lower = value.ToLowerInvariant();
                if (lower.StartsWith("right click ", StringComparison.Ordinal) || lower.StartsWith("right-click ", StringComparison.Ordinal))
                { button = MouseOperation.Context; value = value[12..].TrimStart(); }
                else if (lower.StartsWith("double click ", StringComparison.Ordinal) || lower.StartsWith("double-click ", StringComparison.Ordinal))
                { button = MouseOperation.Double; value = value[13..].TrimStart(); }
                else if (lower.StartsWith("right ", StringComparison.Ordinal)) { button = MouseOperation.Context; value = value[6..].TrimStart(); }
                else if (lower.StartsWith("double ", StringComparison.Ordinal)) { button = MouseOperation.Double; value = value[7..].TrimStart(); }
                else if (lower.StartsWith("hover ", StringComparison.Ordinal)) { button = MouseOperation.Hover; value = value[6..].TrimStart(); }
            }
            else
            {
                if (value.StartsWith("right ", StringComparison.Ordinal)) { button = MouseOperation.Context; value = value[6..]; }
                else if (value.StartsWith("double ", StringComparison.Ordinal)) { button = MouseOperation.Double; value = value[7..]; }
                else if (value.StartsWith("hover ", StringComparison.Ordinal)) { button = MouseOperation.Hover; value = value[6..]; }
            }
        }
        // A legacy adapter can still send the original prefix. Reject
        // conflicting coordinate spaces instead of silently shifting input.
        bool prefix = action == ActionKind.Stroke && value.StartsWith("uniform ", StringComparison.Ordinal);
        if (prefix && coordinates == PathCoordinates.Screen) return null;
        if (prefix) value = value["uniform ".Length..];
        bool uniform = prefix || coordinates == PathCoordinates.Uniform;
        if (lenient)
        {
            // Normalize "500, 300" -> "500,300" and strip outer brackets/parens around pairs.
            value = System.Text.RegularExpressions.Regex.Replace(value, @"\s*,\s*", ",");
            value = value.Replace("(", "").Replace(")", "").Replace("[", "").Replace("]", "");
        }
        var vertices = value.Split([' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        if (action == ActionKind.Stroke ? vertices.Length is < 2 or > 96
            : action == ActionKind.Drag ? vertices.Length is < 2 or > 32
            : vertices.Length != 1) return null;
        bool Axis(string part, out int number)
        {
            number = 0;
            if (part.Length is > 0 and <= 4 && part.All(char.IsAsciiDigit) &&
                int.TryParse(part, out number) && number <= 1000) return true;
            if (lenient && double.TryParse(part, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
            {
                number = Math.Clamp((int)Math.Round(d), 0, 1000);
                return true;
            }
            return false;
        }
        List<Pixel> result = [];
        foreach (var vertex in vertices)
        {
            if (vertex.Split(',') is not [var x, var y] || !Axis(x, out int a) || !Axis(y, out int b)) return null;
            var point = new Pixel(a, b);
            if (result.Count > 0 && result[^1] == point) continue;
            result.Add(point);
        }
        if (action is ActionKind.Stroke or ActionKind.Drag && result.Count < 2) return null;
        return new([.. result], color, uniform, button);
    }

    public Pixel[] Map(Box area)
    {
        if (area.Area == 0) return [];
        double xScale = (area.Width - 1) / 1000d, yScale = (area.Height - 1) / 1000d;
        double dx = 0, dy = 0;
        if (uniform)
        {
            // Preserve the proposed centre and fit within the original bounds.
            // A single unit has the same physical size along both display axes.
            double scale = Math.Min(xScale, yScale);
            dx = (xScale - scale) * (points.Min(p => p.X) + points.Max(p => p.X)) / 2;
            dy = (yScale - scale) * (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2;
            xScale = yScale = scale;
        }
        return points.Select(p => new Pixel(area.Left + (int)Math.Round(dx + xScale * p.X),
            area.Top + (int)Math.Round(dy + yScale * p.Y))).ToArray();
    }

    // Map the requested result separately from the pointer gesture. The
    // renderer can stretch content to bounds or trace a path freehand.
    public Pixel[] Gesture(Box area, bool stretch)
    {
        var outline = Map(area);
        if (!stretch) return outline;
        if (outline.Length < 3) return [];
        var start = new Pixel(outline.Min(p => p.X), outline.Min(p => p.Y));
        var end = new Pixel(outline.Max(p => p.X), outline.Max(p => p.Y));
        return start.X == end.X || start.Y == end.Y ? [] : [start, end];
    }

    public static Box? ParseRegion(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        static bool Point(string token, out int x, out int y)
        {
            x = y = 0;
            if (token.Split(',') is not [var sx, var sy]) return false;
            return sx.Length is > 0 and <= 4 && sy.Length is > 0 and <= 4 &&
                sx.All(char.IsAsciiDigit) && sy.All(char.IsAsciiDigit) &&
                int.TryParse(sx, out x) && int.TryParse(sy, out y) &&
                x is >= 0 and <= 1000 && y is >= 0 and <= 1000;
        }
        if (!Point(parts[0], out int x1, out int y1) || !Point(parts[1], out int x2, out int y2)) return null;
        if (x2 - x1 < 20 || y2 - y1 < 20) return null;
        return new Box(x1, y1, x2, y2);
    }

    public static Box MapRegion(Box area, Box normalized)
    {
        if (area.Area == 0) return default;
        int left = area.Left + (int)Math.Floor((area.Width - 1) * normalized.Left / 1000d);
        int top = area.Top + (int)Math.Floor((area.Height - 1) * normalized.Top / 1000d);
        int right = area.Left + (int)Math.Ceiling((area.Width - 1) * normalized.Right / 1000d) + 1;
        int bottom = area.Top + (int)Math.Ceiling((area.Height - 1) * normalized.Bottom / 1000d) + 1;
        return area.Clip(new Box(left, top, right, bottom));
    }

    public static Pixel Relative(Box area, Pixel point)
    {
        if (!area.Contains(point)) throw new ArgumentOutOfRangeException(nameof(point));
        return new((int)Math.Round((point.X - area.Left) * 1000d / Math.Max(1, area.Width - 1)),
            (int)Math.Round((point.Y - area.Top) * 1000d / Math.Max(1, area.Height - 1)));
    }

    // Sample all segments including corners, with an explicit upper bound on
    // motion per held button. An invalid path yields no executable prefix.
    public static Pixel[] Interpolate(Pixel[] vertices, int spacing)
    {
        if (spacing < 1 || vertices.Length < 2) return [];
        List<Pixel> result = [vertices[0]];
        for (int i = 1; i < vertices.Length; i++)
        {
            var a = vertices[i - 1];
            var b = vertices[i];
            long dx = (long)b.X - a.X, dy = (long)b.Y - a.Y;
            long length = Math.Max(Math.Abs(dx), Math.Abs(dy));
            if (length == 0 || length > 32768 || result.Count + (length + spacing - 1) / spacing > 32768) return [];
            int count = (int)((length + spacing - 1) / spacing);
            for (int j = 1; j <= count; j++)
                result.Add(new(a.X + (int)Math.Round(dx * j / (double)count),
                    a.Y + (int)Math.Round(dy * j / (double)count)));
        }
        return [.. result];
    }
}
