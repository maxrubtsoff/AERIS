namespace Aeris.Core;

public enum FileChoice { Count, List, Single, Newest, Oldest, Largest, Smallest }

// Folder names are user-defined aliases. The model never supplies a path or a new file name.
public sealed record FolderQuery(string Folder, FileChoice Choice, string? Extension = null,
    string? Contains = null, string? Destination = null)
{
    public bool Copies => Destination != null;

    public static bool Named(string goal, string name) =>
        (" " + Commands.Normalize(goal) + " ").Contains(" " + Commands.Normalize(name) + " ", StringComparison.Ordinal);

    public bool Valid =>
        Scope.RegistrationName(Folder) && Enum.IsDefined(Choice) &&
        (Extension == null || Extension.Length is > 0 and <= 16 && Extension.All(char.IsAsciiLetterOrDigit)) &&
        (Contains == null || Contains.Length is > 0 and <= 120 && Contains == Contains.Trim() &&
            Contains.Any(char.IsLetterOrDigit) && Contains.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.') &&
            Privacy.Clean(Contains) == Contains) &&
        (Destination == null || Choice is not (FileChoice.Count or FileChoice.List) &&
            Scope.RegistrationName(Destination) && Commands.Normalize(Destination) != Commands.Normalize(Folder));

    public bool Matches(string name) =>
        (Extension == null || Path.GetExtension(name).Equals("." + Extension, StringComparison.OrdinalIgnoreCase)) &&
        (Contains == null || name.Contains(Contains, StringComparison.OrdinalIgnoreCase));
}
