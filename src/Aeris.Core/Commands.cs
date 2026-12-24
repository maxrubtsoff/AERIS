using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum LocalCommand { Stop, Pause, Resume, End, Silence, Mute, Listen, Grant, Keep, Erase }
public enum Intent { SetOn, SetOff, Point, Click, Select, Teach }
public sealed record Instruction(Intent Intent, string Label);

public static class Commands
{
    public static Dictionary<LocalCommand, string> Defaults() => new()
    {
        [LocalCommand.Stop] = "Стоп", [LocalCommand.Pause] = "Подожди", [LocalCommand.Resume] = "Продолжай",
        [LocalCommand.End] = "Отбой", [LocalCommand.Silence] = "Замолчи", [LocalCommand.Mute] = "Не слушай",
        [LocalCommand.Listen] = "Слушай", [LocalCommand.Grant] = "Передаю управление",
        [LocalCommand.Keep] = "Не бери управление", [LocalCommand.Erase] = "Убери подсказку"
    };

    public static string Normalize(string s) => Regex.Replace(s.ToLowerInvariant().Replace('ё', 'е'),
        @"[^\p{L}\p{Nd}]+", " ").Trim();

    public static bool Addressed(string name, string text, out string body)
    {
        var prefix = string.Join(@"[\W_]+", Normalize(name).Split(' ').Select(Regex.Escape));
        var match = Regex.Match(text, @"^\s*" + prefix + @"(?=$|[\W_])[\s,.:!?—-]*", RegexOptions.IgnoreCase);
        body = text[match.Length..].Trim();
        return match.Success;
    }
}
