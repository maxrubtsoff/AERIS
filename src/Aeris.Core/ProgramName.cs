using System.Text;

namespace Aeris.Core;

public enum NameMatch { None, Similar, Phonetic, Exact }

// Rank whole names only. This never interprets an utterance or chooses a verb.
// The catalog resolves ties across registrations before a launch is possible.
public sealed class ProgramName(string name)
{
    readonly string key = Commands.Normalize(name);
    readonly string sound = Sound(Commands.Normalize(name));

    public NameMatch Match(string candidate)
    {
        if (key.Length < 2) return NameMatch.None;
        var other = Commands.Normalize(candidate);
        if (key == other) return NameMatch.Exact;
        if (sound.Length < 3 || key.Count(char.IsDigit) != other.Count(char.IsDigit)) return NameMatch.None;
        var code = Sound(other);
        if (code == sound) return NameMatch.Phonetic;
        if (sound.Length < 4 || code.Length < 4 || code[0] != sound[0] ||
            code.Any(char.IsDigit) || sound.Any(char.IsDigit) ||
            Math.Abs(code.Length - sound.Length) > 1 || key.Count(c => c == ' ') != other.Count(c => c == ' '))
            return NameMatch.None;
        int i = 0;
        while (i < Math.Min(sound.Length, code.Length) && sound[i] == code[i]) i++;
        return sound.AsSpan(i + (sound.Length >= code.Length ? 1 : 0))
            .SequenceEqual(code.AsSpan(i + (code.Length >= sound.Length ? 1 : 0)))
            ? NameMatch.Similar : NameMatch.None;
    }

    static string Sound(string value)
    {
        var result = new StringBuilder();
        foreach (var word in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string token = word.Length > 3 && word.EndsWith('e') ? word[..^1] : word;
            token = token.Replace("ch", "h").Replace("ph", "f").Replace("ck", "k")
                .Replace("oo", "u").Replace("ee", "i").Replace("x", "ks").Replace("c", "k");
            foreach (var c in token)
                result.Append(c switch
                {
                    'а' => "a", 'б' => "b", 'в' => "v", 'г' => "g", 'д' => "d", 'е' or 'э' => "e",
                    'ж' => "zh", 'з' => "z", 'и' or 'й' or 'ы' => "i", 'к' => "k", 'л' => "l",
                    'м' => "m", 'н' => "n", 'о' => "o", 'п' => "p", 'р' => "r", 'с' => "s",
                    'т' => "t", 'у' => "u", 'ф' => "f", 'х' => "h", 'ц' => "ts", 'ч' => "ch",
                    'ш' => "sh", 'щ' => "shch", 'ь' or 'ъ' => "", 'ю' => token.StartsWith('ю') ? "yu" : "u", 'я' => "ya", _ => c.ToString()
                });
        }
        return result.ToString();
    }

}
