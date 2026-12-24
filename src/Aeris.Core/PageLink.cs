using System.Text.RegularExpressions;

namespace Aeris.Core;

// Only an address written in this request, without credentials, parameters or
// fragments. A planner, a web page and the history cannot supply a destination.
public sealed record PageLink(Uri Address, string Instruction)
{
    static readonly Regex address = new(@"^https://[a-zA-Z0-9.-]+(?:/[\w./~-]*)?\z", RegexOptions.NonBacktracking);
    public static bool Valid(string input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 240 || !input.All(char.IsAscii) || !address.IsMatch(input) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var url) || url.HostNameType != UriHostNameType.Dns ||
            url.IsLoopback || url.IdnHost.Split('.') is not { Length: > 1 } labels ||
            labels.Any(s => s.Length is 0 or > 63 || s.StartsWith('-') || s.EndsWith('-')) ||
            labels[^1] is "local" or "internal" or "localhost" or "arpa" || input.Contains("..") ||
            url.AbsolutePath.Contains("//") || input.Contains("/./") || input.EndsWith("/.")) return false;
        return Privacy.Clean(input) == input;
    }

    static readonly Regex linkInText = new(@"\S*://\S+", RegexOptions.NonBacktracking);
    static readonly Regex refusalOrCondition = new(
        @"\b(не|нет|нельзя|отмена|отказываюсь|запрещаю|если|или|вдруг|not|never|cancel|if|or)\b",
        RegexOptions.NonBacktracking);
    static readonly Regex indirectPrefix = new(
        @"\b(как|почему|зачем|что|где|когда|расскаж\w*|объясн\w*|опиш\w*|цитат\w*|сообщени\w*|текст\w*|пишет|написано|сказал\w*|говорит|how|why|explain|quote|message)\b",
        RegexOptions.NonBacktracking);

    public static PageLink? RequestedBy(string goal)
    {
        if (string.IsNullOrWhiteSpace(goal) || goal.IndexOfAny(['«', '»', '“', '”', '"', '?']) != -1) return null;
        var urls = linkInText.Matches(goal);
        if (urls.Count != 1) return null;
        string link = urls[0].Value.TrimEnd('.', ',', '!');
        if (!Valid(link)) return null;
        var before = Commands.Normalize(goal[..urls[0].Index]);
        var around = Commands.Normalize(goal.Remove(urls[0].Index, urls[0].Length));
        if (refusalOrCondition.IsMatch(around) || indirectPrefix.IsMatch(before)) return null;
        return new(new(link), goal.Replace(link, "[ссылка пользователя в браузере]"));
    }
}
