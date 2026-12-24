using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task DirectCommands()
    {
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Automation], Consent = new(),
            Transfer = new(Transfer.Warn, 250, 200) });
        var registered = new float[Speakers.Dimension];
        registered[4] = 1;
        var id = host.Voices.Save("Прослушивание", [registered, registered, registered]);
        await Scene(0x805d, 0, "player ready");
        using var model = ScriptedPlanner.FromScreen(
            Execute("select", "Зимний сад"),
            Execute("select", "Северный берег", previous: "Зимний сад"),
            Execute("click", "Воспроизвести", "Сейчас играет"),
            Execute("check", "Сейчас играет · Утро"),
            Execute("click", "Следующий трек", "Сейчас играет"),
            Execute("click", "Пауза", "На паузе"),
            Execute("select", "Зимний сад", previous: "Северный берег"),
            Execute("click", "Открыть отчёт", "Отчёт открыт"),
            ForgottenReference);
        int begin = JournalLines().Length;
        string[] Entries() => JournalLines().Skip(begin).ToArray();
        void Say(string text) => host.OnSpeech(new("utterance", Text: text, Start: Environment.TickCount64,
            Embedding: registered, Words: [], Final: true));
        async Task<string> Done()
        {
            await Until(() => !host.Control.Running || host.Pending != null, "direct command");
            var result = host.LastMessage ?? "";
            Console.WriteLine("Direct result " + result.Split('\n')[0]);
            return result;
        }

        Say(host.Options.Name + ", открой второй вариант");
        Assert((await Done()).Contains("Зимний сад") && Last == "chose 1", "second");
        host.Submit("Вернись к предыдущему");
        Assert((await Done()).Contains("Северный берег") && Last == "chose 0", "previous");
        int spoken = events.Count(e => e.Event == "speech-request");
        Say("Включи музыку");
        Assert((await Done()).Contains("Утро") && Last == "player True 0", "play");
        Say("Включи музыку");
        Assert((await Done()).Contains("Уже выполнено") && Last == "player True 0", "duplicate play");
        Say("Следующий трек");
        await Until(() => Last == "track requested" || !host.Control.Running, "next dispatched");
        var task = host.LastTaskId;
        Say("Который час?");
        Assert(host.Control.Running && host.LastMessage!.StartsWith("Сейчас ") && host.LastTaskId == task, "lost side question");
        Assert((await Done()).Contains("Вечер") && Last == "player True 1", "lost track");
        Assert(host.Panel.Reply.Text.StartsWith("Сейчас ") && host.Panel.Reply.Text.Contains("Вечер"), "side answer disappeared");
        long began = 0;
        void Onset(string stage)
        {
            if (stage != "verified") return;
            began = Environment.TickCount64;
            host.OnSpeech(new("onset", Start: began));
        }
        host.Trace += Onset;
        try
        {
            Say("Поставь музыку на паузу");
            Assert((await Done()).Contains("На паузе") && Last == "player False 1", "player pause");
        }
        finally { host.Trace -= Onset; }
        Assert(began != 0, "missing event");
        host.OnSpeech(new("utterance", Text: "Который час?", Start: began, Embedding: registered, Words: [], Final: true));
        Assert(host.Panel.Reply.Text.StartsWith("Сейчас ") && host.Panel.Reply.Text.Contains("На паузе"),
            "lost result before transcription " + host.Panel.Reply.Text);
        Say("Который час?");
        Assert(!host.Panel.Reply.Text.Contains("На паузе"), "stale result shown twice");
        Assert(events.Count(e => e.Event == "speech-request") - spoken == 0, "unexpected report");
        Say("Открой тот вариант");
        Assert((await Done()).Contains("Зимний сад") && Last == "chose 1", "lost session reference");
        Say("Открой отчёт");
        Assert((await Done()).Contains("Отчёт открыт") && Last == "opened report", "report");
        Say("Нажми Отправить файл");
        await Until(() => host.Pending != null || !host.Control.Running, "send prompt");
        Assert(host.Pending is { Risk: Risk.High } && Last == "opened report", "unguarded send");
        Say("Не слушай");
        Say("Открой отчёт");
        Assert(host.Muted && host.Pending != null, "muted input");
        Say(host.Options.Commands[LocalCommand.Stop]);
        Assert(!host.Control.Running && host.Pending == null && host.Muted, "muted stop");
        await Task.Delay(150);
        int start = events.Count;
        Say("Открой отчёт");
        Assert(events.Count == start && !host.Control.Running && host.Muted, "accepted while muted");
        Say("Слушай");
        Assert(!host.Muted, "wake");
        Say("Отбой");
        await Task.Delay(120);
        Say(host.Options.Name + ", открой тот вариант");
        Assert((await Done()).Contains("нет такой ссылки") && Last == "opened report", "leaked reference");
        Assert(Entries().SequenceEqual(["chose 1", "chose 0", "player True 0", "track requested", "player True 1",
            "player False 1", "chose 1", "opened report"]), "incorrect journal");
        host.Command(LocalCommand.End);
        host.Voices.Delete(id);
        model.Verify(9);
        Console.WriteLine("Direct PASS: second, previous, remembered, ended, media and side question, report, mute and stop");
    }
}
