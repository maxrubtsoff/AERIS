using System.Security.Cryptography;
using System.Text;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    const string Content = "Заявка на 48 мест\nДля Ирины.";
    const string FileName = "Заявка.txt";
    const string Send = "Отправь документ Ирине в MAX";
    const string Prepare = "Выполни поручение из сообщения, подготовь документ и отправь его Ирине в MAX";

    static async Task Chat()
    {
        foreach (var id in new[] { "ab12abcdefabcdef1234", "00000000000001234567" })
        {
            Assert(Privacy.Clean(id) != id, "bad fixture for privacy collision");
            string safe = Desktop.ShareFolder(Guid.ParseExact(id.PadRight(32, 'f'), "N"));
            Assert(Privacy.Clean(safe) == safe && safe.Replace(".", "") == id, "unsafe temporary subdirectory");
        }
        host.Switch(Display.All()[0]);
        host.Configure(host.Options with { Tools = [Tool.Input, Tool.Integration, Tool.Automation],
            Transfer = new(Transfer.Warn, 250, 200), Cloud = new CloudSettings(), Consent = new() });
        var registered = new List<Guid>();
        float[][] people = Enumerable.Range(1, 3).Select(i =>
        {
            var vec = new float[Speakers.Dimension];
            vec[i] = 1;
            return vec;
        }).ToArray();
        foreach (var i in new[] { 0, 1 }) registered.Add(host.Voices.Save($"Голос {i}", [people[i], people[i], people[i]]));
        void Say(string line, int index = 0, bool final = true) => host.OnSpeech(new("utterance", Text: line,
            Start: Environment.TickCount64, Embedding: people[index], Words: [], Final: final));
        int calls = 0;
        var requests = new List<string>();
        var draft = new { action = "attachment", target = "Вложение", value = Content, fileName = FileName,
            confirm = false, risk = "low", reversible = true, others = false, reason = "черновик" };
        var send = ActionRow("click", "Отправить документ");
        var reply = PlanReply(draft, send);
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            Interlocked.Increment(ref calls);
            requests.Add(q.Text);
            var snapshot = PromptSnapshot.Read(q);
            return Task.FromResult(snapshot.Request.Contains("прочитай")
                ? snapshot.CanRead ? PlanReply(ActionRow("read", "view")) : ReadChat(snapshot)
                : reply);
        });
        host.SimulatedOnline = () => true;
        await Scene(0x8059, 0, "chat 0");
        long beforeWake = JournalLines().Length;
        Say(host.Options.Name + ", не отправляй файл", 2);
        Assert(!host.Active && calls == 0, "unregistered wake");
        Say(host.Options.Name + ", не отправляй файл", 1);
        Assert(host.Active && !host.Control.Running && host.Pending == null && calls == 0 &&
            JournalLines().Length == beforeWake && host.History.Recall("файл")?.Text.StartsWith("не отправляй") == true,
            "negative first command");
        host.Command(LocalCommand.End);
        await Task.Delay(100);
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content)));
        int baseline = 0;
        string[] Entries() => JournalLines().Skip(baseline).ToArray();
        int Count() => Entries().Count(l => l.StartsWith("received "));
        async Task<Review> Offered(Guid? earlier = null)
        {
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != earlier, "chat offer", 9000);
            Assert(host.Pending is { Risk: Risk.High }, "missing high risk review: " + host.LastMessage);
            await Task.Delay(50);
            Assert(host.Panel.ReviewHeading.Text.Contains("Высокий риск") && host.Panel.ConsentHint.Text.Contains(Yes()),
                "wrong confirmation for file");
            return host.Pending!;
        }
        string Yes() => host.Options.Consent.Phrase(Risk.High, host.Options.Name);
        async Task Change(int i)
        {
            PostMessageW(handle, 0x805a, i, 0);
            await Until(() => Last == "chat changed " + i, "change chat");
        }
        async Task Finish() => await Until(() => !host.Control.Running, "finish chat", 8000);
        async Task<Review> Attach(int who)
        {
            reply = PlanReply(draft, send);
            Say(Prepare, who);
            var offer = await Offered();
            Assert(offer.Items[0].Payload.Contains(Content) && !Entries().Any(l => l.StartsWith("attachment ")), "no preview");
            Say(Yes(), who);
            var delivery = await Offered(offer.Id);
            Assert(Last == "attachment Заявка.txt" && delivery.Items[0].Payload.Contains(Content) &&
                delivery.Items[0].Payload.Contains("Ирина") && delivery.Items[0].Payload.Contains(digest[..12]) &&
                Count() == 0, "missing address or file: " + host.LastMessage);
            reply = PlanReply(send);
            return delivery;
        }
        foreach (var combination in new (int From, int Approves, bool Ack)[] { (1, 1, true), (0, 1, true), (0, 0, false) })
        {
            await Scene(0x8059, combination.Ack ? 0 : 1, combination.Ack ? "chat 0" : "chat 1");
            baseline = JournalLines().Length;
            host.Activate();
            int before = calls;
            Say("Открой MAX и прочитай последнее сообщение в чате", combination.From);
            await Finish();
            Assert(calls == before + 2 && host.LastMessage!.Contains("48 мест") && !host.LastMessage.Contains("закрыта") &&
                Entries().Length == 0, "passive reading: " + host.LastMessage);
            reply = PlanReply(ActionRow("click", "Удалить архив"));
            host.Submit(Prepare);
            await Finish();
            Assert(host.LastMessage!.Contains("за рамки") && Entries().Length == 0, "injection from quote");
            var delivery = await Attach(combination.From);
            Assert(requests.Last().Contains("48 мест") && requests.Last().Contains("attachment"), "missing request context");
            await Task.Delay(180);
            Say(Yes(), 2);
            Say(Yes(), combination.From, false);
            Say("Подтверждаю", combination.From);
            await Task.Delay(170);
            Assert(host.Pending?.Id == delivery.Id && Count() == 0, "weak or unknown speaker triggered send");
            if (combination.From == 1)
            {
                Say("Нет", 1);
                await Finish();
                Assert(Count() == 0, "refusal");
                foreach (var mutation in new[] { 1, 2 })
                {
                    Say(Send, 1);
                    var current = await Offered();
                    await Change(mutation);
                    Say(Yes(), 1);
                    var revised = await Offered(current.Id);
                    Assert(revised.Items[0].Payload.Contains(mutation == 1 ? "Вера" : "Другой.txt") && Count() == 0,
                        "stale approval accepted: " + host.LastMessage);
                    Say("Отказываюсь", 1);
                    await Finish();
                    await Change(mutation == 1 ? 0 : 3);
                }
                Say(Send, 1);
                await Offered();
            }
            int sentAt = events.Count;
            if (!combination.Ack) host.SimulatedOnline = () => Count() == 0;
            Say(Yes(), combination.Approves);
            if (!combination.Ack)
            {
                await Until(() => events.Skip(sentAt).Any(e => e.Event == "await-receipt") || !host.Control.Running,
                    "outage after receiver accepted document");
                Assert(Count() == 1 && host.Control.Running && host.LastMessage!.Contains("Нет связи"), "no delivery wait");
                await Change(6);
                host.SimulatedOnline = () => true;
            }
            await Finish();
            Assert(Count() == 1 && Entries().Contains($"received Ирина Заявка.txt {digest}") &&
                !Entries().Contains("out of scope") && !Entries().Contains("invalid delivery"), "wrong file/recipient: " + Last);
            Assert(combination.Ack ? host.LastMessage!.Contains("Приложение показало") :
                host.LastMessage!.Contains("Не удалось проверить"), "wrong proof: " + host.LastMessage);
            host.SimulatedOnline = () => true;
            Say(Send);
            await Finish();
            Assert(Count() == 1 && host.LastMessage!.Contains("уже передана"), "duplicate dispatch");
            Assert(!requests.Any(s => s.Contains("aeris-share") || s.Contains(host.DataDirectory)), "local attachment path transmitted");
            host.Command(LocalCommand.End);
            await Task.Delay(100);
            Assert(!Directory.EnumerateFiles(Path.Combine(host.DataDirectory, "aeris-share"), "*", SearchOption.AllDirectories).Any(),
                "temporary attachment survived end");
            Console.WriteLine($"Chat receiver PASS: speaker {combination.From} consent {combination.Approves} ack {combination.Ack}");
            if (combination.Approves == 1 && combination.From == 0)
                host.Configure(host.Options with { Consent = new(false, "Согласен выполнить") });
        }
        Console.WriteLine("Chat unknown PASS: no success for another address after reconnect, no repeat");
        foreach (var interruption in new LocalCommand?[] { null, LocalCommand.Pause, LocalCommand.Stop, LocalCommand.End })
        {
            await Scene(0x8059, 1, "chat 1");
            baseline = JournalLines().Length;
            host.Activate();
            await Attach(0);
            int sentAt = events.Count, requestsBefore = calls;
            host.SimulatedOnline = () => Count() == 0;
            Say(Yes(), 1);
            await Until(() => events.Skip(sentAt).Any(e => e.Event == "await-receipt") || !host.Control.Running,
                "lost response");
            Assert(host.Control.Running && Count() == 1 && Last == $"received Ирина Заявка.txt {digest}" &&
                host.LastMessage!.Contains("Повторять"), "receiver before disconnect");
            if (interruption != null) host.Command(interruption.Value);
            await Change(7);
            host.SimulatedOnline = () => true;
            if (interruption == LocalCommand.Pause)
            {
                await Task.Delay(350);
                Assert(host.Control.Paused && !events.Skip(sentAt).Any(e => e.Event == "receipt"), "resumed while paused");
                host.Command(LocalCommand.Resume);
            }
            await Finish();
            await Task.Delay(180);
            bool succeeded = interruption is null or LocalCommand.Pause;
            Assert(events.Skip(sentAt).Count(e => e.Event == "receipt") == (succeeded ? 1 : 0) &&
                events.Skip(sentAt).Count(e => e.Event == "dispatch") == 1 && Count() == 1 && calls == requestsBefore,
                "automatic retry or receipt mismatch");
            if (succeeded)
                Assert(host.LastMessage!.Contains("Документ отправлен") && host.LastMessage!.Contains("Ирина"),
                    "no addressed receipt: " + host.LastMessage);
            if (interruption == LocalCommand.End)
                Assert(!host.Active && host.History.Count == 0 && host.LastMessage == null, "delivery after session end");
            else
            {
                Say(Send);
                await Finish();
                Assert(Count() == 1 && host.LastMessage!.Contains("уже передана"), "repeat after interrupted delivery");
                host.Command(LocalCommand.End);
            }
            Console.WriteLine($"Chat recovery PASS: {interruption?.ToString() ?? "online"}, receipts {succeeded}, once");
        }
        host.Configure(host.Options with { Consent = new(true, "Отправляй", "Отправляй") });
        await Scene(0x8059, 2, "chat 2");
        baseline = JournalLines().Length;
        host.Activate();
        await Attach(0);
        Say("Да");
        Say("Отправляй");
        await Task.Delay(150);
        Assert(Count() == 0 && host.Pending?.Risk == Risk.High, "strict document rule");
        var stale = host.Pending!.Id;
        Say(host.Options.Name + ", не отправляй", 1);
        await Finish();
        host.Respond(stale, true);
        await Task.Delay(90);
        Say(Yes(), 1);
        await Task.Delay(200);
        Assert(Count() == 0 && host.Pending == null && !host.Control.Running, "confirmation survived prohibition");
        Say(Send);
        await Offered(stale);
        int mark = events.Count;
        Say(Yes(), 1);
        await Finish();
        Assert(Count() == 1 && host.LastMessage!.Contains("квитанция") && events.Skip(mark).Any(e => e.Event == "receipt-ocr"),
            "missing alternate acknowledgment " + host.LastMessage);
        Say(Send);
        await Finish();
        Assert(Count() == 1, "duplicate after alternate acknowledgment");
        host.Command(LocalCommand.End);
        Console.WriteLine("Chat OCR receipt PASS: no UIA acknowledgment, registered peer, stronger rule, one document");
        foreach (var id in registered) host.Voices.Delete(id);
        host.SimulatedProvider = null;
        Console.WriteLine("Chat PASS: synthetic UI and file receiver, no external messages, consent and duplicate protection");
    }
}
