using System.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task ReplySource()
    {
        host.Configure(host.Options with { Tools = [Tool.Integration, Tool.Automation], Cloud = new() });
        var devices = new IsolatedDevices();
        host.SimulatedDevices = devices;
        host.Activate();
        var heading = host.Panel.ReplyOrigin;
        const string unsupported = "Звук на всём компьютере заглушен.";
        const string comment = "Проверено семь шагов.";
        const string clarify = "Какое окно выбрать?";
        var row = new Step(ActionKind.Answer, "", unsupported, "", new(Risk.Low, false, true, false, "слова"));
        var opinion = Report.Narrate(row);
        Assert(!opinion.Verified && opinion.FromModel && opinion.Spoken == "Ответ модели. " + unsupported,
            "model speech mistaken for a verified action");
        var question = Report.Narrate(row with { Action = ActionKind.Ask, Value = clarify + " Окно ещё не прочитано." });
        Assert(question.Spoken == clarify && question.DisplayText != clarify && !question.Verified, "excess narration");
        var scoped = opinion with { ReadingScope = "в запросе одно окно" };
        Assert(scoped.Heading.Contains("одно окно") && scoped.Spoken.Contains("одно окно"), "missing scope");
        var computed = Report.Calculated("Сумма — 3") with { ReadingScope = "два источника", Legend = "t1 · Учебная" };
        Assert(computed.Heading.StartsWith("Расчёт AERIS") && computed.DisplayText.EndsWith("Учебная") &&
            computed.Spoken == "Сумма — 3" && !computed.FromModel && !computed.Verified, "calculation origin");
        var claim = opinion with { ChangePossible = true };
        Assert(claim.Spoken.StartsWith("Выполнение не подтверждено.") && !claim.Verified, "missing spoken warning");
        using var provider = new ScriptedPlanner(
            _ => Answer(unsupported),
            q =>
            {
                Assert(q.History.Contains("Assistant | " + unsupported) && !q.History.Contains("Result | " + unsupported),
                    "model response assigned to executor");
                return PlanReply(ActionRow("ask", "", clarify));
            },
            _ => DevicePlan("output", "decrease", 3, complete: false),
            q =>
            {
                Assert(q.LastResult.Contains("31%") && q.History.Contains("Result | Проверено."), "lost device reading");
                return Answer(comment);
            },
            _ => DevicePlan("output", "read"));

        async Task Resolve(string goal)
        {
            host.Submit(goal);
            await Until(() => !host.Control.Running, "reply source " + goal);
        }

        await Resolve("Заглуши звук на всём компьютере.");
        Assert(devices.Writes == 0 && heading.IsVisible && heading.Text.Contains("нет подтверждённых действий") &&
            host.Panel.Reply.Text == unsupported, "unverified report");
        await Resolve("Расположи окна удобно.");
        Assert(heading.Text == "Уточнение модели" && host.LastMessage == clarify, "wrong origin for question");
        await Resolve("Убавь звук на три пункта и прокомментируй.");
        Assert(devices.Writes == 1 && heading.Text.EndsWith("— 1") && host.LastMessage == comment,
            "model controlled the evidence count");
        await Resolve("Сколько звука осталось?");
        Assert(host.LastMessage!.Contains("31%") && heading.Visibility == Visibility.Collapsed &&
            heading.Text == "", "stale model heading on local reading");
        provider.Verify(5);
        host.SimulatedDevices = null;
        host.Command(LocalCommand.End);
        Assert(heading.Text == "", "stale origin after end");
        Console.WriteLine("Reply source PASS: rejected false attribution, question, single checked action and local reading");
    }
}
