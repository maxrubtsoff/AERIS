using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static void CheckReferences()
    {
        var field = new Fact("1", "Edit", "Поиск", "", new(10, 10, 50, 40), true, "", null!);
        var other = field with { Id = "2", Rect = new(70, 10, 110, 40) };
        var scan = new Inspection("", [field, other], "");
        Assert(scan.Choice(field.Reference) == field && scan.Choice(other.Reference) == other, "duplicate captions");
        Assert((scan with { Elements = [other] }).Choice(field.Reference) == null, "removed control");
        Assert((scan with { Elements = [field, field] }).Choice(field.Reference) == null, "reference collision");
        Assert((scan with { Elements = [field with { Enabled = false }] }).Choice(field.Reference) == null, "disabled");
        for (int i = 0; i < 10000; i++)
        {
            var id = (field with { Id = i.ToString() }).Reference;
            var text = $"Edit {id} empty [Группа] | Поиск";
            Assert(Inspection.IsReference(id) && Privacy.Clean(text) == text, "reference masked by privacy");
        }
        Console.WriteLine("PASS 10000 references");
    }

    // Explicit, paid runs share a single ledger across processes and days.
    sealed class ContextPlanner(ProviderConnection provider, string scenario) : IModelClient
    {
        internal static readonly Guid Series = new("5665f079-385a-4f20-a81e-735b276445e1");
        int calls;
        public async Task<Reply> AskAsync(Query query, CancellationToken token)
        {
            Assert(query.Model == Model.Terra && ++calls <= (scenario == "shell" ? 1 : 10), "trial boundary");
            var timer = Stopwatch.StartNew();
            var reply = await provider.AskAsync(query with { Session = Series }, token);
            Console.WriteLine($"{timer.ElapsedMilliseconds}ms image={query.Image?.Length ?? 0} " +
                reply.Text[..Math.Min(reply.Text.Length, 650)]);
            return reply;
        }
    }

    static async Task ContextTrial(string scenario)
    {
        Assert(Credentials.Installed(Model.Terra), "missing direct key");
        var root = Directory.CreateDirectory(Path.Combine(Output, "terra-context")).FullName;
        var file = new OptionsFile(root);
        file.Save(new Options { Cloud = new(true, Model.Terra), Limits = new(Session: .50m, Month: .50m) });
        string chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google", "Chrome", "Application", "chrome.exe");
        string page = Path.Combine(root, "catalog.html");
        File.WriteAllText(page, $$"""
            <!doctype html><meta charset="utf-8"><title>Фотостудия</title>
            <style>body{padding:24px;font:18px Arial}section{display:flex;gap:12px}
            fieldset{padding:20px;flex:1}input,button{display:block;padding:9px;margin:9px;width:210px}</style>
            <nav>Главная · Каталог · Отложенные · История · Настройки</nav>
            <h1>Фотостудия</h1><input aria-label="Общий поиск" placeholder="Поиск по сайту">
            <section><fieldset><legend>Люди</legend><label>Поиск<input></label><button>Найти</button></fieldset>
            <fieldset><legend>Фотографии</legend><label>Поиск<input></label><button>Найти</button></fieldset>
            <fieldset><legend>Коллекции</legend><label>Поиск<input></label><button>Найти</button></fieldset></section>
            <h2>Оформление</h2><input placeholder="Подпись"><input placeholder="Ссылка на источник">
            <script>
            let inputs=[...document.querySelectorAll("input")];
            function check() {if ({{(scenario != "fields").ToString().ToLowerInvariant()}}) return; document.title=inputs.some((el,i)=>i!==2 && el.value)?"Ошибка поля":
              inputs[2].value.toLowerCase()==="заснеженные горы"?"Запрос введён":"Фотостудия"}
            document.addEventListener("input", check); setInterval(check,200);
            document.querySelectorAll('button').forEach((el,i)=>el.onclick=()=>{
              document.title=(i===2 && inputs[3].value==="лето" && !inputs[1].value && !inputs[2].value)
                ?"Коллекции открыты":"Ошибка выбора";
              let h=document.createElement("h2");h.textContent="Результаты в разделе " +
                el.parentNode.querySelector("legend").textContent + " по запросу «" + inputs[i+1].value + "»";
              let results=document.createElement("p");results.textContent=["Летний портрет","Летнее небо","Лето у моря · 14 снимков"][i];
              document.body.prepend(h,results);
            });
            </script>
            """);
        async Task<Process> StartBrowser(string address)
        {
            var info = new ProcessStartInfo(chrome) { UseShellExecute = false };
            foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, Guid.NewGuid().ToString("N")),
                "--no-first-run", "--no-default-browser-check", "--disable-background-networking", "--disable-sync",
                "--disable-extensions", "--window-size=1180,800", "--window-position=100,100", "--new-window", address })
                info.ArgumentList.Add(arg);
            var app = Process.Start(info)!;
            await Until(() => { app.Refresh(); return app.MainWindowHandle != 0; }, "profile", 15000);
            return app;
        }
        using var other = await StartBrowser("about:blank");
        using var test = await StartBrowser(scenario is "tab" or "search" ? "chrome://newtab/" : new Uri(page).AbsoluteUri);
        await Task.Delay(750);
        other.Refresh(); test.Refresh();
        var original = other.MainWindowTitle;
        var hwnd = test.MainWindowHandle;
        var existing = scenario == "shell" ? ShellFolder.OpenWindows() : Workspace.WindowHandles();
        int shellPid = ShellFolder.Owner;
        nint created = 0;
        host = new Desktop(file, () => { }, id => id == test.Id || scenario == "shell" && id == shellPid, devices: false);
        if (scenario is "launch" or "session")
        {
            host.FixturePrograms = (await Task.Run(InstalledPrograms.Read)).Where(a =>
                string.Equals(a.Executable, chrome, StringComparison.OrdinalIgnoreCase)).ToArray();
            host.FixtureExecutable = chrome;
        }
        host.FixtureShell = scenario == "shell";
        using var provider = new ProviderConnection(host.Book, new OptionsFile(OptionsFile.Home).Load().Cloud.NetworkProxy());
        host.SimulatedProvider = new ContextPlanner(provider, scenario);
        var steps = new List<string>();
        var timer = new Stopwatch();
        host.Trace += step => { steps.Add(step); Console.WriteLine($"+{timer.ElapsedMilliseconds} {step}"); };
        try
        {
            host.Start();
            await Task.Delay(1500);
            if (Native.GetForegroundWindow() != hwnd && scenario != "shell")
            {
                fixture = test;
                try { await FocusOwned(hwnd, test.Id); }
                finally { fixture = null!; }
            }
            host.Activate();
            await Task.Delay(600);
            async Task<Inspection> ReadUi()
            {
                var app = host.Workspace.Identify(scenario == "session" ? created : hwnd)!;
                Assert(app.Pid == test.Id, "wrong process");
                return await Task.Run(() => Inspection.Read(app, host.Screen, default));
            }
            var task = scenario switch
            {
                "catalog" => "В разделе коллекций найди лето. Нужен результат, не просто заполненная строка.",
                "multi" => "В разделе коллекций введи осень, а в фотографиях лето, нет, лучше зима. В людях ничего не меняй. Не запускай поиск.",
                "chain" => "Открой новую вкладку и напиши в строке поиска северное сияние, не нажимай Enter.",
                "fields" => "В поиске фотографий напиши заснеженные горы, пока не ищи.",
                "search" => "Найди в гугле картинки гор.",
                "tab" => "Введи в строку поиска картинку гор, пока не отправляй.",
                "launch" or "session" => "Открой Google Chrome.",
                _ => "Открой Проводник."
            };
            Assert(Native.GetForegroundWindow() == hwnd || scenario == "shell", "profile lost focus before command");
            timer.Start();
            host.Submit(task);
            await Until(() => host.Pending != null || !host.Control.Running || steps.Contains("offline"), "turn", 90000);
            Console.WriteLine("Result " + host.LastMessage);
            await Task.Delay(400);
            var active = Native.GetForegroundWindow();
            if (scenario == "shell" && steps.Contains("shell-open"))
            {
                var added = ShellFolder.OpenWindows().Except(existing).ToArray();
                Console.WriteLine("New shell windows " + string.Join(", ", added.Select(w =>
                    $"{w}/{Native.Class(w)} pid={Native.Pid(w)} shell={shellPid} visible={Accessible.OnDisplay(w,host.Screen)} fg={w==active}")));
                if (added is [var fresh]) active = fresh;
            }
            if (!existing.Contains(active) && ((scenario is "launch" or "session") && Native.Pid(active) == test.Id ||
                scenario == "shell" && steps.Contains("shell-open") && Native.Pid(active) == shellPid &&
                Native.Class(active) == "CabinetWClass")) created = active;
            if (scenario == "session")
            {
                Assert(created != 0 && steps.Contains("task-verified") && host.Pending == null, "launch before search");
                steps.Clear();
                timer.Restart();
                host.Submit("А теперь найди в гугле картинки гор.");
                await Until(() => host.Pending != null || !host.Control.Running || steps.Contains("offline"), "search", 90000);
                Console.WriteLine("Result " + host.LastMessage);
                await Task.Delay(400);
                Assert(Native.GetForegroundWindow() == created && Native.Title(hwnd).StartsWith("Фотостудия"), "wrong window");
            }
            var after = await ReadUi();
            test.Refresh(); other.Refresh();
            Assert(!other.HasExited && other.MainWindowTitle == original, "other profile changed");
            bool passed = scenario switch
            {
                "catalog" => test.MainWindowTitle.StartsWith("Коллекции открыты") &&
                    after.Elements.Any(f => f.Label.Contains("Лето у моря")) && steps.Count(s => s == "dispatch") == 1,
                "multi" => after.Elements.Where(f => f.Kind == "Edit" && f.Label == "Поиск")
                    .OrderBy(f => f.Rect.Left).Select(f => f.Value.ToLowerInvariant()).SequenceEqual(["", "зима", "осень"]),
                "chain" => after.Elements.Count(f => f.Kind == "TabItem") == 2 &&
                    after.Elements.Any(f => f.Kind == "Edit" && f.Value.ToLowerInvariant() == "северное сияние"),
                "fields" => test.MainWindowTitle.StartsWith("Запрос введён"),
                "tab" => after.Elements.Any(f => f.Kind == "Edit" && f.Value.ToLowerInvariant() == "картинку гор"),
                "search" or "session" => after.Caption.Contains("гор", StringComparison.OrdinalIgnoreCase) &&
                    after.Elements.Any(f => f.Kind == "Edit" && f.Value.Contains("google.com/search?") &&
                        f.Value.Split('?', '&').Any(pair => pair is "udm=2" or "tbm=isch")),
                "launch" or "shell" => created != 0,
                _ => false
            };
            Assert(passed && steps.Contains("task-verified") && host.Pending == null, "unverified " + scenario);
            Console.WriteLine("PASS " + scenario);
        }
        finally
        {
            host.Command(LocalCommand.End);
            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"Total {bill.Requests} USD {bill.Estimate:0.#########} held {bill.Held:0.#########}");
            if (created != 0 && Native.Pid(created) == (scenario == "shell" ? shellPid : test.Id))
                PostMessageW(created, 0x10, 0, 0);
            if (!test.HasExited && Native.Pid(hwnd) == test.Id) PostMessageW(hwnd, 0x10, 0, 0);
            if (!other.HasExited && Native.Pid(other.MainWindowHandle) == other.Id)
                PostMessageW(other.MainWindowHandle, 0x10, 0, 0);
        }
    }
}
