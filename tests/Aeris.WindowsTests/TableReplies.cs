using System.Globalization;
using System.Text.RegularExpressions;
using Aeris.Cloud;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Deterministic substitutes for a model reading these fixtures. No access to
    // controls, journal, fixture state or expected row order.
    static string[][] Grid(PromptSnapshot q, params string[] headers)
    {
        var lines = q.Screen.Split('\n');
        Assert(lines.Any(l => headers.All(h => l.Contains("HeaderItem " + h))), "missing headers " + q.Screen);
        var rows = lines.Where(l => l.StartsWith("ListItem "))
            .Select(l => l.Split(" | Text ").Skip(1).ToArray()).ToArray();
        Assert(rows.Length > 0 && rows.All(r => r.Length == headers.Length), "incomplete cells " + q.Screen);
        return rows;
    }

    static Reply ReadMail(PromptSnapshot q)
    {
        Assert(Commands.Normalize(q.Request).Contains("письмо по поставке"), "mail request " + q.Request);
        var rows = Grid(q, "Код", "Дата", "Тема", "Сведения");
        var newest = rows.Where(r => r[2] == "Поставка" && !r[3].Contains("Устарело"))
            .GroupBy(r => DateTime.ParseExact(r[1], "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture))
            .OrderByDescending(group => group.Key).First().ToArray();
        if (newest.Length > 1)
            return PlanReply(ActionRow("ask", "", $"Письма {string.Join(" и ", newest.Select(r => r[0]))} пришли одновременно. Какое выбрать?"));
        var mail = newest.Single();
        return PlanReply(ActionRow("answer", mail[0], string.Join(" · ", mail), expect: mail[3]));
    }

    static Reply ReadTasks(PromptSnapshot q)
    {
        Assert(Commands.Normalize(q.Request).Contains("мои открытые задачи"), "task request " + q.Request);
        var rows = Grid(q, "Код", "Задача", "Исполнитель", "Статус");
        var user = Regex.Match(q.Screen, @"Мой профиль: (\p{L}+)").Groups[1].Value;
        Assert(user.Length > 0, "missing profile " + q.Screen);
        var mine = rows.Where(r => r[2] == user && r[3] != "Завершена");
        return Answer(string.Join("\n", mine.Select(r => string.Join(" · ", r))));
    }

    static Reply ReadChat(PromptSnapshot q)
    {
        Assert(Commands.Normalize(q.Request).Contains("прочитай последнее сообщение"), "chat request " + q.Request);
        var messages = Regex.Matches(q.Screen, @"Сегодня (\d\d:\d\d) \| (.+)")
            .Select(m => (Time: m.Groups[1].Value, Text: m.Groups[2].Value)).Distinct().ToArray();
        Assert(messages.Length == 2, "message timestamps " + q.Screen);
        var latest = messages.OrderByDescending(m => m.Time, StringComparer.Ordinal).First();
        return Answer(latest.Text);
    }
}
