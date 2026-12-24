using System.Text.RegularExpressions;

namespace Aeris.Core;

public static class Scope
{
    public static bool RegistrationName(string name) =>
        !string.IsNullOrEmpty(name) && Regex.IsMatch(name, @"^[\p{L}0-9][\p{L}0-9 ._-]{0,40}\z") &&
        Commands.Normalize(name) is { Length: >= 2 } key && key is not ("браузер" or "browser" or "draft" or "черновик") &&
        Privacy.Clean(name) == name;

    public static bool SafeFileName(string name) =>
        Regex.IsMatch(name, @"^[\p{L}\d][\p{L}\d _-]{0,80}\.txt\z", RegexOptions.IgnoreCase) &&
        !Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d) *\.", RegexOptions.IgnoreCase) &&
        name.IsNormalized(System.Text.NormalizationForm.FormKC) && Privacy.Clean(name) == name && !name.Contains(Privacy.Hidden);

    public static bool FileField(string label) => Commands.Normalize(label) is
        "файл" or "имя файла" or "вложение" or "file name" or "filename" or "attachment" or "file";

    public static bool ContainsPath(string text) =>
        Regex.IsMatch(text, @"(^|[\s""])(?:[A-Za-z]:[\\/]|\\\\|file://)", RegexOptions.IgnoreCase);

    public static bool Sending(string label) => Regex.IsMatch(Commands.Normalize(label),
        @"\b(отправ\w*|выслать|переслать|send|forward|share|поделиться|опубликовать|publish)\b");
}
