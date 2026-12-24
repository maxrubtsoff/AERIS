namespace Aeris.Core;

public enum Placement
{
    Up, Down, Left, Right, Wider, Narrower, Taller, Shorter, Center,
    LeftHalf, RightHalf, TopHalf, BottomHalf, TopLeft, TopRight, BottomLeft, BottomRight,
    Minimize, Maximize, Restore, SideBySide, Stacked, Uncover
}

public sealed record WindowChange(Placement Kind, int? Pixels = null, string? Reference = null, int? Percent = null)
{
    public bool Nudge => Kind is Placement.Up or Placement.Down or Placement.Left or Placement.Right;
    public bool Resize => Kind is Placement.Wider or Placement.Narrower or Placement.Taller or Placement.Shorter;
    public bool Show => Kind is Placement.Minimize or Placement.Maximize or Placement.Restore;
    public bool Pair => Kind is Placement.SideBySide or Placement.Stacked;
    public bool Tile => !Nudge && !Resize && !Show && Kind is not (Placement.Center or Placement.Uncover);

    public bool Valid =>
        Enum.IsDefined(Kind) && (Pixels == null || (Nudge || Resize) && Pixels is > 0 and <= 32768) &&
        (Percent == null || Pair && Percent is > 0 and < 100) &&
        (Reference == null ? !Pair && Kind != Placement.Uncover :
            !string.IsNullOrWhiteSpace(Reference) && (Nudge || Pair || Kind == Placement.Uncover));

    // All coordinates are physical. A requested distance is exact. Only an
    // unspecified "a little" can be shortened near the edge of the work area.
    public Box? Destination(Box current, Box work, double scale, Box? other = null)
    {
        if (!Valid || Show || current.Area == 0 || work.Area == 0 || scale is not (> 0 and <= 10)) return null;
        if ((Reference != null) != (other != null)) return null;
        if (other is { Area: 0 }) return null;
        if (Pair) return Partition(work)?.First;
        if (Kind == Placement.Uncover && other is { } covered) return NearestFree(current, work, covered);
        if (Tile) return Align(work);
        int delta = Pixels ?? (int)Math.Round(64 * scale);
        int x = current.Left, y = current.Top, width = current.Width, height = current.Height;
        int Step(int room) => Pixels ?? Math.Min(delta, Math.Max(0, room));
        switch (Kind)
        {
            case Placement.Center:
                x = work.Left + (work.Width - width) / 2;
                y = work.Top + (work.Height - height) / 2;
                break;
            case Placement.Up: y -= Step(y - work.Top); break;
            case Placement.Down: y += Step(work.Bottom - current.Bottom); break;
            case Placement.Left: x -= Step(x - work.Left); break;
            case Placement.Right: x += Step(work.Right - current.Right); break;
            case Placement.Wider: width += Step(work.Right - current.Right); break;
            case Placement.Narrower: width -= delta; break;
            case Placement.Taller: height += Step(work.Bottom - current.Bottom); break;
            case Placement.Shorter: height -= delta; break;
            default: return null;
        }
        var result = new Box(x, y, x + width, y + height);
        if (!work.Covers(result) || Kind != Placement.Center && result == current) return null;
        if (other is { } reference && result.Clip(reference).Area >= current.Clip(reference).Area) return null;
        return result;
    }

    // Divide once at a shared physical edge, including on monitors to the left
    // of the primary display and when the width or height is odd.
    public (Box First, Box Second)? Partition(Box work)
    {
        if (!Valid || !Pair || work.Area == 0) return null;
        bool horizontal = Kind == Placement.SideBySide;
        int span = horizontal ? work.Width : work.Height;
        int first = (int)((long)span * (Percent ?? 50) / 100);
        if (first < 1 || first >= span) return null;
        int edge = (horizontal ? work.Left : work.Top) + first;
        return horizontal
            ? (work with { Right = edge }, work with { Left = edge })
            : (work with { Bottom = edge }, work with { Top = edge });
    }

    // Every non-overlapping rectangle must lie in at least one of these four
    // strips. Clamp its top-left corner to find the nearest point in each.
    static Box? NearestFree(Box current, Box work, Box other)
    {
        if (work.Covers(current) && !current.Overlaps(other)) return current;
        Box[] strips =
        [
            work with { Left = Math.Max(other.Right, work.Left) },
            work with { Right = Math.Min(other.Left, work.Right) },
            work with { Top = Math.Max(other.Bottom, work.Top) },
            work with { Bottom = Math.Min(other.Top, work.Bottom) }
        ];
        Box? best = null;
        long shortest = long.MaxValue;
        foreach (var strip in strips)
        {
            if (strip.Width < current.Width || strip.Height < current.Height) continue;
            var point = strip.Clamp(new(current.Left, current.Top), current.Width, current.Height);
            long dx = (long)point.X - current.Left, dy = (long)point.Y - current.Top;
            long distance = dx * dx + dy * dy;
            if (distance >= shortest) continue;
            shortest = distance;
            best = new(point.X, point.Y, point.X + current.Width, point.Y + current.Height);
        }
        return best;
    }

    Box Align(Box work)
    {
        var middle = work.Center;
        return Kind switch
        {
            Placement.LeftHalf => work with { Right = middle.X },
            Placement.RightHalf => work with { Left = middle.X },
            Placement.TopHalf => work with { Bottom = middle.Y },
            Placement.BottomHalf => work with { Top = middle.Y },
            Placement.TopLeft => work with { Bottom = middle.Y, Right = middle.X },
            Placement.TopRight => work with { Bottom = middle.Y, Left = middle.X },
            Placement.BottomLeft => work with { Top = middle.Y, Right = middle.X },
            Placement.BottomRight => work with { Top = middle.Y, Left = middle.X },
            _ => throw new InvalidOperationException()
        };
    }

    string Region => Kind switch
    {
        Placement.LeftHalf => "левую половину", Placement.RightHalf => "правую половину",
        Placement.TopHalf => "верхнюю половину", Placement.BottomHalf => "нижнюю половину",
        Placement.TopLeft => "верхнюю левую четверть", Placement.TopRight => "верхнюю правую четверть",
        Placement.BottomLeft => "нижнюю левую четверть", Placement.BottomRight => "нижнюю правую четверть",
        _ => throw new InvalidOperationException()
    };

    public string Describe => Kind switch
    {
        Placement.Up => "поднять", Placement.Down => "опустить",
        Placement.Left => "сдвинуть влево", Placement.Right => "сдвинуть вправо",
        Placement.Wider => "расширить", Placement.Narrower => "сузить",
        Placement.Taller => "увеличить высоту", Placement.Shorter => "уменьшить высоту",
        Placement.Center => "разместить по центру",
        _ when Tile && !Pair => $"занять {Region}",
        Placement.Minimize => "свернуть", Placement.Maximize => "развернуть", Placement.Restore => "восстановить",
        Placement.SideBySide => "расположить слева направо",
        Placement.Stacked => "расположить сверху вниз",
        Placement.Uncover => "сдвинуть, чтобы полностью открыть второе окно",
        _ => throw new InvalidOperationException()
    };

    public string Outcome => Kind switch
    {
        Placement.Up => "поднято", Placement.Down => "опущено",
        Placement.Left => "сдвинуто влево", Placement.Right => "сдвинуто вправо",
        Placement.Wider => "стало шире", Placement.Narrower => "стало уже",
        Placement.Taller => "стало выше", Placement.Shorter => "стало ниже",
        Placement.Center => "размещено по центру",
        Placement.Uncover => "перемещено без изменения размера",
        Placement.Minimize => "свёрнуто", Placement.Maximize => "развёрнуто", Placement.Restore => "восстановлено",
        _ when Tile && !Pair => $"занимает {Region} рабочей области",
        Placement.SideBySide => "расположено слева", Placement.Stacked => "расположено сверху",
        _ => throw new InvalidOperationException()
    };
}
