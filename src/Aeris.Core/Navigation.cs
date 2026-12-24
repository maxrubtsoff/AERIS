namespace Aeris.Core;

public enum ScrollDirection { Up, Down, Left, Right, Top, Bottom, LeftEdge, RightEdge }

// The optional reference identifies the viewport by a unique visible
// element. The requested row may be outside the visible part of that area.
public sealed record Navigation(ScrollDirection Direction, string? Prefix = null, string? Reference = null)
{
    public bool Horizontal => Direction is ScrollDirection.Left or ScrollDirection.Right
        or ScrollDirection.LeftEdge or ScrollDirection.RightEdge;
    public bool Forward => Direction is ScrollDirection.Down or ScrollDirection.Right
        or ScrollDirection.Bottom or ScrollDirection.RightEdge;
    public bool Edge => Direction is ScrollDirection.Top or ScrollDirection.Bottom
        or ScrollDirection.LeftEdge or ScrollDirection.RightEdge;

    public bool Matches(string row) => Prefix != null && ScreenQuote.StartsWith(row, Prefix);

    static bool Label(string text) => text.Length is > 0 and <= 300 && text.Any(char.IsLetterOrDigit)
        && !text.Any(char.IsControl) && !text.Contains(Privacy.Hidden) && !Privacy.SensitiveField(text)
        && !Scope.ContainsPath(text) && Privacy.Clean(text) == text;

    public static Navigation? Parse(ActionKind action, string target, string? reference, bool unrestricted = false)
    {
        if (reference is { Length: 0 }) reference = null;
        if (reference != null && (unrestricted ? reference.Length > 300 || reference.Any(char.IsControl) : !Label(reference))) return null;
        if (action == ActionKind.Find)
            return (unrestricted ? target.Length is > 0 and <= 300 && !target.Any(char.IsControl) : Label(target))
                ? new(ScrollDirection.Down, target, reference) : null;
        if (unrestricted && action == ActionKind.Scroll)
        {
            target = target.Trim().ToLowerInvariant() switch
            {
                "pgup" or "pageup" or "page_up" => "up",
                "pgdn" or "pagedown" or "page_down" => "down",
                var s => s
            };
        }
        return action == ActionKind.Scroll && Enum.TryParse<ScrollDirection>(target, true, out var direction)
            && Enum.IsDefined(direction) && direction.ToString().Equals(target, StringComparison.OrdinalIgnoreCase)
            ? new(direction, Reference: reference) : null;
    }
}
