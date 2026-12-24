using System.Diagnostics;
using System.Windows;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Programs()
    {
        host.Switch(Display.All()[0]);
        var settings = host.Options with { Tools = [Tool.Input, Tool.Automation, Tool.Integration],
            Transfer = new(Transfer.Warn, 200, 200), Programs = [], Exclusions = [], Cloud = new CloudSettings() };
        host.Configure(settings);
        host.Activate();
        Process? sample = null;
        int starts = 0;
        void Observe(int pid)
        {
            sample = Process.GetProcessById(pid);
            Volatile.Write(ref secondaryPid, pid);
            starts++;
        }
        void CloseSample()
        {
            if (sample == null) return;
            sample.Refresh();
            if (!sample.HasExited && string.Equals(sample.MainModule?.FileName, host.FixtureExecutable, StringComparison.OrdinalIgnoreCase))
            {
                sample.CloseMainWindow();
                if (!sample.WaitForExit(2000)) { sample.Kill(); sample.WaitForExit(1500); }
            }
            sample.Dispose();
            sample = null;
            Volatile.Write(ref secondaryPid, 0);
        }
        host.FixtureStarted += Observe;
        string folder = Path.Combine(Output, "launch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string source = fixture.StartInfo.FileName;
        string exeName = "AerisSample-" + Guid.NewGuid().ToString("N")[..9] + ".Mail.exe";
        string exe = Path.Combine(folder, exeName);
        foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(source)!, "Invoices.*"))
        {
            string name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(folder, name == "Invoices.exe" ? exeName : name));
        }
        host.FixtureExecutable = exe;
        var app = new RegisteredApp("Почта", exe);
        foreach (var path in new[] { @"\\server\share\tool.exe", @"C:\tools\tool.exe /run", @"C:\tools\..\tool.exe",
            @"C:\tools\script.cmd", @"C:\Windows\System32\cmd.exe", "app.exe" })
        {
            bool refused = false;
            try { RegisteredApp.Validate([app with { Executable = path }]); }
            catch (FormatException) { refused = true; }
            Assert(refused, "unsafe launcher");
        }
        foreach (var purpose in new[] { @"C:\Private", "Пароль: ABC", "настройки\nopen(cmd)", new string('A', 81) })
        {
            bool refused = false;
            try { RegisteredApp.Validate([app with { Purpose = purpose }]); }
            catch (FormatException) { refused = true; }
            Assert(refused, "unsafe description");
        }
        Assert(app.NamedIn("Открой Почта.") && !app.NamedIn("Открой программу Почтамт"), "unrelated name offered");
        async Task<Review> AskToOpen(string command)
        {
            await FocusFixture();
            host.Submit(command);
            await Until(() => host.Pending != null || !host.Control.Running, "offer program", 7500);
            Assert(host.Pending is { Risk: Risk.Significant } && host.LastMessage!.Contains(exeName), "launch offer " + host.LastMessage);
            return host.Pending!;
        }
        async Task Finish() => await Until(() => !host.Control.Running, "launch " + host.LastMessage, 14500);
        try
        {
            host.Configure(settings with { Programs = [app] });
            host.Settings();
            var dialog = host.PreferencesWindow!;
            dialog.Navigate("Программы");
            await Task.Delay(150);
            Render(dialog, "programs");
            dialog.Save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert(host.PreferencesWindow == null && new OptionsFile(host.DataDirectory).Load().Programs.Single() == app, "settings");
            var first = await AskToOpen("Почта");
            host.Respond(first.Id, false);
            await Finish();
            var changed = await AskToOpen("Почта");
            using (var stream = new FileStream(exe, FileMode.Append, FileAccess.Write)) stream.WriteByte(0x20);
            host.Respond(changed.Id, true);
            await Finish();
            Assert(host.LastMessage!.Contains("изменилась") && starts == 0, "started modified file");
            File.Copy(source, exe, true);
            host.Configure(settings with { Programs = [app], Exclusions = [new(ExclusionType.Application, exeName)] });
            host.Submit("Открой приложение Почта");
            await Until(() => !host.Control.Running || host.Pending != null, "excluded executable");
            Assert(host.LastMessage == Desktop.Excluded && host.Pending == null && starts == 0, "excluded program");
            host.Configure(settings with { Programs = [app], Tools = [Tool.Input, Tool.Automation] });
            host.Submit("Открой приложение Почта");
            await Finish();
            Assert(host.LastMessage == Desktop.NoTools, "integration disabled");
            host.Configure(settings with { Programs = [app] });
            await AskToOpen("Почта");
            host.Command(LocalCommand.Stop);
            host.Respond(first.Id, true);
            await Task.Delay(200);
            Assert(starts == 0, "late start");

            foreach (var (purpose, mode, name, request, proof) in new[]
            {
                ("Почтовый ящик", 0, "Маяк", "Найди последнее актуальное письмо по поставке", "M41"),
                ("Задачи Bitrix", 2, "Работа", "Покажи мои открытые задачи в Bitrix", "T28"),
                ("Переписка", 3, "MAX", "Открой MAX и прочитай последнее сообщение в чате", "48 мест")
            })
            {
                int count = starts;
                File.WriteAllText(Path.Combine(folder, "list.mode"), mode.ToString());
                var registered = app with { Purpose = purpose, Name = name };
                var unrelated = new RegisteredApp("Кедр", Path.Combine(folder, "Other.exe"), "Атлас горных вершин");
                var excluded = new RegisteredApp("Кристалл", Path.Combine(folder, "Closed.exe"), "Личная библиотека");
                host.Configure(settings with { Programs = [unrelated, excluded, app, registered],
                    Exclusions = [new(ExclusionType.Application, excluded.ProcessName)] });
                double time;
                bool named = registered.NamedIn(request);
                Reply Catalog(PromptSnapshot q)
                {
                    Assert(q.Available.Split(' ').Contains("programs") && !q.Available.Contains(registered.Key) &&
                        !q.Available.Contains(registered.Purpose) && !q.Available.Contains(unrelated.Key) &&
                        !q.Available.Contains(folder), "eager application disclosure " + q);
                    return PlanReply(ActionRow("programs", ""));
                }
                Reply Choose(PromptSnapshot q)
                {
                    if (named)
                    {
                        Assert(q.Available.Contains(registered.Key) && !q.Available.Contains(registered.Purpose) &&
                            !q.Available.Contains(unrelated.Key) && !q.Available.Contains(folder), "named program " + q);
                        return PlanReply(ActionRow("open", registered.Key));
                    }
                    Assert(q.Available == "answer ask open" && !q.HasMedia && q.History == "" && q.LastResult == "" &&
                        q.Screen == $"p1 {unrelated.Description}\np2 {registered.Description}", "catalog data " + q);
                    return PlanReply(ActionRow("open", "p2"));
                }
                Func<PromptSnapshot, Reply> read = mode switch { 0 => ReadMail, 2 => ReadTasks, _ => ReadChat };
                using (var model = named ? new ScriptedPlanner(Choose, read) : new ScriptedPlanner(Catalog, Choose, read))
                {
                    if (named)
                    {
                        await FocusFixture();
                        time = timer.Elapsed.TotalMilliseconds;
                        host.Submit(request);
                        await Until(() => host.Pending != null || !host.Control.Running, "named launch", 14500);
                        Assert(host.Pending == null, "unexpected launch confirmation");
                    }
                    else
                    {
                        var offer = await AskToOpen(request);
                        time = timer.Elapsed.TotalMilliseconds;
                        host.Respond(offer.Id, true);
                    }
                    await Finish();
                    model.Verify(named ? 2 : 3);
                }
                Assert(starts == count + 1 && sample != null && Native.Pid(Native.GetForegroundWindow()) == sample.Id &&
                    host.LastMessage!.Contains(proof), "read started " + purpose + " " + host.LastMessage);
                Console.WriteLine($"Launch {purpose} verified in {timer.Elapsed.TotalMilliseconds - time:F1} ms");
                if (mode == 0)
                {
                    await FocusFixture();
                    using var model = new ScriptedPlanner(Catalog, Choose);
                    host.Submit(request);
                    await Until(() => host.Pending != null || !host.Control.Running, "indirect foreground");
                    Assert(host.Pending != null && Native.GetForegroundWindow() == handle, "focus before approval");
                    host.Respond(host.Pending!.Id, false);
                    await Finish();
                    Assert(Native.GetForegroundWindow() == handle && starts == count + 1, "refusal changed focus");
                    model.Verify(2);
                }
                await FocusFixture();
                host.Submit($"Перейди в приложение {app.ProcessName}.");
                await Finish();
                Assert(starts == count + 1 && Native.Pid(Native.GetForegroundWindow()) == sample!.Id, "process name truncated");
                await FocusFixture();
                host.Submit("Открой " + name);
                await Finish();
                Assert(starts == count + 1 && Native.Pid(Native.GetForegroundWindow()) == sample!.Id, "duplicate launch " + host.LastMessage);
                if (Display.All().Length > 1)
                {
                    host.Switch(Display.All()[1]);
                    host.Submit("Открой " + name);
                    await Finish();
                    Assert(starts == count + 1 && host.LastMessage!.Contains("уже запущена"), "other monitor " + host.LastMessage);
                    host.Switch(Display.All()[0]);
                }
                CloseSample();
            }
            int requested = 0;
            host.Configure(settings with { Programs = [app] });
            host.SimulatedProvider = new MeteredClient(host.Book, (q, _) =>
            {
                Assert(!q.Text.Contains(folder) && !q.Text.Contains(exeName), "leaked program path");
                requested++;
                return Task.FromResult(PlanReply(ActionRow("open", "почта", confirm: true)));
            });
            await FocusFixture();
            host.Submit("Открой приложение со списком новостей");
            await Finish();
            Assert(requested == 1 && starts == 3 && host.LastMessage!.Contains("Уточните"), "model selected unmentioned app");
            host.Submit("Открой программу Почтамт");
            await Finish();
            Assert(requested == 2 && starts == 3 && host.LastMessage!.Contains("Уточните"), "alias was a substring");
            var selection = await AskToOpen("Открой программу Почта и проверь состояние");
            host.Respond(selection.Id, false);
            await Finish();
            Assert(requested == 3 && starts == 3, "refused plan started app");
            host.SimulatedProvider = null;
            await DiscoveredPrograms(app, () => starts, CloseSample);
            await ProgramChoices(app, folder, () => starts);
            Console.WriteLine("Programs PASS: 5 isolated launches, protected path, consent, stop, changed binary, exclusions and foreground");
        }
        finally
        {
            CloseSample();
            host.FixtureExecutable = null;
            host.FixtureStarted -= Observe;
            host.SimulatedProvider = null;
            host.Command(LocalCommand.End);
            host.Configure(settings);
        }
    }
}
