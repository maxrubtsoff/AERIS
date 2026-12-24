using System.Collections.Concurrent;
using System.Windows;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpokenControl(Dictation audio, Func<string, Func<Task>, Task> run)
    {
        await run("A1", async () =>
        {
            await Scene(0x805b, 0, "lesson ready");
            int first = JournalLines().Length;
            using var model = new ScriptedPlanner(prompt => NamedControl(prompt, "on", "Фильтр"));
            void CheckNegation()
            {
                var history = host.History.Recall("файл");
                Assert(host.Active && !host.Control.Running && history != null &&
                    Commands.Normalize(history.Text).StartsWith("не отправляй") &&
                    model.Requests.Count == 0 && JournalLines().Length == first, "lost negation");
            }

            await audio.Say("Аэрис, не отправляй файл.");
            CheckNegation();
            await audio.End();
            await audio.Say("Аэрис.");
            Assert(host.Active && !host.Control.Running && model.Requests.Count == 0, "wake");
            await audio.Say("Не отправляй файл.");
            CheckNegation();
            await audio.End();
            await FocusFixture();
            var result = await audio.Result("Аэрис, включи фильтр.");
            Assert(host.Active && JournalLines().Skip(first).SequenceEqual(["student on"]) &&
                result.Contains("Проверено"), "missed single command " + result);
            model.Verify(1);
            await audio.End();
        });

        await run("A4", async () =>
        {
            await Scene(0x8054, 0, "editor First|Second|Third");
            int first = JournalLines().Length;
            await audio.Result("Аэрис, измени второй абзац на ясный день.");
            Assert(host.Pending is { Pending: true }, "edit prompt " + host.LastMessage);
            Keys(0x87);
            PostMessageW(handle, 0x8055, 0, 0);
            await Until(() => Last.EndsWith("Manual"), "manual paragraph");
            await audio.Allow();
            await Until(() => !host.Control.Running, "stale edit");
            Assert(Last.EndsWith("Manual") && host.LastMessage!.Contains("вручную") && JournalLines().Length == first + 1,
                "overwrote a manual correction " + Last);

            await Scene(0x805b, 0, "lesson ready");
            first = JournalLines().Length;
            int sent = events.Count(e => e.Event == "dispatch");
            async Task Demo(string phrase)
            {
                await FocusFixture();
                await audio.Say(phrase);
                await Until(() => host.Marker.IsVisible && host.Control.Running, "demonstrating " + phrase);
            }
            await Demo("Покажи, как включить фильтр.");
            Keys(0x87);
            await Until(() => host.Control.State().State == WaitReason.Yield, "manual input");
            PostMessageW(handle, 0x805c, 0, 0);
            await Until(() => !host.Control.Running && Last == "student on", "user finished");
            Assert(host.LastMessage!.StartsWith("Уже выполнено"), "manual result " + host.LastMessage);
            await Demo("Покажи, как выключить фильтр.");
            await audio.Say("Стоп.");
            Assert(!host.Control.Running && host.Active && !host.Marker.IsVisible, "voice cancellation");
            await Demo("Покажи, как выключить фильтр.");
            host.Icon.Stop.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Task.Delay(1450);
            Assert(!host.Control.Running && !host.Input.Held && Last == "student on" &&
                JournalLines().Length == first + 1 && events.Count(e => e.Event == "dispatch") == sent, "continued after stop");
            await audio.End();
        });

        await run("A5", async () =>
        {
            using var model = ScriptedPlanner.FromScreen(Execute("select", "Зимний сад"),
                Execute("select", "Северный берег", previous: "Зимний сад"),
                Execute("click", "Воспроизвести", "Сейчас играет"),
                Execute("select", "Зимний сад", previous: "Северный берег"), ForgottenReference);
            await Scene(0x805d, 0, "player ready");
            int first = JournalLines().Length;
            var selected = await audio.Result("Аэрис, открой второй вариант.");
            Assert(selected.Contains("Зимний сад") && Last == "chose 1", "second option " + selected);
            await audio.Result("Вернись к предыдущему.");
            Assert(host.LastMessage!.Contains("Северный берег") && Last == "chose 0", "previous " + host.LastMessage);
            await audio.Result("Включи музыку.");
            Assert(Last == "player True 0", "another task");
            var remembered = await audio.Result("Открой тот вариант.");
            Assert(remembered.Contains("Зимний сад") && Last == "chose 1", "lost reference " + remembered);
            await audio.End();
            var fresh = await audio.Result("Аэрис, открой тот вариант.");
            model.Verify(5);
            Assert(fresh.Contains("нет такой ссылки") && JournalLines().Skip(first).SequenceEqual(
                ["chose 1", "chose 0", "player True 0", "chose 1"]), "old reference " + fresh);
            await audio.End();
        });

        await run("A6", async () =>
        {
            await Scene(0x805b, 0, "lesson ready");
            int first = JournalLines().Length;
            int sound = events.Count(e => e.Event == "speech-request");
            var changed = await audio.Result("Аэрис, включи фильтр.");
            Assert(Last == "student on" && changed.StartsWith("Проверено"), "action " + changed);
            await audio.Say("Покажи, как выключить фильтр.");
            await Until(() => host.Marker.IsVisible && host.Control.Running, "demonstration");
            await Task.Delay(450);
            Assert(host.Marker.IsVisible && Last == "student on", "no time to follow");
            await Until(() => Last == "student off" && !host.Control.Running, "demonstrated");
            var hint = await audio.Result("Научи меня включать фильтр.");
            Assert(hint.StartsWith("Ваш ход") && host.Marker.IsVisible && Last == "student off", "hint " + hint);
            Keys(0x87);
            PostMessageW(handle, 0x805c, 0, 0);
            await Until(() => Last == "student on" && !host.Marker.IsVisible, "student turn");
            await Task.Delay(750);
            Assert(!host.Control.Running && host.LastMessage == hint && events.Count(e => e.Event == "speech-request") == sound &&
                JournalLines().Skip(first).SequenceEqual(["student on", "student off", "student on"]), "unrequested advice");
            await audio.End();
        });

        await run("A7", async () =>
        {
            await Scene(0x805b, 0, "lesson ready");
            var log = new ConcurrentQueue<Query>();
            var delay = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
            int first = JournalLines().Length;
            host.SimulatedOnline = () => true;
            host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
            {
                log.Enqueue(q);
                if (log.Count == 2) return delay.Task;
                if (log.Count == 3)
                {
                    var question = PromptSnapshot.Read(q);
                    Assert(Commands.Normalize(question.Request).StartsWith("покажи где"), "wrong correction");
                    return Task.FromResult(NamedControl(question, "point", "Фильтр"));
                }
                return Task.FromResult(PlanReply(ActionRow("on", "Фильтр")));
            });
            host.Configure(host.Options with { Cloud = new(true) });
            await audio.Say("Аэрис, измени отбор и перейди к следующему примеру.");
            await Until(() => log.Count >= 2 || !host.Control.Running, "second step");
            Assert(log.Count == 2 && log.Last().Text.Contains("Проверено") && Last == "student on",
                "did not verify first step " + host.LastMessage);
            Guid? job = host.LastTaskId;
            await audio.Say("Который час?");
            Assert(host.Control.Running && host.LastTaskId == job && host.LastMessage!.StartsWith("Сейчас ") &&
                log.Count == 2, "lost previous goal " + host.LastMessage);
            string hint = await audio.Result("Покажи, где выключить фильтр.");
            Assert(host.LastTaskId != job && host.Marker.IsVisible && Last == "student on", "correction " + hint);
            delay.SetResult(PlanReply(ActionRow("click", "Следующий пример")));
            await Task.Delay(750);
            Assert(Last == "student on" && host.Pending == null && !host.Control.Running && log.Count == 3, "stale branch");

            string loop = await audio.Result("Измени отбор и проверь результат.");
            Assert(log.Count == 5 && loop.Contains("Фильтр") && loop.Contains("Уже выполнено") && loop.Contains("как продолжить",
                StringComparison.OrdinalIgnoreCase) && JournalLines().Length == first + 1, "duplicate step or loop " + loop);
            await audio.End();
            host.Configure(host.Options with { Cloud = new(false) });
        });

        await run("A8", async () =>
        {
            var original = host.Options;
            await SetCards();
            try
            {
                var received = new ConcurrentQueue<Query>();
                host.SimulatedOnline = () => true;
                host.SimulatedProvider = new MeteredClient(host.Book, (request, _) =>
                {
                    received.Enqueue(request);
                    return Task.FromResult(received.Count switch
                    {
                        1 => PlanReply(ActionRow("look", "")),
                        2 => Answer("Карточка прочитана."),
                        _ => Answer("Нет данных.")
                    });
                });
                string answer = await audio.Result("Что сейчас здесь на экране?");
                Assert(received.Count == 2 && answer.Contains("Карточка") &&
                    received.All(q => q.Text.Contains("Harbor Studio") && q.Text.Contains("24680") && CleanView(q.Text)),
                    "wrong card or unfiltered text " + answer);
                var image = received.Last().Image;
                Assert(image != null, "missing projection");
                var raw = await RawOcr(image!);
                Assert(raw.Contains("Harbor") && raw.Contains("24680") && CleanView(raw), "projection " + raw);

                await FocusFixture();
                var blocked = await audio.Result("Исключи это окно.");
                Assert(blocked.Contains("Исключено") && received.Count == 2, "exclusion " + blocked);
                await audio.Result("Что сейчас здесь на экране?");
                Assert(received.Count == 3 && !received.Last().Text.Contains("Harbor") &&
                    !received.Last().Text.Contains("24680") && CleanView(received.Last().Text) &&
                    received.Last().Image == null && await Task.Run(() => host.ProtectedScreen.Read(default)) == null,
                    "exclusion did not clear the view");
                await audio.End();
            }
            finally
            {
                await ClearCards();
                host.Configure(original);
            }
        });

        await run("A9", async () =>
        {
            using var model = ScriptedPlanner.FromScreen(Execute("click", "Открыть отчёт", "Отчёт открыт"),
                Execute("click", "Открыть отчёт", "Отчёт открыт"));
            await Scene(0x805d, 0, "player ready");
            int first = JournalLines().Length;
            await audio.Say("Аэрис.");
            Assert(host.Active, "wake");
            var before = host.LastTaskId;
            await audio.Say("Я открою отчёт.");
            Assert(host.LastTaskId == before && Last == "player ready", "mistook phone comment for an instruction");
            string open = "Открой отчёт.";
            var heard = await audio.Say(open);
            if (Commands.Normalize(heard.Text ?? "") == "открою отчет")
            {
                Assert(host.LastTaskId == before && Last == "player ready", "acted on a statement");
                Console.WriteLine("A9 first utterance missed, retrying with explicit window");
                audio.Retry();
                open = "Открой отчёт в этом окне.";
                await audio.Say(open);
            }
            await Until(() => !host.Control.Running, "report");
            Assert(Last == "opened report", "addressless command " + host.LastMessage);
            await audio.Result("Нажми отправить файл.");
            Assert(host.Pending is { Risk: Risk.High }, "file without consent " + host.LastMessage);
            Guid id = host.Pending!.Id;
            await audio.Say("Не слушай.");
            await audio.Say(open);
            Assert(host.Muted && host.Pending?.Id == id, "accepted muted command");
            await audio.Say("Стоп.");
            Assert(!host.Control.Running && host.Muted && host.Pending == null, "muted stop");
            host.Respond(id, true);
            await audio.Say(open);
            await audio.Say("Слушай.");
            Assert(!host.Muted && !host.Control.Running && JournalLines().Skip(first).SequenceEqual(["opened report"]),
                "late consent or muted report");
            await Scene(0x805d, 0, "player ready");
            await audio.Result("Пожалуйста, открой отчёт.");
            Assert(Last == "opened report", "polite command " + host.LastMessage);
            model.Verify(2);
            await audio.End();
        });
    }
}
