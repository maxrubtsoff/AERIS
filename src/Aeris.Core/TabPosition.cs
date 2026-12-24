namespace Aeris.Core;

// The user sees one-based numbers, including any unavailable tabs. Never skip
// a protected tab to make another one take its place in a voice request.
public static class TabPosition
{
    static int? Number(string target) => target.Length > 0 && target[0] != '0' &&
        target.All(char.IsAsciiDigit) && int.TryParse(target, out int n) ? n : null;

    public static bool Valid(string target) => target is "first" or "last" or "next" or "previous" ||
        Number(target).HasValue;

    public static int? Resolve(string target, int activeIndex, int count)
    {
        if (activeIndex < 0 || activeIndex >= count) return null;
        int? index = target switch
        {
            "first" => 0,
            "last" => count - 1,
            "next" => activeIndex + 1,
            "previous" => activeIndex - 1,
            _ => Number(target) - 1
        };
        return index >= 0 && index < count ? index : null;
    }
}
