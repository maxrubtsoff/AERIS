using System.Text.RegularExpressions;

namespace Aeris.Core;

// Match a request only against the layouts reported by the target window's
// system. A language without a region must identify exactly one loaded layout.
public enum InputChoice { Current, Available, Next, Previous, Language }

public sealed record InputLanguage
{
    public InputChoice Choice { get; }
    public string Tag { get; }
    public bool Passive => Choice is InputChoice.Current or InputChoice.Available;

    InputLanguage(InputChoice choice, string tag = "") => (Choice, Tag) = (choice, tag);

    public static InputLanguage? Parse(string target) => target.ToLowerInvariant() switch
    {
        "current" => new(InputChoice.Current),
        "available" => new(InputChoice.Available),
        "next" => new(InputChoice.Next),
        "previous" => new(InputChoice.Previous),
        var code when Regex.IsMatch(code, @"\A[a-z]{2,3}(?:-[a-z]{4})?(?:-(?:[a-z]{2}|[0-9]{3}))?\z",
            RegexOptions.NonBacktracking) => new(InputChoice.Language, code),
        _ => null
    };

    public int? Resolve(IReadOnlyList<string> installed, int current)
    {
        if (current < 0 || current >= installed.Count) return null;
        if (Passive) return current;
        if (Choice == InputChoice.Next) return (current + 1) % installed.Count;
        if (Choice == InputChoice.Previous) return (current + installed.Count - 1) % installed.Count;
        int? match = null;
        for (int i = 0; i < installed.Count; i++)
        {
            if (!installed[i].Equals(Tag, StringComparison.OrdinalIgnoreCase) &&
                !installed[i].StartsWith(Tag + "-", StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null) return null;
            match = i;
        }
        return match;
    }
}
