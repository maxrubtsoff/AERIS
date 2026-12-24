using System.Text.Json;

namespace Aeris.Core;

// Values are relative to the selected display. No native handles, scripts, markup or paths.
public enum AnnotationTarget { Text, Marker }
public enum AnnotationAction { Edit, Replace, Hide, Show, Reset, Cursor, Next, Previous }

public sealed record AnnotationEdit(AnnotationTarget Target, AnnotationAction Action)
{
    public int? X { get; init; }
    public int? Y { get; init; }
    public int? Dx { get; init; }
    public int? Dy { get; init; }
    public int? Size { get; init; }
    public int? Scale { get; init; }
    public int? Width { get; init; }
    public int? Opacity { get; init; }
    public bool? Bold { get; init; }
    public string? Align { get; init; }
    public string? Shape { get; init; }
    public string? Color { get; init; }
    public string? Caption { get; init; }
}

public sealed record AnnotationStyle
{
    // Percent of available travel, not the top-left corner as a percentage of the monitor.
    public int? X { get; init; }
    public int? Y { get; init; }
    public int Dx { get; init; }
    public int Dy { get; init; }
    public int Size { get; init; } = 21;
    public int Width { get; init; } = 540;
    public int Opacity { get; init; } = 100;
    public bool Bold { get; init; }
    public string Align { get; init; } = "left";
    public string Color { get; init; } = "#FFFFFF";
    public string Shape { get; init; } = "box";
    public static AnnotationStyle Marker { get; } = new() { Size = 17, Color = "#2155E8", Width = 340 };

    public AnnotationStyle Apply(AnnotationEdit e)
    {
        if (e.Action == AnnotationAction.Reset) return e.Target == AnnotationTarget.Marker ? Marker : new();
        return this with
        {
            X = e.X ?? X, Y = e.Y ?? Y,
            Dx = Math.Clamp((e.X.HasValue ? 0 : Dx) + (e.Dx ?? 0), -4096, 4096),
            Dy = Math.Clamp((e.Y.HasValue ? 0 : Dy) + (e.Dy ?? 0), -4096, 4096),
            Size = Math.Clamp(e.Size ?? (int)Math.Round(Size * (e.Scale ?? 100) / 100d), 12, 96),
            Width = e.Width ?? Width, Opacity = e.Opacity ?? Opacity,
            Bold = e.Bold ?? Bold, Align = e.Align ?? Align, Color = e.Color ?? Color,
            Shape = e.Shape ?? Shape
        };
    }

    public Pixel Place(Box area, int width, int height, Pixel fallback, double dpi)
    {
        int left = X is int x ? area.Left + (area.Width - width) * x / 100 : fallback.X;
        int top = Y is int y ? area.Top + (area.Height - height) * y / 100 : fallback.Y;
        (left, top) = area.Clamp(new(left, top), width, height);
        return area.Clamp(new(left + (int)Math.Round(Dx * dpi), top + (int)Math.Round(Dy * dpi)), width, height);
    }
}

public sealed partial record Plan
{
    static AnnotationEdit ParseAnnotation(JsonElement row, Step step)
    {
        int? Number(string key, int min, int max)
        {
            if (!row.TryGetProperty(key, out var item)) return null;
            if (!item.TryGetInt32(out int n) || n < min || n > max) throw new JsonException();
            return n;
        }
        string? Option(string key, int limit = 12) => row.TryGetProperty(key, out _) ? Read(row, key, limit, true) : null;
        var target = Name<AnnotationTarget>(row, "target");
        var action = Name<AnnotationAction>(row, "value");
        var change = new AnnotationEdit(target, action)
        {
            X = Number("x", 0, 100), Y = Number("y", 0, 100),
            Dx = Number("dx", -4096, 4096), Dy = Number("dy", -4096, 4096),
            Size = Number("size", 12, 96), Scale = Number("scale", 25, 400),
            Width = Number("width", 100, 2400), Opacity = Number("opacity", 35, 100),
            Bold = row.TryGetProperty("bold", out var bold) ? bold.GetBoolean() : null,
            Align = Option("align"), Shape = Option("shape"), Color = Option("color", 7),
            Caption = Option("caption", 4000)
        };
        if (!step.Impact.LowRiskEstimate ||
            action is AnnotationAction.Hide or AnnotationAction.Reset or AnnotationAction.Next or AnnotationAction.Previous &&
                change != new AnnotationEdit(target, action) ||
            change.Size != null && change.Scale != null ||
            change.Color is { } color && (color.Length != 7 || color[0] != '#' || !color.Skip(1).All(char.IsAsciiHexDigit)) ||
            change.Align is not (null or "left" or "center" or "right") ||
            change.Shape is not (null or "box" or "oval" or "underline") ||
            target == AnnotationTarget.Text && change.Shape != null ||
            target == AnnotationTarget.Marker && action is AnnotationAction.Next or AnnotationAction.Previous or AnnotationAction.Cursor ||
            action == AnnotationAction.Cursor && (change.X != null || change.Y != null) ||
            (action == AnnotationAction.Replace) != (change.Caption != null) ||
            change.Caption?.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')) == true ||
            action == AnnotationAction.Edit && change == new AnnotationEdit(target, action))
            throw new JsonException();
        return change;
    }
}
