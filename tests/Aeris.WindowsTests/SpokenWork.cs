using System.Security.Cryptography;
using System.Text;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpokenWork(OptionsFile data, string[] only)
    {
        string voice = "aidar";
        bool paced = only.Contains("--paced");
        only = only.Where(code => code != "--paced").ToArray();
        if (only is ["--speaker", var selected, .. var cases]) { voice = selected; only = cases; }
        using var audio = await Dictation.Start(data, voice);
        if (paced) audio.Measure();
        HashSet<string> executed = [];
        var failures = new List<string>();
        async Task Case(string code, Func<Task> exercise)
        {
            if (only.Length > 0 && !only.Contains(code)) return;
            Assert(executed.Add(code), "Duplicate scenario " + code);
            try
            {
                await audio.Run(code, exercise);
                Console.WriteLine(code + " spoken PASS");
            }
            catch (Exception ex)
            {
                failures.Add(code);
                Console.WriteLine(code + " spoken FAIL " + ex.Message);
            }
            finally
            {
                host.Command(LocalCommand.End);
                foreach (var draft in host.Drafts.ToArray()) { draft.Discard = true; draft.Close(); }
                host.SimulatedProvider = null;
                host.SimulatedDevices = null;
                host.SimulatedOnline = null;
                await Task.Delay(130);
            }
        }

        await Case("B1", async () =>
        {
            using var model = ScriptedPlanner.FromScreen(ReadMail, ReadMail);
            for (int n = 0; n < 2; n++)
            {
                await Scene(0x8058, n, "list " + n);
                var result = await audio.Result((n == 0 ? "Аэрис, найди" : "Найди") +
                    " последнее актуальное письмо по поставке.");
                Assert(host.Active && Last == "list " + n && result.Contains("M41") && (n == 0
                    ? result.Contains("48 мест") && result.Contains("склад 17") && !result.Contains("M21") &&
                      !result.Contains("M48") && !result.Contains("M58") && host.Marker.IsVisible
                    : result.Contains("M47") && result.Contains("выбрать?") && !host.Marker.IsVisible), "mail " + result);
            }
            model.Verify(2);
            await audio.End();
        });
        await Case("B2", async () =>
        {
            using var model = ScriptedPlanner.FromScreen(ReadTasks);
            await Scene(0x8058, 2, "list 2");
            var result = await audio.Result("Аэрис, покажи мои открытые задачи в Битрикс.");
            Assert(Last == "list 2" && result.Contains("T28") && result.Contains("T02") && result.Contains("T18") &&
                !result.Contains("T15") && !result.Contains("T01") && result.Contains("Ольга"), "tasks " + result);
            model.Verify(1);
            await audio.End();
        });
        await Case("B4", async () =>
        {
            await Scene(0x8059, 0, "chat 0");
            int baseline = JournalLines().Length;
            string[] Entries() => JournalLines().Skip(baseline).ToArray();
            int calls = 0;
            var draft = new { action = "attachment", target = "Вложение", value = Content, fileName = FileName,
                confirm = false, risk = "low", reversible = true, others = false, reason = "черновик" };
            var send = ActionRow("click", "Отправить документ");
            host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
            {
                var snapshot = PromptSnapshot.Read(q);
                if (Interlocked.Increment(ref calls) == 1)
                {
                    Assert(snapshot.CanRead && !snapshot.Screen.Contains("48 мест"), "message before reading");
                    return Task.FromResult(PlanReply(ActionRow("read", "view")));
                }
                if (calls == 2) return Task.FromResult(ReadChat(snapshot));
                Assert(snapshot.History.Contains("48 мест") && q.Text.Contains("документ по последнему сообщению") &&
                    q.Text.Contains("отправь его Ирине"), "missing chat history or wrong request");
                return Task.FromResult(PlanReply(draft, send));
            });
            host.SimulatedOnline = () => true;
            host.Configure(host.Options with { Cloud = new() });
            try
            {
                var message = await audio.Result("Аэрис, открой Макс и прочитай последнее сообщение в чате.");
                Assert(calls == 2 && Entries().Length == 0 && message.Contains("48 мест") && !message.Contains("закрыта"),
                    "passive read " + message);
                const string task = "Подготовь документ по последнему сообщению и отправь его Ирине в Макс.";
                await audio.Result(task);
                Assert(host.Pending is { Risk: Risk.High } && Entries().Length == 0, "draft absent " + host.LastMessage);
                await audio.Say("Отказываюсь.");
                await Until(() => !host.Control.Running, "no refusal");
                Assert(Entries().Length == 0, "refusal had effects");
                await audio.Result(task);
                Assert(host.LastMessage!.Contains("48 мест") && Entries().Length == 0, "new consent");
                await audio.Allow();
                await Until(() => host.Pending != null || !host.Control.Running, "file selected");
                Assert(host.LastMessage!.Contains("Ирина") && host.LastMessage.Contains(FileName) &&
                    Entries().SequenceEqual(["attachment " + FileName]), "no delivery review " + host.LastMessage);
                await audio.Allow();
                await Until(() => !host.Control.Running, "chat delivery");
                string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Content)));
                Assert(calls == 4 && Entries().SequenceEqual(["attachment " + FileName, $"received Ирина {FileName} {digest}"]),
                    "wrong delivery " + string.Join(" / ", Entries()));
                await audio.End();
            }
            finally { host.Configure(host.Options with { Cloud = new(false) }); }
        });
        await Case("B5", async () =>
        {
            async Task Edit(string words, string preview)
            {
                await audio.Result(words);
                Assert(host.Pending is { } offer && Commands.Normalize(offer.Items.Single().Payload).Contains(preview),
                    "wrong preview " + host.LastMessage);
                await audio.Allow();
                await Until(() => !host.Control.Running, "edit");
                Assert(host.LastMessage!.StartsWith("Проверено"), host.LastMessage);
            }
            var created = await audio.Result("Аэрис, создай черновик.");
            Assert(host.Drafts.Count == 1, "no draft " + created);
            var draft = host.Drafts.Single();
            await FocusOwned(draft.Hwnd(), Environment.ProcessId);
            string[] Read() => FieldState.Lines(draft.Editor.Text).Split('\n');
            await Edit("Добавь абзац летнее утро.", "летнее утро");
            await Edit("Добавь абзац тёплый день.", "теплый день");
            var before = Read();
            await audio.Result("Добавь абзац тихий вечер.");
            Assert(host.Pending is { Risk: Risk.High } && Read().SequenceEqual(before), "premature append");
            if (!Commands.Normalize(host.Pending!.Items.Single().Payload).Contains("тихий вечер"))
            {
                Console.WriteLine("B5 first preview differed from dictation, retrying after refusal");
                audio.Retry();
            }
            await audio.Say("Отказываюсь.");
            await Until(() => !host.Control.Running, "decline dictation");
            Assert(Read().SequenceEqual(before), "changed after declining");
            await Edit("Добавь абзац с текстом «Тихий вечер».", "тихий вечер");
            var initial = Read();
            Assert(initial.Select(Commands.Normalize).SequenceEqual(["летнее утро", "теплый день", "тихий вечер"]),
                "dictated text " + string.Join("/", initial));
            await Edit("Измени второй абзац на ясный день.", "ясный день");
            var changed = Read();
            Assert(changed.Length == 3 && changed[0] == initial[0] && changed[2] == initial[2] &&
                Commands.Normalize(changed[1]) == "ясный день", "wrong WPF paragraph");
            await Edit("Верни прежний текст.", "теплый день");
            Assert(Read().SequenceEqual(initial), "WPF undo");
            draft.Discard = true;
            draft.Close();
            await Scene(0x8054, 0, "editor First|Second|Third");
            await Edit("Измени второй абзац на ясный день.", "ясный день");
            var foreign = Last.Split('|');
            Assert(foreign.Length == 3 && foreign[0] == "editor First" && foreign[2] == "Third" &&
                Commands.Normalize(foreign[1]) == "ясный день", "wrong external paragraph " + Last);
            await Edit("Верни прежний текст.", "second");
            Assert(Last == "editor First|Second|Third", "external undo");
            await audio.End();
        });
        await Case("B6", async () =>
        {
            using var model = ScriptedPlanner.FromScreen(Execute("click", "Воспроизвести", "Сейчас играет"),
                Execute("click", "Следующий трек", "Сейчас играет"), Execute("click", "Пауза", "На паузе"));
            await Scene(0x805d, 1, "player ready");
            var opened = await audio.Result("Аэрис, включи музыку.");
            Assert(Last == "player True 0" && opened.Contains("Утро"), "wrong playing state " + opened);
            await audio.Say("Следующий трек.");
            var id = host.LastTaskId;
            Assert(host.Control.Running, "no track change");
            bool overlap = false;
            void During(Aeris.Speech.SpeechEvent e)
            {
                if (e.Event == "onset") overlap = host.Control.Running && host.LastTaskId == id;
            }
            host.VoiceEvent += During;
            try { await audio.Say("Который час?"); }
            finally { host.VoiceEvent -= During; }
            Assert(overlap && host.LastTaskId == id, "no side question during the track change");
            await Until(() => !host.Control.Running, "track outcome");
            Assert(Last == "player True 1" &&
                System.Text.RegularExpressions.Regex.IsMatch(host.Panel.Reply.Text, @"^Сейчас \d{2}:\d{2}") &&
                host.Panel.Reply.Text.Contains("Вечер"), "lost change " + host.LastMessage);
            await audio.Result("Поставь музыку на паузу.");
            Assert(Last == "player False 1", "pause");
            model.Verify(3);
            await audio.End();
        });
        await Case("B7", async () =>
        {
            await Scene(0x805b, 0, "lesson ready");
            var first = await audio.Result("Аэрис, наблюдай за моей работой.");
            Assert(first.StartsWith("Наблюдаю") && host.Observer.Running, "observe " + first);
            int start = JournalLines().Length;
            var hint = await audio.Result("Подскажи, как включить фильтр.");
            Assert(hint.StartsWith("Ваш ход") && host.Marker.IsVisible && JournalLines().Length == start, "hint " + hint);
            PostMessageW(handle, 0x805c, 0, 0);
            await Until(() => Last == "student on", "student");
            string done = await audio.Result("Теперь сделай сам.");
            Assert(done.StartsWith("Уже выполнено") && JournalLines().Length == start + 1, "duplicate " + done);
            await audio.Result("Подскажи, как выключить фильтр.");
            Assert(host.Marker.IsVisible && Last == "student on", "second hint");
            var mine = await audio.Result("Я продолжу сам.");
            Assert(Last == "student on" && mine.StartsWith("Управление у вас") &&
                JournalLines().Length == start + 1, "mistook speaker for assistant " + mine);
            await audio.Result("Сделай сам.");
            Assert(Last == "student off" && JournalLines().Length == start + 2, "handoff " + host.LastMessage);
            await audio.End();
        });
        await SpokenControl(audio, Case);
        await SpokenWindows(audio, Case);
        await Case("W13", () => SpokenFolders(audio));
        await Case("W14", () => SpokenAside(audio));
        await Case("W15", () => SpokenChoice(audio));
        Assert(only.All(executed.Contains), "Unknown cases: " + string.Join(", ", only.Except(executed)));
        Assert(failures.Count == 0, "Spoken work failed: " + string.Join(", ", failures));
    }
}
