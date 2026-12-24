namespace Aeris.Core;

// The model selects a registered operation and one of three local selectors.
// Neither a path, executable nor command-line arguments can be supplied in a plan.
public enum InputDay { Unique, Today, Yesterday }

public static class FileSelection
{
    public static InputDay? Parse(string selector) => selector switch
    {
        "unique" => InputDay.Unique,
        "today" => InputDay.Today,
        "yesterday" => InputDay.Yesterday,
        _ => null
    };

    public static bool Matches(InputDay day, DateTime modified, DateTime localDay) => day switch
    {
        InputDay.Today => modified.Date == localDay.Date,
        InputDay.Yesterday => modified.Date == localDay.Date.AddDays(-1),
        InputDay.Unique => true,
        _ => false
    };
}
