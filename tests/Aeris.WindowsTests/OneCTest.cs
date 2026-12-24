using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Aeris.Files;
using WorkFile;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task OneCTest(string root, Dictation? audio = null)
    {
        root = Path.GetFullPath(root);
        Assert(Path.GetDirectoryName(root) == Path.GetFullPath("artifacts/night/1c") &&
            Regex.IsMatch(Path.GetFileName(root), "^stand-[a-f0-9]{32}$"), "not a training folder");
        var platform = File.ReadAllText(Path.Combine(root, "platform.txt"));
        var database = Path.Combine(root, "training");
        var files = Path.Combine(root, "files");
        var db = Path.Combine(database, Designer.DatabaseName);
        var neighbor = Path.Combine(root, "neighbor", Designer.DatabaseName);
        var today = Path.Combine(files, "Сегодня.dt");
        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var initial = Hash(neighbor);
        string[] Backups() => Directory.GetFiles(database, "*.bak");
        bool Clean() => Directory.GetDirectories(database, ".aeris-*.work").Length == 0;
        Assert(Hash(db) == initial && Backups().Length == 0 && Clean(), "use a fresh training folder");

        var updateTool = await RegisterFixture(root, "Макет", "Обновление конфигурации учебной базы 1С", db,
            Designer.App, files, ".cf");
        var restoreTool = await RegisterFixture(root, "Выгрузка", "Замена всех данных учебной базы 1С", db,
            Designer.App, files, ".dt");
        var normal = host.Options with { Tools = [Tool.Integration], Transfer = new(Transfer.Warn, 200, 200),
            Cloud = new CloudSettings(), FileTools = [updateTool, restoreTool] };
        host.Configure(normal);
        Func<PromptSnapshot, Aeris.Cloud.Reply> Choose(FileTool tool, string date, bool offered = true) => prompt =>
        {
            Assert(prompt.Available.Contains(tool.Description) == offered &&
                !prompt.ToString().Contains(root, StringComparison.OrdinalIgnoreCase), "availability or leaked path");
            string phrase = Commands.Normalize(prompt.Request);
            if (date == "today")
                Assert(phrase.Contains("вчера") && phrase.Contains("нет сегодняшн"), "missing correction " + phrase);
            else if (date == "yesterday") Assert(phrase.Contains("вчера"), "missing first selection");
            else Assert(phrase.Contains("баз"), "missing request");
            return TransformStep(tool.Name, date);
        };
        var updatePlan = Choose(updateTool, "unique");
        var restorePlan = Choose(restoreTool, "today");
        using var planner = audio != null
            ? new ScriptedPlanner(updatePlan, updatePlan, restorePlan, restorePlan)
            : new ScriptedPlanner(Choose(updateTool, "unique", false), Choose(updateTool, "unique", false),
                Choose(restoreTool, "unique"), updatePlan, updatePlan, updatePlan, updatePlan,
                Choose(restoreTool, "yesterday"), restorePlan, restorePlan, restorePlan);
        var person = new float[Speakers.Dimension];
        person[7] = 1;
        var id = audio == null ? host.Voices.Save("Голос проверки", [person, person, person]) : Guid.Empty;
        void Say(string text, bool final = true) => host.OnSpeech(new("utterance", Text: text,
            Start: Environment.TickCount64, Embedding: person, Words: [], Final: final));
        async Task<Review> Offered(Guid? earlier = null)
        {
            try
            {
                await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != earlier, "1C review", 12000);
            }
            catch (TimeoutException)
            {
                Console.WriteLine($"Review timeout · {host.Control.State()} · panel {host.FileWindow?.IsActive} · " +
                    $"{host.FileWindow?.Phase.Text} · {host.LastMessage} · {string.Join(", ", events.TakeLast(8).Select(e => e.Event))}");
                throw;
            }
            Assert(host.Pending is { Risk: Risk.High }, "no high-risk consent: " + host.LastMessage);
            await Task.Delay(60);
            return host.Pending!;
        }
        async Task Finish()
        {
            await Until(() => !host.Control.Running && host.FileWindow == null && Clean(), "1C completion", 35000);
            Assert(Hash(neighbor) == initial, "neighbor changed");
        }
        async Task Version(int step)
        {
            string folder = Path.Combine(root, $"assert-{step}-{Guid.NewGuid():N}");
            var ib = Path.Combine(folder, "database");
            var exported = Path.Combine(folder, "xml");
            Directory.CreateDirectory(ib);
            Directory.CreateDirectory(exported);
            File.Copy(db, Path.Combine(ib, Designer.DatabaseName));
            using var timeout = new CancellationTokenSource(30000);
            await Designer.Run(Designer.Exe(platform), ib, folder, "independent", ["/DumpConfigToFiles", exported], timeout.Token);
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(exported, "Configuration.xml"));
            string actual = doc.Descendants().Single(n => n.Name.LocalName == "Version").Value;
            Assert(actual == "1.0.0." + step, $"wrong version {actual}");
            Console.WriteLine($"Designer external version {actual}, {Backups().Length} backups at {timer.ElapsedMilliseconds} ms");
        }
        await Version(1);
        await FocusFixture();
        if (audio != null)
        {
            async Task Check(int target, string phrase, string name, string before)
            {
                foreach (bool allow in new[] { false, true })
                {
                    int count = events.Count(e => e.Event == "consent");
                    await audio.Say(phrase);
                    var review = await Offered();
                    Assert(events.Count(e => e.Event == "consent") == count + 1 &&
                        review.Items.Single().Payload.Contains(name) && host.LastMessage!.Contains(db) &&
                        !host.LastMessage.Contains("Вчера.dt") && Hash(db) == before &&
                        Backups().Length == target - 2, "wrong file or premature change " + host.LastMessage);
                    if (allow) await audio.Allow();
                    else await audio.Say("Отказываюсь.");
                    await Finish();
                    if (!allow)
                        Assert(Hash(db) == before && Backups().Length == target - 2, "file changed despite refusal");
                }
                Assert(Backups().Length == target - 1 && Backups().Any(file => Hash(file) == before),
                    "missing backup " + host.LastMessage);
                await Version(target);
            }
            await Check(2, "Аэрис, обнови учебную базу один эс из файла.", "Обновление.cf", initial);
            await audio.End();
            await FocusFixture();
            await Check(3, "Аэрис, восстанови базу один эс из вчерашней выгрузки, нет, сегодняшней.", "Сегодня.dt", Hash(db));
            await audio.End();
            Assert(events.Count(e => e.Event == "file-tool-installed") == 2 && Hash(neighbor) == initial &&
                Clean() && events.Count(e => e.Event == "plan") == 4, "1C isolation");
            planner.Verify(4);
            Console.WriteLine("B3 spoken PASS: local speech, simulated planner, external 1C CF and DT, correction, refusals, external XML");
            return;
        }
        host.Activate();
        const string update = "Обнови учебную базу 1С из CF";
        const string restore = "Загрузи в базу 1С вчерашнюю выгрузку, нет, сегодняшнюю";
        host.Configure(normal with { Tools = [Tool.Automation, Tool.Input] });
        host.Submit(update);
        await Finish();
        Assert(host.LastMessage == Desktop.NoTools && host.Pending == null && Hash(db) == initial &&
            Backups().Length == 0, "integration disabled: " + host.LastMessage);
        host.Configure(normal with { Exclusions = [new(ExclusionType.Application, "1cv8")] });
        host.Submit(update);
        await Finish();
        // Both external tools belong to the excluded process. The planner
        // cannot propose an unoffered action to discover which one exists.
        Assert(!planner.Requests[1].Available.Contains("transform") && host.LastMessage == Desktop.NoTools &&
            host.Pending == null && Hash(db) == initial && Backups().Length == 0,
            "excluded designer: " + host.LastMessage);
        host.Configure(normal);
        host.Submit("Загрузи в базу 1С выгрузку");
        await Finish();
        Assert(host.LastMessage!.Contains("несколько") && Hash(db) == initial, "ambiguous file: " + host.LastMessage);

        host.Submit(update);
        var original = await Offered();
        Assert(host.LastMessage!.Contains("Обновление.cf") && host.LastMessage.Contains(db), "no target");
        Say("Нет");
        await Finish();
        Assert(Hash(db) == initial && Backups().Length == 0, "effect after refusal");

        Say(update);
        var before = await Offered();
        var input = Path.Combine(files, "Обновление.cf");
        File.SetLastWriteTimeUtc(input, File.GetLastWriteTimeUtc(input).AddMinutes(-4));
        Say(host.Options.Consent.Phrase(Risk.High, host.Options.Name));
        var after = await Offered(before.Id);
        Assert(before.Id != after.Id && host.LastMessage!.Contains("изменился") && Hash(db) == initial, "stale file consent");
        Say("Нет");
        await Finish();

        Say(update);
        await Offered();
        Say(host.Options.Consent.Phrase(Risk.High, host.Options.Name));
        await Until(() => events.Any(e => e.Event == "file-tool-run") || !host.Control.Running, "staged operation");
        Assert(host.Control.Running, "no working copy: " + host.LastMessage);
        await Task.Delay(180);
        Say("Стоп");
        await Finish();
        Assert(Hash(db) == initial && Backups().Length == 0, "changed on stop");

        Say(update);
        await Offered();
        Say("Подтверждаю");
        await Task.Delay(150);
        Assert(host.Pending != null && Hash(db) == initial, "weak confirmation accepted");
        var strong = host.Options.Consent.Phrase(Risk.High, host.Options.Name);
        Say(strong);
        await Finish();
        Assert(host.LastMessage!.Contains("1.0.0.2") && Backups().Length == 1 && Hash(Backups()[0]) == initial,
            "update failed: " + host.LastMessage);
        await Version(2);
        var updated = Hash(db);
        Say("Загрузи в базу 1С вчерашнюю выгрузку");
        var yesterday = await Offered();
        Assert(host.LastMessage!.Contains("Вчера.dt"), "yesterday missing");
        Say("Нет, сегодняшнюю");
        await Offered(yesterday.Id);
        Assert(host.LastMessage!.Contains("Сегодня.dt") && !host.LastMessage.Contains("Вчера.dt"), "late correction");
        Say("Отказываюсь");
        await Finish();
        Assert(Hash(db) == updated && Backups().Length == 1, "late correction modified database");
        foreach (bool accept in new[] { false, true })
        {
            Say("Загрузи в базу 1С вчерашнюю выгрузку", false);
            await Task.Delay(130);
            Assert(host.Pending == null && !host.Control.Running && Hash(db) == updated, "acted on partial");
            Say(restore);
            var approval = await Offered();
            Assert(approval.Items.Single().Payload.Contains(today) && !host.LastMessage!.Contains("Вчера.dt") &&
                host.LastMessage.Contains(db) && Hash(db) == updated, "wrong target: " + host.LastMessage);
            Say(accept ? strong : "Отказываюсь");
            await Finish();
            if (!accept) Assert(Hash(db) == updated && Backups().Length == 1, "restored despite refusal");
        }
        Assert(host.LastMessage!.Contains("1.0.0.3") && Backups().Length == 2 && Backups().Any(b => Hash(b) == updated),
            "restore failed: " + host.LastMessage);
        await Version(3);
        Assert(events.Count(e => e.Event == "file-tool-installed") == 2 && Hash(neighbor) == initial && Clean(), "1C isolation");
        planner.Verify(11);
        host.Voices.Delete(id);
        host.Command(LocalCommand.End);
        Console.WriteLine("Designer PASS: real 1C via external fixture, simulated model and voice input, three versions, two backups, stop, correction, refusals, isolation");
    }
}
