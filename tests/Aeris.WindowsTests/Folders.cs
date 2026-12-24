using Aeris.Cloud;
using Aeris.Files;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static Reply FolderStep(string source, string mode, string? extension = null, string? destination = null,
        string? part = null)
    {
        var row = new Dictionary<string, object>
        {
            ["action"] = "files", ["target"] = source, ["value"] = mode, ["complete"] = true,
            ["risk"] = "low", ["confirm"] = false, ["reversible"] = true, ["others"] = false,
            ["reason"] = "Проверка локального выбора"
        };
        if (extension != null) row["extension"] = extension;
        if (destination != null) row["destination"] = destination;
        if (part != null) row["reference"] = part;
        return PlanReply(row);
    }

    static async Task SpokenFolders(Dictation audio)
    {
        await FocusFixture();
        string root = Directory.CreateDirectory(Path.Combine(Output, $"dictated-{Guid.NewGuid():N}")).FullName;
        var source = LocalFolder.Register("Образцы", Directory.CreateDirectory(Path.Combine(root, "first")).FullName, false);
        var target = LocalFolder.Register("Резерв", Directory.CreateDirectory(Path.Combine(root, "second")).FullName, true);
        string filename = $"Лист-{Random.Shared.Next(1000, 10000)}.txt";
        string input = Path.Combine(source.Directory, filename), output = Path.Combine(target.Directory, filename);
        File.WriteAllText(input, "Первое предложение. Второе предложение.");
        File.WriteAllText(Path.Combine(source.Directory, "Альфа.txt"), "Строка");
        var prior = host.Options;
        host.Configure(prior with { Folders = [source, target], Tools = [Tool.Integration] });
        try
        {
            Reply Decide(PromptSnapshot q)
            {
                string text = Commands.Normalize(q.Request);
                Assert(!q.Available.Contains(root) && q.Available.Contains("files(") &&
                    q.Available.Contains(source.Name) && !q.History.Contains(filename), "folder request boundary");
                if (text.Contains("сколько")) return FolderStep(source.Name, "count");
                Assert(text.Contains("копир") && text.Contains("больш") && q.Available.Contains(target.Name),
                    "lost operation or scope " + text);
                return FolderStep(source.Name, "largest", destination: target.Name);
            }
            using var provider = new ScriptedPlanner(Decide, Decide, Decide);
            var count = await audio.Result("Аэрис, сколько файлов в папке образцы?");
            Assert(count.Contains("— 2."), "spoken file count " + count);
            const string request = "Скопируй самый большой файл из папки образцы в резерв.";
            foreach (bool approve in new[] { false, true })
            {
                var response = await audio.Result(request);
                Assert(host.Pending is { Risk: Risk.High } && response.Contains(input) && response.Contains(output) &&
                    !File.Exists(output), "voice copy before approval " + response);
                if (approve) await audio.Allow();
                else await audio.Decline(() => !File.Exists(output));
                await Until(() => !host.Control.Running, "spoken copy ended");
                Assert(File.Exists(output) == approve, "wrong choice in voice copy");
            }
            Assert(File.ReadAllBytes(input).SequenceEqual(File.ReadAllBytes(output)) &&
                Directory.GetFiles(target.Directory).Length == 1, "wrong or extra file");
            provider.Verify(3);
            await audio.End();
        }
        finally { host.Configure(prior); }
    }

    static async Task FolderTests(OptionsFile settings)
    {
        string root = Directory.CreateDirectory(Path.Combine(Output, $"folders-{Guid.NewGuid():N}")).FullName;
        string PathOf(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        var source = LocalFolder.Register("Образцы", PathOf("source"), false);
        var output = LocalFolder.Register("Резерв", PathOf("destination"), true);
        var unrelated = LocalFolder.Register("Закрытая", PathOf("other"), false);
        const string visible = "Парус-22.TXT";
        string selected = Path.Combine(source.Directory, visible), copy = Path.Combine(output.Directory, visible);
        File.WriteAllText(selected, "На рейде три паруса");
        File.WriteAllText(Path.Combine(source.Directory, "Парус-11.txt"), "Лёд");
        File.WriteAllText(Path.Combine(source.Directory, "Точка.md"), "");
        File.WriteAllText(Path.Combine(PathOf("source/child"), "Скрытый.txt"), new string('Б', 2048));
        string hidden = Path.Combine(source.Directory, "Скрытый.txt");
        File.WriteAllText(hidden, new string('Б', 2048));
        File.SetAttributes(hidden, FileAttributes.Hidden);
        Assert(settings.Load().Folders.Count == 0, "preinstalled folder");
        var options = host.Options with { Tools = [Tool.Integration], Transfer = new(Transfer.Automatic, 110, 0),
            Cloud = new(), Folders = [source, output, unrelated] };
        settings.Save(options);
        Assert(settings.Load().Folders.SequenceEqual(options.Folders), "folder registration");
        foreach (var duplicate in new[] { output with { Name = "ОБРАЗЦЫ" }, source with { Name = "Другое" } })
        {
            bool refused = false;
            try { LocalFolder.Validate([source, duplicate]); }
            catch (FormatException) { refused = true; }
            Assert(refused, "duplicate registration");
        }
        host.Configure(options);
        host.Activate();

        int requests = 0;
        async Task<string> Request(string text, Reply reply, string? decision = null, Action? intervene = null,
            bool available = true)
        {
            using var provider = new ScriptedPlanner(q =>
            {
                Assert(q.Available.Contains("files(") == available && !q.Available.Contains(unrelated.Name) &&
                    q.Available.Contains(output.Name) == (available && text.Contains(output.Name)) &&
                    !q.ToString().Contains(root, StringComparison.OrdinalIgnoreCase) && !q.ToString().Contains(visible),
                    "unexpected folder disclosure " + q.Available);
                return reply;
            });
            host.Submit(text);
            await Until(() => !host.Control.Running || host.Pending != null, "folder result");
            provider.Verify(1);
            requests++;
            if (decision == null) Assert(host.Pending == null, "unexpected access " + host.LastMessage);
            else
            {
                Assert(host.Pending is { Risk: Risk.High, Items: [{ Effect: Effect.CopyFile }] } &&
                    host.LastMessage!.Contains(selected) && host.LastMessage.Contains(copy) &&
                    !File.Exists(copy), "unsafe approval " + host.LastMessage);
                var id = host.Pending!.Id;
                intervene?.Invoke();
                if (decision == "stop") host.Command(LocalCommand.Stop);
                host.Respond(id, decision != "refuse");
                await Until(() => !host.Control.Running, "copy ended");
            }
            Assert(!host.History.ForModel(text).Contains(visible), "local filename in model history");
            return host.LastMessage ?? "";
        }

        var largest = FolderStep(source.Name, "largest");
        string result = await Request("Сколько файлов TXT в папке Образцы?", FolderStep(source.Name, "count", "txt"));
        Assert(result.Contains("— 2."), "wrong count " + result);
        result = await Request("Перечисли файлы в папке Образцы.", FolderStep(source.Name, "list"));
        Assert(result.Contains(visible) && result.Contains("Точка.md") && result.Contains("— 3.") &&
            !result.Contains("Скрытый"), "unlisted files " + result);
        result = await Request("В папке Образцы найди файл с частью Парус-22.", FolderStep(source.Name, "single", part: "Парус-22"));
        Assert(result.Contains(visible), "literal filter " + result);
        result = await Request("Что весит больше всего в папке Образцы?", largest);
        Assert(result.Contains(visible), "wrong size " + result);
        result = await Request("Найди самый маленький файл в папке Образцы.", FolderStep(source.Name, "smallest"));
        Assert(result.Contains("Точка.md"), "empty file " + result);
        result = await Request("В папке Образцы выбери файл TXT.", FolderStep(source.Name, "single", "txt"));
        Assert(result.Contains("несколько"), "ambiguity " + result);

        var modified = new DateTime(2020, 3, 10, 10, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(selected, modified);
        File.SetLastWriteTimeUtc(Path.Combine(source.Directory, "Парус-11.txt"), modified);
        var recent = FolderStep(source.Name, "newest", "txt");
        const string latest = "Какой файл TXT самый новый в папке Образцы?";
        Assert((await Request(latest, recent)).Contains("несколько"), "equal timestamps");
        File.SetLastWriteTimeUtc(selected, modified.AddHours(1));
        Assert((await Request(latest, recent)).Contains(visible), "newest file");

        var opaque = $"Лист-{Guid.NewGuid():N}.dat";
        File.WriteAllText(Path.Combine(source.Directory, opaque), "Контроль");
        var protectedName = await Request("Найди единственный файл DAT в папке Образцы.", FolderStep(source.Name, "single", "dat"));
        Assert(protectedName.Contains("Имя файла скрыто") && !protectedName.Contains(opaque), "opaque file name disclosed");

        const string goal = "Скопируй самый большой файл из папки Образцы в Резерв.";
        var plan = FolderStep(source.Name, "largest", destination: output.Name);
        await Request(goal, plan, "refuse");
        await Request(goal, plan, "stop");
        await Request(goal, plan, "approve", () => File.WriteAllText(selected, "На рейде три паруса!"));
        Assert(!File.Exists(copy), "late, refused or stale selection");
        await Request(goal, plan, "approve", () => File.WriteAllText(copy, "Другая запись"));
        Assert(File.ReadAllText(copy) == "Другая запись", "clobbered concurrent edit");
        File.Move(copy, Path.Combine(output.Directory, "Сохранённый.txt"));
        result = await Request(goal, plan, "approve");
        Assert(File.ReadAllText(copy) == File.ReadAllText(selected) && result.Contains("Копия проверена"), result);
        result = await Request(goal, plan);
        Assert(result.Contains("уже есть"), "duplicate overwrite " + result);
        await Request("Покажи список в папке Образцы.", plan);
        await Request("Скопируй всё в новую папку.", plan, available: false);
        host.Configure(options with { Folders = [source, output with { AllowCopies = false }] });
        await Request(goal, plan);
        host.Configure(options with { Tools = [Tool.Automation] });
        await Request(goal, plan, available: false);
        host.Configure(options);
        Assert(Directory.GetFiles(output.Directory).Length == 2, "extra copies");

        // Force a loss of the permit inside the Windows progress callback.
        string large = Path.Combine(source.Directory, "Большой.bin");
        File.WriteAllBytes(large, new byte[4 * 1024 * 1024]);
        var transfer = await CopyDocument.Prepare(new FileInfo(large), output, CancellationToken.None);
        int checks = 0;
        bool finished = await transfer.Copy(() => ++checks == 1, CancellationToken.None);
        Assert(!finished && checks > 1 && !File.Exists(transfer.Destination) && File.Exists(large),
            "copy cancellation left a new file");

        var original = Path.GetFullPath(Path.Combine(root, "original"));
        Assert(Path.GetDirectoryName(Path.GetFullPath(source.Directory)) == root &&
            Path.GetDirectoryName(original) == root && Path.GetDirectoryName(root) == Output, "fixture directory boundary");
        Directory.Move(source.Directory, original);
        File.WriteAllText(Path.Combine(PathOf("source"), "Подмена.txt"), "Подмена");
        result = await Request("Что весит больше всего в папке Образцы?", largest);
        Assert(result.Contains("другая папка") && !result.Contains("Подмена"), "substituted folder " + result);
        host.Command(LocalCommand.End);
        Console.WriteLine($"Folder access PASS: {requests} decisions, local selection, binding, consent, stop and verified copy");
    }
}
