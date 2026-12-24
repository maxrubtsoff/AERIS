using System.Text.Json;
using Aeris.Cloud;
using Aeris.Files;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task<FileTool> RegisterFixture(string root, string name, string purpose, string target,
        string app, string folder = "", string extension = "")
    {
        string config = new DirectoryInfo(AppContext.BaseDirectory).Name;
        string exe = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../WorkFile", config, "WorkFile.exe"));
        var definition = new FileTool(name, purpose, app, exe, target, folder, extension);
        string path = Path.Combine(root, $"tool-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(definition));
        return await FileTool.Import(path);
    }

    static Reply TransformStep(string target, string value) =>
        PlanReply(new { action = "transform", target, value, complete = true, risk = "low", confirm = false,
            reversible = true, others = false, reason = "Обратимое форматирование" });

    static async Task FileToolTests(OptionsFile settings)
    {
        string root = Directory.CreateDirectory(Path.Combine(Output, $"transform-{Guid.NewGuid():N}")).FullName;
        string target = Path.Combine(root, "notes.txt");
        File.WriteAllText(target, "заметка");
        Assert(settings.Load().FileTools.Count == 0, "preinstalled tools");
        var tool = await RegisterFixture(root, "Регистр", "Заменить буквы на прописные", target, "TextLab");
        var options = host.Options with { Tools = [Tool.Integration], Transfer = new(Transfer.Warn, 200, 200),
            Cloud = new(), FileTools = [tool] };
        settings.Save(options);
        Assert(settings.Load().FileTools.Single() == tool && tool.Fingerprint.Length == 64, "registration");
        host.Configure(options);
        host.Activate();
        string[] Backups() => Directory.GetFiles(root, "*.bak");
        const string goal = "Преобразуй строки рабочего файла в верхний регистр.";
        var step = TransformStep(tool.Name, "unique");
        var fixtures = Enumerable.Repeat<Func<PromptSnapshot, Reply>>(request =>
        {
            Assert(request.Available.Contains(tool.Description) && !request.ToString().Contains(root,
                StringComparison.OrdinalIgnoreCase), "tool availability or leaked path");
            return step;
        }, 10);
        using var planner = new ScriptedPlanner(fixtures.ToArray());

        async Task<Review> Offered(Guid? earlier = null)
        {
            await Until(() => !host.Control.Running || host.Pending != null && host.Pending.Id != earlier, "offer");
            Assert(host.Pending is { Risk: Risk.High } && host.LastMessage!.Contains(target) &&
                host.LastMessage.Contains(tool.Fingerprint[..12]), "approval bypass " + host.LastMessage);
            return host.Pending!;
        }
        async Task Finish()
        {
            await Until(() => !host.Control.Running && host.FileWindow == null &&
                !Directory.EnumerateDirectories(root, ".aeris-*.work").Any(), "file tool cleanup");
            Console.WriteLine("File result " + host.LastMessage);
        }
        async Task Start(string text, bool accept = true)
        {
            await FocusFixture();
            File.WriteAllText(target, text);
            host.Submit(goal);
            var offer = await Offered();
            Assert(File.ReadAllText(target) == text, "premature effect");
            host.Respond(offer.Id, accept);
        }

        Environment.SetEnvironmentVariable("AERIS_TOOL_SENTINEL", "local-test");
        try { await Start("первый пример"); await Finish(); }
        finally { Environment.SetEnvironmentVariable("AERIS_TOOL_SENTINEL", null); }
        Assert(File.ReadAllText(target) == "ПЕРВЫЙ ПРИМЕР" && Backups().Length == 1 &&
            File.ReadAllText(Backups().Single()) == "первый пример", "failed transformation " + host.LastMessage);

        foreach (string text in new[] { "decline", "wrong", "changed", "unchanged", "wait" })
        {
            int runs = events.Count(e => e.Event == "file-tool-run");
            await Start(text, text != "decline");
            if (text == "wait")
            {
                await Until(() => events.Count(e => e.Event == "file-tool-run") > runs, "tool start");
                await Task.Delay(180);
                host.Command(LocalCommand.Stop);
            }
            await Finish();
            Assert(File.ReadAllText(target) == text && Backups().Length == 1 &&
                events.Count(e => e.Event == "file-tool-run") == runs + (text == "decline" ? 0 : 1), text);
        }

        await FocusFixture();
        host.Submit(goal);
        var stale = await Offered();
        File.WriteAllText(target, "ручная правка");
        host.Respond(stale.Id, true);
        var fresh = await Offered(stale.Id);
        host.Respond(stale.Id, true);
        Assert(host.Pending == fresh, "stale approval");
        host.Respond(fresh.Id, false);
        await Finish();
        Assert(File.ReadAllText(target) == "ручная правка", "owner edit");

        void Edit(string name)
        {
            if (name == "file-tool-verified") File.WriteAllText(target, "сохранено вручную");
        }
        host.Trace += Edit;
        try { await Start("вторая правка"); await Finish(); }
        finally { host.Trace -= Edit; }
        Assert(File.ReadAllText(target) == "сохранено вручную", "last check");

        foreach (bool wrongImage in new[] { false, true })
        {
            await FocusFixture();
            if (wrongImage) host.Configure(options with { FileTools = [tool with { Fingerprint = new string('0', 64) }] });
            host.Submit(wrongImage ? goal : "Преобразуй вчерашний файл.");
            await Finish();
            Assert(host.Pending == null && File.ReadAllText(target) == "сохранено вручную" &&
                Backups().Length == 1 && events.Count(e => e.Event == "file-tool-installed") == 1, "wrong target");
        }
        planner.Verify(10);
        host.Command(LocalCommand.End);
        Console.WriteLine("File tools PASS: 10 plans, explicit consent, validated backup, receipt, cancellation, stale input and image");
    }
}
