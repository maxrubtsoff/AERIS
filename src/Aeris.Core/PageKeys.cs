namespace Aeris.Core;

// Arrows are the only keyboard actions on a page. No key codes, modifiers,
// sequences or repeat counts may be selected by a planner.
public enum Direction { Left, Up, Right, Down }

public static class PageKeys
{
    public static Direction? Parse(string name) => name switch
    {
        "left" => Direction.Left, "up" => Direction.Up, "right" => Direction.Right, "down" => Direction.Down,
        _ => null
    };
}
