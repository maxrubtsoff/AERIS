using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task SpokenWindows(Dictation audio, Func<string, Func<Task>, Task> run)
    {
        static void Heard(PromptSnapshot question, params string[] stems)
        {
            string body = Commands.Normalize(question.Request.Replace("%", " процент "));
            Assert(stems.All(stem => stem.Split('|').Any(body.Contains)), "lost words " + question.Request);
        }

        static async Task<(nint Back, Box Work)> Pair()
        {
            host.Switch(Display.All()[0]);
            await Scene(0x805d, 0, "player ready");
            host.Activate();
            host.Submit("Создай черновик");
            await Until(() => !host.Control.Running && host.Drafts.Count == 1, "spoken layout document");
            var back = host.Drafts[0].Hwnd();
            var work = host.Screen.Work;
            Native.SetWindowPos(back, 0, work.Left + 330, work.Top + 85, 920, 483, 0x14);
            Native.SetWindowPos(handle, 0, work.Left + 460, work.Top + 230, 930, 520, 0x14);
            await FocusFixture();
            await Task.Delay(180);
            return (back, work);
        }

        await run("W1", async () =>
        {
            var (back, work) = await Pair();
            Assert(Native.ExtendedFrame(handle, out var initial), "main frame missing");
            Assert(Native.ExtendedFrame(back, out var covered), "second frame missing");
            using var provider = new ScriptedPlanner(RequestWindows, q =>
            {
                Heard(q, "опуст|ниже", "окно", "документ");
                return ArrangePlan("down", WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes"));
            }, q =>
            {
                Heard(q, "центр|середин");
                return ArrangePlan("center");
            });
            var first = await audio.Result("Опусти окно немного ниже, оно заслоняет документ.");
            Assert(first.Contains("Перекрытие уменьшилось") && Native.ExtendedFrame(handle, out var shifted) &&
                shifted.Top > initial.Top && shifted.Clip(covered).Area < initial.Clip(covered).Area &&
                Native.ExtendedFrame(back, out var current) && covered == current, "spoken overlap " + first);
            var second = await audio.Result("Теперь по центру.");
            Assert(second.Contains("по центру") && Native.ExtendedFrame(handle, out var middle) &&
                Math.Abs(middle.Center.X - work.Center.X) <= 1 && Math.Abs(middle.Center.Y - work.Center.Y) <= 1, second);
            provider.Verify(3);
            await audio.End();
        });

        await run("W11", async () =>
        {
            var (back, work) = await Pair();
            var initial = VisibleWindow(handle);
            var fixedWindow = VisibleWindow(back);
            Reply PairPlan(PromptSnapshot q, string kind, int? percent = null) =>
                ArrangePlan(kind, WindowNumber(q, "invoices"), WindowNumber(q, "aerisnotes"), percent: percent);
            using var provider = new ScriptedPlanner(RequestWindows, q =>
            {
                Heard(q, "окн", "черновик", "целиком");
                return PairPlan(q, "uncover");
            }, RequestWindows, q =>
            {
                Heard(q, "над", "верхн", "сорок|40", "процент");
                return PairPlan(q, "stacked", 40);
            }, RequestWindows, q =>
            {
                Heard(q, "лев", "шестьдесят|60", "процент", "ширин");
                return PairPlan(q, "sideBySide", 60);
            });
            var first = await audio.Result("Размести окна так, чтобы черновик был виден целиком.");
            var clear = VisibleWindow(handle);
            Assert(first.Contains("больше не перекрываются") && initial.Overlaps(fixedWindow) &&
                !clear.Overlaps(fixedWindow) && VisibleWindow(back) == fixedWindow && initial.Width == clear.Width &&
                initial.Height == clear.Height, "spoken uncover " + first);

            async Task AcceptLayout(string words, int percent)
            {
                var old = (VisibleWindow(handle), VisibleWindow(back));
                await audio.Result(words);
                Assert(old == (VisibleWindow(handle), VisibleWindow(back)), "premature resize");
                Assert(host.Pending?.Items.Single().Payload.Contains($"{percent}%") == true,
                    "missing percentage in proposal " + host.LastMessage);
                await audio.Allow();
                await Until(() => !host.Control.Running, "spoken placement");
                Assert(host.LastMessage!.Contains("Перекрытия нет"), "unverified layout " + host.LastMessage);
            }
            await AcceptLayout("Поставь одно окно над другим, верхнему сорок процентов.", 40);
            int edge = work.Top + work.Height * 40 / 100;
            Assert(VisibleWindow(handle) == (work with { Bottom = edge }) &&
                VisibleWindow(back) == (work with { Top = edge }), "spoken stack");
            await AcceptLayout("Отдай левому окну шестьдесят процентов ширины.", 60);
            edge = work.Left + work.Width * 60 / 100;
            Assert(VisibleWindow(handle) == (work with { Right = edge }) &&
                VisibleWindow(back) == (work with { Left = edge }), "spoken division");
            provider.Verify(6);
            await audio.End();
        });

        await run("W2", async () =>
        {
            var devices = new IsolatedDevices();
            host.SimulatedDevices = devices;
            var initial = devices.States["output"];
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "громче");
                Assert(q.Screen.Length == 0, "data for relative volume");
                return DevicePlan("output", "increase");
            }, q =>
            {
                Heard(q, "звук|громк", "тридцать|30");
                return DevicePlan("output", "set", 30);
            }, q =>
            {
                Heard(q, "звук|громк", "нет|оставь");
                return DevicePlan("output", "increase");
            });
            await audio.Result("Аэрис, сделай немного громче.");
            Assert(devices.States["output"].Level == initial.Level + 5, "spoken increase " + host.LastMessage);
            await audio.Result("Поставь громкость на тридцать процентов.");
            Assert(devices.States["output"].Level == 30, "spoken level " + host.LastMessage);
            await audio.Result("Прибавь звук, нет, оставь как есть.");
            Assert(devices.States["output"].Level == 30 && devices.Writes == 2, "spoken correction " + host.LastMessage);
            provider.Verify(3);
            await audio.End();
        });

        await run("W3", async () =>
        {
            const string wireless = "radio.Bluetooth";
            var devices = new IsolatedDevices();
            host.SimulatedDevices = devices;
            Reply Radio(PromptSnapshot q, string operation)
            {
                Heard(q, "блюту|bluetooth", operation switch
                {
                    "read" => "состояние",
                    "disable" => "отключи|выключи",
                    "enable" => "включи",
                    _ => throw new ArgumentOutOfRangeException(nameof(operation))
                });
                Assert(q.Available.Contains(wireless) && !q.ToString().Contains("HIDDEN_"), "wrong capabilities");
                return DevicePlan(wireless, operation);
            }
            using var provider = new ScriptedPlanner(q => Radio(q, "read"), q => Radio(q, "disable"),
                q => Radio(q, "disable"), q => Radio(q, "enable"));
            var state = await audio.Result("Аэрис, проверь состояние блютуз.");
            Assert(state.Contains("включён") && devices.Permissions == 0, "spoken status " + state);
            var before = host.LastTaskId;
            var heard = await audio.Say("Отключи блютуз.");
            if (Speakers.Identify(host.Voices.Available, heard.Embedding ?? [], false) == null)
            {
                Assert(host.LastTaskId == before && provider.Requests.Count == 1 && host.Pending == null &&
                    !host.Control.Running && devices.Permissions == 0 && devices.Writes == 0, "unauthorized command");
                Console.WriteLine("W3 short phrase rejected by voice check, retrying with longer wording");
                audio.Retry();
                await audio.Say("Пожалуйста, отключи блютуз.");
            }
            await Until(() => host.Pending != null || !host.Control.Running, "spoken radio confirmation");
            Assert(host.Pending is { Risk: Risk.High } && devices.Permissions == 0, "missing refusal opportunity");
            await audio.Decline(() => devices.Permissions == 0 && devices.Writes == 0);
            await Until(() => !host.Control.Running, "radio refusal");
            Assert(devices.Writes == 0, "refusal did not block");
            await audio.Result("Выключи блютуз.");
            await audio.Allow();
            await Until(() => !host.Control.Running, "radio off");
            Assert(!devices.States[wireless].Enabled && devices.Writes == 1, "radio still enabled");
            await audio.Result("Включи блютуз обратно.");
            await audio.Allow();
            await Until(() => !host.Control.Running, "radio on");
            Assert(devices.States[wireless].Enabled && devices.Writes == 2, "radio not enabled");
            provider.Verify(4);
            await audio.End();
        });

        await run("W4", async () =>
        {
            host.Switch(Display.All()[0]);
            await FocusFixture();
            int mark = events.Count;
            using var provider = new ScriptedPlanner(prompt =>
            {
                Heard(prompt, "заряд", "батаре");
                return PlanReply(ReadingRow("battery"));
            }, prompt =>
            {
                Heard(prompt, "оперативн", "памят", "процессор");
                return PlanReply(ReadingRow("memory", complete: false), ReadingRow("cpu"));
            }, prompt =>
            {
                Heard(prompt, "мест", "системн", "диск");
                return PlanReply(ReadingRow("storage"));
            });
            var power = await audio.Result("Аэрис, сколько заряда осталось в батарее?");
            Assert(power.Contains("питани", StringComparison.OrdinalIgnoreCase), "spoken battery");
            var load = await audio.Result("Сколько оперативной памяти свободно и как загружен процессор?");
            Assert(load.Contains("Оперативная память") && load.Contains("Загрузка процессора"), "spoken CPU and memory");
            var disk = await audio.Result("Хочу узнать, сколько места на системном диске.");
            Assert(disk.Contains("Системный диск") && disk.Contains("ГиБ"), "spoken free space");
            provider.Verify(3);
            Assert(provider.Requests.All(q => q.Screen.Length == 0) &&
                !events.Skip(mark).Any(e => e.Event is "inspect-controls" or "dispatch" or "placement") &&
                events.Skip(mark).Count(e => e.Event == "system-read") == 3, "unexpected access during spoken readings");
            await audio.End();
        });

        await run("W5", async () =>
        {
            host.Switch(Display.All()[0]);
            string label = "Cobalt " + await MouseScene(0);
            Assert(Native.GetWindowRect(handle, out var window), "fixture size");
            var idle = new Pixel(window.Left + 115, window.Bottom - 48);
            Assert(Native.TopAt(idle) == handle && Native.Pid(handle) == fixture.Id &&
                SetCursorPos(idle.X, idle.Y), "reset previous hover");
            int n = JournalLines().Length;
            const string clarify = "Что сделать с указателем?";
            async Task<string> Hover(string spoken)
            {
                using var hover = new ScriptedPlanner(q =>
                {
                    Heard(q, "указател|мыш", "син");
                    var words = Commands.Normalize(q.Request).Split(' ');
                    if (!words.Any(w => w is "наведи" or "перемести" or "поставь"))
                        return PlanReply(ActionRow("ask", "", clarify));
                    return MouseReply("hover")(q);
                });
                string answer = await audio.Result(spoken);
                hover.Verify(1);
                return answer;
            }

            string result = await Hover("Аэрис, здесь наведи указатель на синий образец.");
            if (result == clarify)
            {
                Assert(Native.Cursor() == idle, "moved before clarification");
                Console.WriteLine("W5 action unclear, rephrase");
                audio.Retry();
                result = await Hover("В этом окне перемести мышь на синий образец.");
            }
            Assert(result.Contains(label), "spoken hover " + result);
            await Until(() => JournalLines().Skip(n).Contains("hover " + label), "recorded hover");
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "двойн", "щелч|клик", "син");
                return MouseReply("double", expected: "Opened")(q);
            });
            await audio.Result("В этом окне открой синий образец двойным щелчком.");
            Assert(!JournalLines().Skip(n).Any(l => l.StartsWith("down ")), "early press");
            await audio.Allow();
            await Until(() => !host.Control.Running, "spoken double click");
            var log = MouseEvents(n, host.LastMessage ?? "");
            Assert(host.LastMessage!.Contains("Opened · " + label) && log.Count(l => l == "double " + label) == 1 &&
                log.Count(l => l == "down Left " + label) == 2, "wrong spoken double");
            provider.Verify(1);
            await audio.End();
        });

        await run("W6", async () =>
        {
            await FragmentScene();
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "проч", "выдел");
                ReadPiece(q);
                return SingleControl("fragment", "", "");
            }, q =>
            {
                Heard(q, "перефразируй|перепиши", "выдел");
                return ReadPiece(q);
            }, RevisePiece);
            int n = JournalLines().Length;
            var result = await audio.Result("Аэрис, прочитай выделенный текст.");
            Assert(result == Piece && provider.Requests.Count == 1, "spoken selection " + result);
            await audio.Result("Перефразируй выделенный текст.");
            if (!host.Control.Running && host.Pending == null && provider.Requests.Count == 1)
            {
                Assert(JournalLines().Length == n, "unheard edit caused an action");
                Console.WriteLine("W6 no action, rephrase with an explicit request");
                audio.Retry();
                await audio.Result("Пожалуйста, перепиши выделенный текст.");
            }
            Assert(host.Pending is { Risk: Risk.Significant } && provider.Requests.Count == 2, "transfer grant");
            await audio.Allow();
            await FragmentReview(Effect.Replace);
            Assert(JournalLines().Length == n, "early replacement");
            await audio.Allow();
            await Until(() => !host.Control.Running, "spoken revision");
            Assert(Last == "buffer " + (Prefix + Replacement + Suffix).ReplaceLineEndings("|") &&
                host.LastMessage!.StartsWith("Проверено"), "spoken revision " + Last);
            await audio.Result("Верни прежний текст.");
            await audio.Allow();
            await Until(() => !host.Control.Running, "spoken restore");
            Assert(Last == "buffer " + (Prefix + Piece + Suffix).ReplaceLineEndings("|"), "spoken undo " + Last);
            provider.Verify(3);
            await audio.End();
        });

        await run("W7", async () =>
        {
            await Scene(0x8058, 0, "list 0");
            var original = host.Options;
            var app = new RegisteredApp($"Сосна {Random.Shared.Next(100, 999)}", fixture.StartInfo.FileName, "Архив заказов");
            try
            {
                host.FixtureExecutable = app.Executable;
                host.Configure(original with { Programs = [app] });
                var created = await audio.Result("Аэрис, создай черновик.");
                Assert(created.StartsWith("Проверено") && host.Drafts.Count == 1, "spoken launch context " + created);
                var draft = host.Drafts[0].Hwnd();
                await FocusOwned(draft, Environment.ProcessId);
                using var provider = new ScriptedPlanner(q =>
                {
                    Heard(q, "архив", "заказ");
                    Assert(q.Available.Contains("programs") && !q.Available.Contains(app.Key), "program names exposed");
                    return PlanReply(ActionRow("programs", ""));
                }, q =>
                {
                    Assert(q.Screen == "p1 " + app.Description && q.History == "" && !q.HasMedia, "spoken catalog");
                    return SingleControl("open", "p1", "");
                });
                await audio.Result("Мне нужен архив заказов.");
                Assert(host.Pending != null && Native.GetForegroundWindow() == draft && host.LastMessage!.Contains(app.Name),
                    "transition before spoken approval " + host.LastMessage);
                await audio.Allow();
                await Until(() => !host.Control.Running, "spoken app focus");
                Assert(Native.GetForegroundWindow() == handle && host.LastMessage!.StartsWith("Проверено"),
                    "spoken app not focused " + host.LastMessage);
                provider.Verify(2);
                await audio.End();
            }
            finally
            {
                host.FixtureExecutable = null;
                host.Configure(original);
            }
        });

        await run("W8", async () =>
        {
            await FragmentScene();
            using var clip = new MemoryClipboard();
            clip.Seed(handle, "Прежняя копия");
            host.SimulatedClipboard = clip;
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "скопируй", "выдел");
                return ClipboardChoice("copy")(q);
            }, q =>
            {
                Heard(q, "проч", "буфер");
                return ClipboardChoice("read")(q);
            }, q =>
            {
                Heard(q, "вставь", "буфер");
                return ClipboardChoice("paste")(q);
            });
            try
            {
                await audio.Result("Аэрис, пожалуйста, скопируй выделенный текст.");
                await ClipReview(Effect.Replace, Piece);
                Assert(clip.Reads == 0 && clip.Clears == 0, "early copy");
                await audio.Allow();
                Assert((await FragmentEnd()).StartsWith("Проверено") && clip.Clears == 1, "spoken copy");
                int reads = clip.Reads;
                await audio.Result("Прочитай содержимое буфера обмена.");
                await ClipReview(Effect.Observe, "вслух");
                Assert(clip.Reads == reads, "early read");
                await audio.Allow();
                Assert(await FragmentEnd() == Piece && !host.History.ForModel("баркас").Contains(Piece),
                    "spoken clipboard disclosure");
                await MarkFragment(2);
                await audio.Result("Пожалуйста, вставь текст из буфера обмена.");
                await ClipReview(Effect.Observe);
                await audio.Allow();
                await ClipReview(Effect.Replace, "Строка 3, позиция 1");
                Assert(Last == "selection 2" && clip.Reads == reads + 2, "early paste");
                await audio.Allow();
                Assert((await FragmentEnd()).StartsWith("Проверено") &&
                    Last == "buffer " + (Prefix + Piece + Piece + Suffix).ReplaceLineEndings("|"), "spoken paste");
                provider.Verify(3);
                await audio.End();
            }
            finally { host.SimulatedClipboard = null; }
        });

        await run("W9", async () =>
        {
            await FragmentScene();
            var port = new TestLanguages { Current = 1 };
            host.SimulatedLanguages = port;
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "язык", "ввод");
                return LanguageReply("current")(q);
            }, q =>
            {
                Heard(q, "немец", "расклад");
                return LanguageReply("de")(q);
            }, q =>
            {
                Heard(q, "следующ", "расклад");
                return LanguageReply("next")(q);
            });
            try
            {
                string result = await audio.Result("Аэрис, какой сейчас язык ввода?");
                Assert(result.Contains("fr-CA") && port.Requests.Count == 0, "active input language " + result);
                await audio.Result("Пожалуйста, переключи на немецкую раскладку.");
                Assert(host.Pending is { Risk: Risk.Significant } && port.Requests.Count == 0 &&
                    host.LastMessage!.Contains("de-DE"), "language confirmation " + host.LastMessage);
                await audio.Allow();
                Assert((await FragmentEnd()).StartsWith("Проверено") && port.Current == 0 && port.Requests.Count == 1,
                    "language not selected");
                await audio.Result("Перейди на следующую раскладку.");
                Assert(host.Pending != null && port.Requests.Count == 1 && host.LastMessage!.Contains("fr-CA"),
                    "next language confirmation");
                await audio.Allow();
                Assert((await FragmentEnd()).StartsWith("Проверено") && port.Current == 1 && port.Requests.Count == 2,
                    "relative input language");
                provider.Verify(3);
                await audio.End();
            }
            finally { host.SimulatedLanguages = null; }
        });

        await run("W10", async () =>
        {
            await FragmentScene(operation: 7);
            using var provider = new ScriptedPlanner(q =>
            {
                Heard(q, "втор", "строк");
                CheckFragmentRequest(q, "");
                return PickRange("line", "select", 2);
            }, q =>
            {
                Heard(q, "конец", "выдел");
                CheckFragmentRequest(q, "");
                return PickRange("selection", "end");
            }, q =>
            {
                Heard(q, "четверт", "слов");
                CheckFragmentRequest(q, "");
                return PickRange("word", "select", 4);
            }, q =>
            {
                Heard(q, "начал", "документ");
                CheckFragmentRequest(q, "");
                return PickRange("document", "start");
            });
            var raw = RangeDocument.ReplaceLineEndings("\r\n");
            int left = raw.IndexOf("Строка", StringComparison.Ordinal);
            int right = raw.IndexOf("\r\n", left, StringComparison.Ordinal);
            int first = JournalLines().Length;
            async Task Move(string words, int from, int to)
            {
                var response = await audio.Result(words);
                Assert(response.StartsWith("Проверено"), "voice position " + response);
                await NativePosition(from, to);
            }
            await Move("Аэрис, выдели вторую строку.", left, right);
            await Move("Поставь курсор в конец выделения.", right, right);
            await Move("Мне нужно четвёртое слово.", left, left + "Строка".Length);
            await Move("В начало документа.", 0, 0);
            Assert(JournalLines().Skip(first).All(l => l.StartsWith("position ")), "edited instead of selecting");
            provider.Verify(4);
            await audio.End();
        });

        await run("W12", async () =>
        {
            host.Switch(Display.All()[0]);
            var documents = new List<Uri>();
            host.BrowserFixture = TestWeb(documents);
            var browser = host.CreateBrowser();
            try
            {
                var pages = await TabExamples(browser);
                await FocusOwned(browser.Handle, Environment.ProcessId);
                int initial = documents.Count;
                Func<PromptSnapshot, Reply> Choose(string word, string target) => q =>
                {
                    Heard(q, word);
                    return TabPlan(q, target);
                };
                using var provider = new ScriptedPlanner(Choose("перв", "first"), Choose("трет", "3"),
                    Choose("предыдущ", "previous"), Choose("последн", "last"));
                async Task Select(string words, int number)
                {
                    var response = await audio.Result(words);
                    var current = pages[number - 1];
                    Assert(response == $"Проверено. Активна вкладка {number}." && browser.Ready &&
                        browser.Current == current && current.Web.IsVisible && Native.GetForegroundWindow() == browser.Handle,
                        "spoken tab " + response);
                }
                await Select("Аэрис, выбери первую вкладку.", 1);
                await Select("Покажи третью вкладку.", 3);
                await Select("Теперь на предыдущую.", 2);
                await Select("Переключись на самую последнюю.", 4);
                Assert(documents.Count == initial, "reloaded a tab by voice");
                provider.Verify(4);
                await audio.End();
            }
            finally
            {
                browser.Close();
                host.BrowserFixture = null;
            }
        });
    }
}
