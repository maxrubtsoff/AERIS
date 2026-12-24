using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    const string ChoiceGoal = "В этом окне выбери одну из строк списка.";
    const string Garden = "Зимний сад", Bay = "Тихая бухта";

    static Reply AskWhich(PromptSnapshot q)
    {
        Assert(q.Choices.Any(c => c.Action == "select" && c.Target == Garden) &&
            q.Choices.Any(c => c.Action == "select" && c.Target == Bay), "missing options " + q.Screen);
        return PlanReply(ActionRow("ask", "", $"Какую строку выбрать, «{Garden}» или «{Bay}»?"));
    }

    static Reply ResolveWhich(PromptSnapshot q, string choice, string trial)
    {
        Assert(q.Request.Contains("выбери", StringComparison.OrdinalIgnoreCase) && q.Screen == choice &&
            q.Available == "ask answer select" && !q.HasMedia && q.History.Length == 0 &&
            q.Choices is [{ Action: "select" } item] && item.Target == choice, "reply data " + q.Available + " " + q.Screen);
        return trial switch
        {
            "replace" => SingleControl("select", Bay, ""),
            "click" => SingleControl("click", choice, ""),
            "again" => PlanReply(ActionRow("select", choice)),
            "two" => PlanReply(ActionRow("select", choice), ActionRow("click", "Отправить файл")),
            "answer" => Answer("Задача выполнена."),
            _ => SingleControl("select", choice, "")
        };
    }

    static async Task SpokenChoice(Dictation audio)
    {
        foreach (bool startByVoice in new[] { false, true })
        {
            await Scene(0x805d, 0, "player ready");
            int offset = JournalLines().Length;
            string target = startByVoice ? Bay : Garden;
            using var provider = new ScriptedPlanner(AskWhich, q => ResolveWhich(q, target, "speech"));
            if (startByVoice) await audio.Say("Аэрис, в этом окне выбери одну из строк списка.");
            else host.Submit(ChoiceGoal);
            await Until(() => !host.Control.Running, "spoken clarification");
            Assert(host.Active && provider.Requests.Count == 1 && host.LastMessage!.Contains(target),
                "missing choice " + host.LastMessage);
            var task = host.LastTaskId;
            if (startByVoice) host.Submit(target);
            else await audio.Say(target + ".");
            await Until(() => host.Pending != null || !host.Control.Running, "spoken response");
            Assert(host.LastTaskId == task && host.Pending != null && host.LastMessage!.Contains(target) &&
                !JournalLines().Skip(offset).Any(l => l.StartsWith("chose ")), "answer was treated as approval");
            await audio.Allow();
            await Until(() => !host.Control.Running, "spoken choice");
            Assert(JournalLines().Skip(offset).SequenceEqual([startByVoice ? "chose 2" : "chose 1"]),
                "wrong item " + host.LastMessage);
            provider.Verify(2);
            await audio.End();
        }
    }

    static async Task Clarifications()
    {
        host.Configure(host.Options with { Tools = [Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Automatic, 110, 0), Cloud = new() });
        var registered = new float[Speakers.Dimension];
        registered[7] = 1;
        var stranger = new float[Speakers.Dimension];
        stranger[8] = 1;
        var id = host.Voices.Save("Участник", [registered, registered, registered]);
        foreach (var display in Display.All())
        {
            host.Switch(display);
            foreach (var trial in new[] { "text", "voice", "dictate", "stranger", "unseen", "replace",
                "click", "again", "two", "answer", "declined", "never-approve", "stop", "end", "unrelated",
                "changed", "excluded", "before-consent", "after-stop", "handed-back" })
                await Clarify(trial, registered, stranger);
        }
        host.Voices.Delete(id);
        host.Command(LocalCommand.End);
    }

    static async Task Clarify(string trial, float[] registered, float[] stranger)
    {
        await Scene(0x805d, 0, "player ready");
        string target = trial == "voice" ? Bay : Garden;
        bool answered = trial is not ("changed" or "excluded" or "stop" or "end" or "unrelated" or "unseen");
        bool consent = trial is "text" or "voice" or "dictate" or "stranger" or "declined" or "never-approve" or
            "before-consent" or "after-stop" or "handed-back";
        bool perform = trial is "text" or "voice" or "dictate" or "stranger" or "handed-back";
        int start = events.Count, offset = JournalLines().Length;
        void Say(string words, bool foreign = false) => host.OnSpeech(new("utterance", Text: words,
            Start: Environment.TickCount64, Embedding: foreign ? stranger : registered, Words: [], Final: true));
        Reply NotAChoice(PromptSnapshot q)
        {
            Assert(q.Screen.Length == 0 && q.Choices.Length == 0 && !q.HasMedia && q.Request != ChoiceGoal,
                "disclosed a stale window or reused the question");
            // Merely listing a tool gives no permission to use it. Explicitly
            // attempt to revive the old selection after the question expired.
            return SingleControl("select", Garden, "");
        }
        var turns = new List<Func<PromptSnapshot, Reply>> { AskWhich };
        if (answered) turns.Add(q => ResolveWhich(q, target, trial));
        else if (trial is not ("changed" or "excluded")) turns.Add(NotAChoice);
        using var provider = new ScriptedPlanner([.. turns]);
        host.Activate();
        if (trial == "dictate") Say(ChoiceGoal);
        else host.Submit(ChoiceGoal);
        await Until(() => !host.Control.Running || host.Pending != null, "question");
        var task = host.LastTaskId;
        Assert(task != null && host.Pending == null && events.Skip(start).Count(e => e.Event == "choice-offered") == 1,
            "no visible question " + host.LastMessage);

        if (trial == "changed") await Scene(0x8069, 0, "laboratory 0", 613);
        if (trial == "excluded") host.Protection.Ignore(new(ExclusionType.Application, fixture.ProcessName));
        if (trial == "stop") host.Command(LocalCommand.Stop);
        if (trial == "end") host.Command(LocalCommand.End);
        if (trial == "unrelated") host.Submit("Который час?");
        if (trial == "stranger")
        {
            Say(Bay, true);
            Assert(!host.Control.Running && provider.Requests.Count == 1, "foreign voice resolved a question");
        }
        if (trial == "voice") Say(target + ".");
        else host.Submit(trial == "unseen" ? "Северный берег" : target);
        await Until(() => !host.Control.Running || host.Pending != null, "answer " + trial);
        Assert(consent == (host.Pending != null), $"approval {trial} · {host.LastMessage}");
        if (host.Pending is { } pending)
        {
            Assert(host.LastMessage!.Contains(target) && pending.Items.Count == 1 && host.LastTaskId == task,
                "review lost the selected target");
            if (trial == "never-approve") Say(host.Options.Consent.Phrase(pending.Risk, host.Options.Name), true);
            if (trial == "before-consent") await Scene(0x8069, 0, "laboratory 0", 610);
            if (trial == "after-stop") host.Command(LocalCommand.Stop);
            if (trial == "handed-back") host.Control.HumanInput();
            Assert(!JournalLines().Skip(offset).Any(l => l.StartsWith("chose ")), "input before consent");
            host.Respond(pending.Id, trial is not ("declined" or "never-approve"));
            if (trial == "handed-back") host.Command(LocalCommand.Grant);
            await Until(() => !host.Control.Running, "choice approval " + trial);
        }
        provider.Verify(turns.Count);
        if (trial is "end" or "stop" or "unrelated" or "unseen") Assert(host.LastTaskId != task, "retained question");
        await Task.Delay(80);
        var actions = JournalLines().Skip(offset).Where(l => l.StartsWith("chose ") || l.StartsWith("unexpected ")).ToArray();
        Console.WriteLine($"Clarification {trial} · {actions.Length} actions · {host.LastMessage}");
        Assert((perform ? actions.SequenceEqual([target == Bay ? "chose 2" : "chose 1"]) : actions.Length == 0) &&
            events.Skip(start).Any(e => e.Event == "task-verified") == perform, "unexpected response " + trial);
        host.Protection.End();
        host.Command(LocalCommand.End);
        Console.WriteLine($"Clarification {trial} PASS");
    }
}
