using Aeris.Core;
using Aeris.Files;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal FileProgress? FileWindow { get; private set; }
    bool quitAfterFile;
    Task filesIdle = Task.CompletedTask;

    bool CanUse(FileTool tool) => Options.Tools.Contains(Tool.Integration) &&
        Protection.Allows(new(tool.App, "file")) && Protection.Allows(new(tool.Helper, "file"));

    async Task<Report> Transform(Job job, Step step)
    {
        if (!Options.Tools.Contains(Tool.Integration)) return new(NoTools, true);
        var tool = Options.FileTools.SingleOrDefault(t => t.Name.Equals(step.Target, StringComparison.OrdinalIgnoreCase));
        if (tool == null || !CanUse(tool)) return new(Excluded, true);
        if (FileSelection.Parse(step.Value) is not { } day)
            return new("Уточните, какой исходный файл использовать.", true);
        var ct = job.Cancellation;
        bool background = Options.Mode(tool.App) == Access.Background && Options.Mode(tool.Helper) == Access.Background;
        var screen = Screen;
        var first = await Control.WaitAsync(job, background, Waiting);
        if (!Control.Valid(first) || Screen != screen || !CanUse(tool)) return new(Changed, true);
        var panel = new FileProgress(tool.App, tool.Name, tool.Target, !background, () => Command(LocalCommand.Stop));
        FileWindow = panel;
        panel.Left = screen.Work.Center.X / screen.Scale - panel.Width / 2;
        panel.Top = screen.Work.Center.Y / screen.Scale - 110;
        panel.Show();
        var box = panel.Bounds();
        var h = panel.Hwnd();
        panel.Place(screen.Work.Clamp(new(screen.Work.Center.X - box.Width / 2, screen.Work.Center.Y - box.Height / 2),
            box.Width, box.Height));
        if (!background) panel.Activate();
        var surface = new Surface(tool.App, $"{Environment.ProcessId}.{h:x}");
        bool Allowed() => !closed && screen == Screen && Protection.Allows(surface) && Options.FileTools.Contains(tool) &&
            CanUse(tool) && Accessible.OnDisplay(h, screen);
        bool Live(Permit pass) => Control.Valid(pass) && Allowed() && (background || Native.GetForegroundWindow() == h);

        async Task<Permit> Ready(string status)
        {
            panel.Phase.Text = status;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!Allowed()) throw new ToolProblem("Экран или доступ изменился. Оригинал сохранён.");
                if (!background && Native.GetForegroundWindow() != h)
                {
                    if (Native.GetForegroundWindow() == Panel.Hwnd()) Panel.Hide();
                    Control.NeedForeground(job);
                }
                var pass = await Control.WaitAsync(job, background, Waiting);
                if (Panel.IsVisible) Panel.Hide();
                if (!background && Native.GetForegroundWindow() != h && Control.Valid(pass))
                {
                    panel.Activate();
                    if (Native.GetForegroundWindow() != h)
                    {
                        Message($"Выберите окно «{tool.Name}» в AERIS для продолжения.");
                        await Task.Delay(150, ct);
                        continue;
                    }
                }
                if (Live(pass)) return pass;
            }
        }

        Task<SelectedFiles> Resolve() => Task.Run(() => tool.Resolve(day, ct), ct);

        async Task<SelectedFiles?> ReviewFiles()
        {
            bool changed = false;
            while (true)
            {
                var ready = await Ready("Сверяю файлы и программу…");
                var selected = await Resolve();
                if (!Live(ready)) continue;
                var operation = selected.Operation(surface, step.Impact);
                var group = Review.Groups(job, [operation]).Single();
                panel.Phase.Text = "Сверяю поручение с выбранным файлом…";
                var prompt = (changed ? "Файл изменился. " : "") + "Заменить файл с помощью подключённого инструмента?";
                if (!await Ask(job, group, prompt)) return null;
                var again = await Ready("Повторно сверяю данные…");
                var latest = await Resolve();
                if (Live(again) && selected == latest && group.Consume(job, latest.Operation(surface, step.Impact)))
                    return latest;
                changed = true;
            }
        }

        FileTransaction? work = null;
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        filesIdle = idle.Task;
        try
        {
            var accepted = await ReviewFiles();
            if (accepted == null) return Report.Cancelled;
            await Ready("Создаю рабочие копии…");
            work = new FileTransaction(accepted);
            await Task.Run(() => work.Prepare(ct), ct);
            await Ready("Инструмент обрабатывает копию…");
            Trace?.Invoke("file-tool-run");
            await Task.Run(() => work.Apply(ct), ct);
            await Ready("Сверяю результат с инструментом…");
            var result = HideLocalPaths(await Task.Run(() => work.Verify(ct), ct));
            Trace?.Invoke("file-tool-verified");
            var final = await Ready("Сверяю исходные файлы перед заменой…");
            if (await Resolve() != accepted || !Live(final))
                return new("Файлы или доступ изменились. Исходный файл сохранён.", true);
            string backup = await Task.Run(() => work.Install(() => Live(final), ct), ct);
            Trace?.Invoke("file-tool-installed");
            return Report.Confirmed($"Проверено. {result}.\nПредыдущий файл сохранён рядом под именем {backup}.");
        }
        catch (ToolProblem issue) { return new(issue.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or
            InvalidDataException or System.ComponentModel.Win32Exception or ArgumentException or BadImageFormatException)
        {
            return new("Не удалось завершить операцию. Проверьте программу, свободное место и доступ к файлам.", true);
        }
        finally
        {
            panel.Exiting = true;
            panel.Close();
            if (work != null)
            {
                await Task.Run(work.Dispose);
                if (work.CleanupFailed && !closed) Panel.Mic.Text = "Проверьте временную папку .aeris-… рядом с исходным файлом.";
            }
            FileWindow = null;
            idle.TrySetResult();
            if (quitAfterFile)
            {
                quitAfterFile = false;
                _ = ui.InvokeAsync(quit);
            }
        }
    }
}
