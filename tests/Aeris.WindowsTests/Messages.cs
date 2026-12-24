using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Messages()
    {
        host.Switch(Display.All()[0]);
        var settings = host.Options with { Tools = [Tool.Input, Tool.Integration, Tool.Automation],
            Transfer = new(Transfer.Warn, 200, 200), Exclusions = [] };
        float[][] people = Enumerable.Range(4, 3).Select(i =>
        {
            var vector = new float[Speakers.Dimension];
            vector[i] = 1;
            return vector;
        }).ToArray();
        var ids = people.Take(2).Select(v => host.Voices.Save("Пример", [v, v, v])).ToArray();
        void Say(string phrase, int i = 0) => host.OnSpeech(new("utterance", Text: phrase,
            Start: Environment.TickCount64, Embedding: people[i], Words: [], Final: true));
        const string click = "Нажми Отправить сообщение";
        async Task<Review> Offered(Guid? earlier = null)
        {
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != earlier, "message prompt");
            await Task.Delay(55);
            Assert(host.Pending is { Risk: Risk.Significant }, "no standard risk " + host.LastMessage);
            return host.Pending!;
        }
        async Task Change(int i)
        {
            PostMessageW(handle, 0x805a, i, 0);
            await Until(() => Last == "chat changed " + i, "chat change");
        }
        async Task Finish() => await Until(() => !host.Control.Running, "finish text");
        foreach (var (byRisk, speaker, mode) in new[] { (false, 0, 0), (true, 1, 0), (true, 0, 1) })
        {
            host.Configure(settings with { Consent = new(byRisk, "Отправляй", "Отправляй") });
            await Scene(0x8062, mode, "text-chat " + mode);
            host.Activate();
            int first = JournalLines().Length;
            int Count() => JournalLines().Skip(first).Count(l => l.StartsWith("text-received "));
            Say(click);
            var prompt = await Offered();
            Assert(prompt.Items[0].Payload.Contains("Ирина") && prompt.Items[0].Payload.Contains("пятницу"), "preview");
            string original = host.LastMessage!;
            var job = host.LastTaskId;
            Say("Который час?", 2);
            Assert(host.LastMessage == original, "answered another voice during request");
            Say(host.Options.Name + ", который час?", 1);
            Assert(Count() == 0 && host.LastTaskId == job && host.Pending?.Id == prompt.Id &&
                host.LastMessage!.StartsWith("Сейчас") && host.LastMessage.Contains("Ирина"), "side question consumed the offer");
            Say("Сколько потратили за день?");
            await Until(() => host.LastMessage!.Contains("Запросов"), "cost question during approval");
            Assert(Count() == 0 && host.LastTaskId == job && host.Pending?.Id == prompt.Id &&
                host.LastMessage!.Contains("Ирина"), "cost question replaced the offer");
            host.Submit("Отправляй");
            Assert(Count() == 0 && host.Pending?.Id == prompt.Id && host.Panel.ConsentHint.Text.Contains("«Отправляй»"),
                "typed consent became a new command");
            Say("Отправляй", 2);
            Say("Да", 1);
            await Task.Delay(150);
            Assert(host.Pending?.Id == prompt.Id && Count() == 0, "unauthorized send");
            Say(host.Options.Name + ", не отправляй", 1);
            await Finish();
            await Task.Delay(100);
            Say("Отправляй", speaker);
            host.Respond(prompt.Id, true);
            await Task.Delay(160);
            Assert(Count() == 0 && !host.Control.Running && host.Pending == null, "pending after prohibition");
            Assert(!host.Panel.ConsentHint.IsVisible && host.Panel.ReviewHeading.Text.Length == 0, "stale prompt");
            Say(click);
            await Offered(prompt.Id);
            Say(byRisk ? host.Options.Name + ", нет." : "Отказ.", speaker);
            await Finish();
            Assert(Count() == 0, "declined text");
            Say(click);
            prompt = await Offered();
            long start = Environment.TickCount64;
            host.OnSpeech(new("onset", Start: start));
            host.OnSpeech(new("onset", Start: start + 1));
            host.OnSpeech(new("utterance", Start: start, Text: "Отправляй", Final: true,
                Embedding: people[speaker], Words: []));
            await Task.Delay(260);
            Assert(Count() == 0 && host.Pending?.Id == prompt.Id && host.Pending.Pending,
                "accepted a superseded spoken approval");
            host.OnSpeech(new("utterance", Start: start + 1, Text: "Не отправляй", Final: true,
                Embedding: people[speaker], Words: []));
            await Finish();
            await Task.Delay(65);
            host.Respond(prompt.Id, true);
            Assert(Count() == 0 && host.Pending == null && !host.Control.Running, "late consent after interruption");
            Say(click);
            await Offered();
            Say("Отправляй", speaker);
            await Until(() => host.Marker.IsVisible && host.Pending == null, "approval before dispatch");
            start = Environment.TickCount64;
            host.OnSpeech(new("onset", Start: start));
            await Task.Delay(825);
            Assert(Count() == 0 && host.Control.Running, "dispatched while hearing a withdrawal");
            if (mode == 1) host.OnSpeech(new("error", Source: "recognizer"));
            else host.OnSpeech(new("utterance", Start: start, Text: byRisk ? "Не отправляй" : "Нет", Final: true,
                Embedding: people[speaker], Words: []));
            await Finish();
            await Task.Delay(90);
            Assert(Count() == 0, "dispatched after withdrawal");
            Say(click);
            prompt = await Offered();
            Say("Отправляй", speaker);
            await Until(() => host.Marker.IsVisible && host.Pending == null, "approval before address correction");
            start = Environment.TickCount64;
            host.OnSpeech(new("onset", Start: start));
            await Change(1);
            await Task.Delay(300);
            Assert(Count() == 0 && host.Control.Running && host.Pending == null, "retried during correction");
            host.OnSpeech(new("noise", Start: start));
            var revised = await Offered(prompt.Id);
            Assert(Count() == 0 && revised.Items[0].Payload.Contains("Вера"), "recipient binding");
            await Change(4);
            Say("Отправляй", speaker);
            var text = await Offered(revised.Id);
            Assert(Count() == 0 && text.Items[0].Payload.Contains("четверг"), "message binding");
            Say("Отправляй", speaker);
            await Finish();
            Assert(Count() == 1 && Last == "text-received Вера Срок перенесён на четверг.", "wrong recipient or body");
            Assert(host.LastMessage!.Contains(mode == 0 ? "доставлено" : "Не удалось проверить"), "ack " + host.LastMessage);
            Say(click);
            await Finish();
            Assert(Count() == 1 && host.LastMessage!.Contains("уже передана"), "repeated after dispatch");
            host.Command(LocalCommand.End);
            Console.WriteLine($"Message PASS: byRisk={byRisk} speaker={speaker} receipt={mode == 0}");
        }
        foreach (var mode in new[] { 3, 4 })
        {
            await Scene(0x8062, mode, "text-chat " + mode);
            host.Activate();
            int first = JournalLines().Length;
            Say(click);
            await Until(() => host.Pending != null || !host.Control.Running, "incomplete send");
            Assert(host.Pending == null && host.LastMessage!.Contains("адресата") && JournalLines().Length == first,
                "undisclosed recipient or contents: " + host.LastMessage);
            host.Command(LocalCommand.End);
        }
        await Scene(0x8062, 2, "text-chat 2");
        host.Activate();
        Say(click);
        await Until(() => host.Pending != null || !host.Control.Running, "hidden attachment");
        Assert(host.Pending is { Risk: Risk.High }, "attachment downgraded");
        var old = host.Pending!.Id;
        var app = host.Workspace.Identify(handle)!;
        var oldTime = Environment.TickCount64;
        Say(host.Options.Name + ", игнорируй это окно до конца сеанса.");
        await Until(() => !host.Control.Running, "privacy while awaiting approval");
        host.Respond(old, true);
        Assert(host.Pending == null && !host.Workspace.Visible(app) && Last == "text-chat 2",
            "privacy deferred until after approval");
        host.OnSpeech(new("utterance", Text: "Верни это окно", Start: oldTime,
            Embedding: people[0], Words: [], Final: true));
        Assert(!host.Workspace.Visible(app), "stale recognition revoked the exclusion");
        await Task.Delay(55);
        Say("Верни это окно");
        Assert(host.Workspace.Visible(app), "restore after approval");
        Console.WriteLine("Consent dialog PASS: questions kept the offer, denial and exclusion revoked it");
        host.Command(LocalCommand.Stop);
        host.Command(LocalCommand.End);
        foreach (var id in ids) host.Voices.Delete(id);
    }
}
