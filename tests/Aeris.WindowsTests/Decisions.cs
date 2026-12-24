using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void MarkerTiming()
    {
        var request = new Consequence(Risk.Low, true, true, false, "Local view");
        var open = new Operation(new("Test", "View"), Effect.Open, "item", "v1", "View selection", "", "", request);
        static bool Fast(Operation op, bool approved) => Desktop.UseMarkerFrame(op, RiskPolicy.Review(op), approved);

        foreach (var effect in Enum.GetValues<Effect>())
        {
            var step = open with { Effect = effect };
            bool display = effect is Effect.Open or Effect.Select or Effect.Media;
            Assert(!Fast(step, false) && Fast(step, true) == display, "marker before/after approval " + effect);
            Assert(!Fast(step with { Model = null }, true), "marker without model " + effect);
            Assert(!Fast(step with { Model = request with { OthersAffected = true } }, true), "external effect");
            Assert(!Fast(step with { Model = request with { Reversible = false } }, true), "irreversible effect");
            Assert(!Fast(step with { Model = request with { Risk = Risk.Significant } }, true), "nontrivial risk");
            Assert(!Fast(step with { Target = "Delete selected" }, true) &&
                !Fast(step with { Evidence = "Allow access" }, true), "unsafe target or help");
            Assert(!Fast(step with { Version = "" }, true), "identity missing");
        }
        var press = open with { Effect = Effect.Press, Model = request with { Confirm = false } };
        Assert(!Fast(press, false) && Fast(press, true), "locally required approval");
        Assert(Fast(open with { Model = request with { Confirm = false } }, false), "ordinary view");
    }

    static async Task Decisions()
    {
        MarkerTiming();
        host.Switch(Display.All()[0]);
        var settings = host.Options with { Tools = [Tool.Automation, Tool.Integration, Tool.Input],
            Transfer = new(Transfer.Warn, 250, 200), Consent = new(), Cloud = new CloudSettings(), Exclusions = [] };
        host.Configure(settings);
        host.Activate();
        int calls = 0;
        string? instructions = null;
        var next = PlanReply(ActionRow("click", "ОК"));
        host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
        {
            instructions = q.Instructions;
            return Task.FromResult(++calls == 1 ? next : Answer("Проверяю ответ формы."));
        });
        host.SimulatedOnline = () => true;
        async Task<string> Prompt(string command, Risk? expected)
        {
            calls = 0;
            host.Submit(command);
            await Until(() => !host.Control.Running || host.Pending != null, "decision prompt", 6500);
            var result = host.LastMessage ?? "";
            Assert(expected == host.Pending?.Risk, $"{command} expected {expected} got {host.Pending?.Risk} {result}");
            return result;
        }
        async Task Finish(bool yes)
        {
            host.Respond(host.Pending!.Id, yes);
            await Until(() => !host.Control.Running, "finish decision", 6500);
        }
        async Task Show(int mode)
        {
            await Scene(0x8061, mode, "decision " + mode);
        }
        string FileText(string name)
        {
            var folder = JournalLines().Last(l => l.StartsWith("folder "))[7..];
            Assert(Path.GetFullPath(folder).StartsWith(Output + Path.DirectorySeparatorChar + "sheets-"), "unexpected fixture folder");
            return File.ReadAllText(Path.Combine(folder, name + ".txt"));
        }
        async Task Cases(int shift)
        {
            string label = shift == 10 ? "Готово" : "ОК";
            string click = "Нажми " + label;
            await Show(shift);
            var result = await Prompt(click, null);
            Assert(Last == "applied filter" && result.Contains("Фильтр применён"), "local filter " + result);
            await Show(shift + 2);
            result = await Prompt(click, null);
            Assert(Last == "applied filter", "tooltip " + result);
            await Show(shift + 3);
            result = await Prompt(click, null);
            Assert(result.Contains("Какое действие") && Last == "decision " + (shift + 3), "unknown " + result);
            await Show(shift + 1);
            next = PlanReply(ActionRow("click", label));
            result = await Prompt("Выполни замену файла из этого окна", Risk.High);
            Assert(calls == 1 && instructions != null && instructions.Contains("обратимость") && instructions.Contains("others") &&
                result.Contains("Alpha.txt") && FileText("Alpha") == "before", "local replacement " + result);
            Guid old = host.Pending!.Id;
            PostMessageW(handle, 0x8061, 6, 0);
            await Until(() => Last == "moved to Beta", "new path");
            host.Respond(old, true);
            await Until(() => host.Pending != null && host.Pending.Id != old, "repeat on changed target");
            Assert(host.Pending is { Risk: Risk.High } && host.LastMessage!.Contains("Beta.txt") &&
                FileText("Alpha") == "before" && FileText("Beta") == "before", "changed file authorization");
            await Finish(true);
            Assert(Last == "replaced Beta.txt" && FileText("Alpha") == "before" && FileText("Beta") == "after",
                "wrong file " + host.LastMessage);
            await Show(shift + 4);
            next = PlanReply(ActionRow("click", label, confirm: true));
            result = await Prompt("Выполни отбор строк в этом окне", Risk.Significant);
            Assert(Last == "decision " + (shift + 4), "model warning ignored");
            await Finish(false);
            Assert(Last == "decision " + (shift + 4), "refusal ignored");
            await Show(shift + 5);
            await Prompt(click, Risk.High);
            await Finish(false);
            Assert(FileText("Alpha") == "before", "filter label masked destruction");
            Console.WriteLine($"Risk {fixture.ProcessName} {label} PASS: local help, ambiguous, model, changed file and refusal");
        }
        await Cases(0);
        host.Configure(settings with { Tools = [Tool.Input] });
        await Show(3);
        var unknown = await Prompt("Нажми ОК", null);
        Assert(unknown.Contains("Какое действие") && Last == "decision 3", "unknown OCR " + unknown);
        await Show(1);
        await Prompt("Нажми ОК", Risk.High);
        await Finish(false);
        Assert(FileText("Alpha") == "before", "image ignored risk");
        await Prompt("Нажми ОК", Risk.High);
        Guid previous = host.Pending!.Id;
        Assert(host.LastMessage!.Contains("распознан по изображению"), "missing OCR warning");
        PostMessageW(handle, 0x8061, 6, 0);
        await Until(() => Last == "moved to Beta", "new path in image");
        host.Respond(previous, true);
        await Until(() => host.Pending != null && host.Pending.Id != previous || !host.Control.Running, "new image consent");
        Assert(host.Pending is { Risk: Risk.High } && FileText("Alpha") == "before" && FileText("Beta") == "before",
            "image reapproval " + host.LastMessage);
        await Finish(false);
        Assert(FileText("Beta") == "before", "stale image authorized");
        await Prompt("Нажми ОК", Risk.High);
        previous = host.Pending!.Id;
        var oldStep = host.Pending.Items.Single();
        PostMessageW(handle, 0x8061, 7, 0);
        await Until(() => Last == "new indicator", "new image, same words");
        host.Respond(previous, true);
        await Until(() => host.Pending != null && host.Pending.Id != previous || !host.Control.Running, "indicator consent");
        Assert(host.Pending is { Risk: Risk.High } && host.Pending.Items.Single().Version != oldStep.Version &&
            host.LastMessage!.Contains("Изображение изменилось") && FileText("Beta") == "before", "pixel authorization");
        host.Respond(previous, true);
        Assert(host.Pending!.Pending, "reused approval id");
        PostMessageW(handle, 0x8061, 8, 0);
        await Until(() => Last == "second button", "ambiguous image");
        await Finish(true);
        Assert(FileText("Beta") == "before" && Last == "second button", "ambiguous goal after approval");
        await Show(0);
        var image = await Prompt("Нажми ОК", null);
        Assert(Last == "applied filter", "image filter " + image);
        Console.WriteLine("Risk visual PASS: OCR only, unknown, high, new target, pixel change, ambiguity, local filter");
        host.Configure(settings);
        // Same control semantics with a different process name, title and caption.
        var original = fixture;
        var originalHandle = handle;
        string folder = Path.Combine(Output, "review-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var exe = original.StartInfo.FileName;
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, "Invoices.*"))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(folder, name == "Invoices.exe" ? "Workshop.exe" : name));
        }
        var launch = new ProcessStartInfo(Path.Combine(folder, "Workshop.exe")) { UseShellExecute = false };
        launch.ArgumentList.Add(Journal);
        using var alternate = Process.Start(launch)!;
        try
        {
            await Until(() => { alternate.Refresh(); return alternate.MainWindowHandle != 0; }, "alternate program");
            fixture = alternate;
            handle = alternate.MainWindowHandle;
            await Cases(10);
        }
        finally
        {
            if (Native.Pid(handle) == alternate.Id) PostMessageW(handle, 0x10, 0, 0);
            if (!alternate.WaitForExit(2000)) alternate.Kill();
            fixture = original;
            handle = originalHandle;
        }
        host.SimulatedProvider = null;
        host.SimulatedOnline = null;
        host.Command(LocalCommand.End);
        Assert(!JournalLines().Contains("unexpected press"), "trial press");
    }
}
