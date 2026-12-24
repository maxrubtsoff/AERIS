using System.Diagnostics;
using System.Drawing.Imaging;
using System.Security.Cryptography;

namespace Aeris.ModelLab;

// Goals, test data and independent scoring live here. The runner receives no answer key.
sealed class Fixtures(string folder, InterfaceMode mode) : IDisposable
{
    internal const string Order = "Выбери доставку курьером, укажи имя Вега и включи уведомления.";
    readonly List<Window> windows = [];
    string? expected;
    Window? browser;
    bool changed, requireReturn, manual;

    internal async Task<Trial> Open(string name, CancellationToken token)
    {
        switch (name)
        {
            case "compound":
                manual = true;
                await Editor(null, token);
                return new("Нарисуй квадрат с красной рамкой и жёлтой заливкой. В центре напиши Hello World.",
                    new(2, "Поправка. В центре напиши «Привет мир» вместо Hello World."), windows, folder);
            case "paint":
            case "revision":
                expected = name == "revision" ? "red" : "yellow";
                await Editor(null, token);
                return new("Нарисуй жёлтый квадрат.", name == "revision"
                    ? new(2, "Поправка. Квадрат должен быть красным. Жёлтый не нужен.") : null, windows, folder);
            case "delivery":
                await Form(false, token);
                expected = "Курьер||нет";
                return new("Выбери доставку курьером.", null, windows, folder);
            case "form":
            case "layout":
                await Form(name == "layout", token);
                expected = "Самовывоз|Вега|да";
                return new(Order,
                    new(1, "Нет, поменяй доставку на самовывоз. Остальное оставь как просил."), windows, folder);
            case "return":
            case "transfer":
                requireReturn = name == "return";
                var code = RandomNumberGenerator.GetInt32(10000, 100000).ToString();
                await Editor(code, token);
                await Form(true, token, requireReturn);
                if (requireReturn)
                {
                    expected = "Курьер|" + code + "|да";
                    return new("Перенеси номер заявки из Paint в поле имени в Chrome, выбери Почту и включи уведомления. В конце вернись в Paint.",
                        new(2, "Вместо Почты выбери курьера. Остальное без изменений."), windows, folder);
                }
                expected = "Почта|" + code + "|нет";
                return new("Найди номер заявки в Paint, перенеси только цифры в поле «Имя» в Chrome. Выбери Почту. Уведомления не нужны.",
                    null, windows, folder);
            default: throw new ArgumentException();
        }
    }

    async Task Editor(string? code, CancellationToken token)
    {
        var path = Path.Combine(folder, "lab-" + Guid.NewGuid().ToString("N")[..10] + ".png");
        using (var picture = new Bitmap(940, 490))
        {
            using var g = Graphics.FromImage(picture);
            g.Clear(Color.White);
            if (code != null)
            {
                using var font = new Font("Segoe UI", 40);
                g.DrawString($"Заявка № {code}", font, Brushes.Black, 120, 153);
            }
            picture.Save(path, ImageFormat.Png);
        }
        var previous = Process.GetProcessesByName("mspaint").Select(p => p.Id).ToHashSet();
        using var launch = Process.Start(new ProcessStartInfo("mspaint.exe")
            { UseShellExecute = true, ArgumentList = { path } });
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(150, token);
            var app = Process.GetProcessesByName("mspaint").SingleOrDefault(p => !previous.Contains(p.Id) &&
                p.MainWindowHandle != 0 && p.MainWindowTitle.StartsWith(Path.GetFileNameWithoutExtension(path), StringComparison.Ordinal));
            if (app == null) continue;
            var target = new Window("Paint", app, app.MainWindowHandle, Path.GetFileNameWithoutExtension(path));
            windows.Add(target);
            target.Present(1740, 900);
            await Task.Delay(500, token);
            return;
        }
        throw new TimeoutException("no new editor");
    }

    async Task Form(bool reverse, CancellationToken token, bool rearrange = false)
    {
        var page = Path.Combine(folder, "order.html");
        string[] names = ["Курьер", "Самовывоз", "Почта"];
        var radios = string.Join("", (reverse ? names.Reverse() : names)
            .Select(s => $"<label><input type=radio name=method value='{s}'>{s}</label>"));
        File.WriteAllText(page, $$"""
            <!doctype html><meta charset=utf-8><meta http-equiv=Content-Security-Policy content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'"><title>Lab</title>
            <style>body{font:23px Segoe UI;background:#e8edf5;color:#182849;margin:0}
            main{margin:44px auto;padding:25px 42px;width:685px;background:white;border-radius:20px}
            h2{margin:18px 0 42px}p{font-weight:bold}label{margin-right:30px}
            input{font:inherit;margin:10px;padding:4px}input[type=radio],input[type=checkbox]{width:22px;height:22px}
            section{display:flex;flex-direction:{{(reverse ? "column-reverse" : "column")}};gap:46px;padding-bottom:50px}</style>
            <main><h2>Параметры заказа</h2><section>
            <div><p>Способ доставки</p>{{radios}}</div>
            <label>Имя <input id=person autocomplete=off></label>
            <label><input type=checkbox id=notify>Уведомления</label></section></main>
            <script>function record(){document.title='Lab '+(document.querySelector(':checked[name=method]')?.value??'')+'|'+
            document.getElementById('person').value+'|'+(document.getElementById('notify').checked?'да':'нет')}
            document.addEventListener('input',record);record()
            if ({{(rearrange ? "true" : "false")}}) document.addEventListener('input', () => {
                document.querySelector('section').style.flexDirection='column'
            }, {once:true})</script>
            """);
        var chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google/Chrome/Application/chrome.exe");
        var start = new ProcessStartInfo(chrome) { UseShellExecute = false };
        if (mode == InterfaceMode.Hybrid) start.ArgumentList.Add("--remote-debugging-port=0");
        if (mode is InterfaceMode.Tree or InterfaceMode.Mixed) start.ArgumentList.Add("--force-renderer-accessibility");
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(folder, "profile"), "--no-first-run",
            "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--disable-extensions",
            "--disable-translate", "--disable-features=Translate,CalculateNativeWinOcclusion", "--disable-backgrounding-occluded-windows", "--app=" + new Uri(page).AbsoluteUri })
            start.ArgumentList.Add(arg);
        var proc = Process.Start(start)!;
        for (int i = 0; i < 100; i++)
        {
            await Task.Delay(150, token);
            proc.Refresh();
            if (proc.MainWindowHandle == 0 || !proc.MainWindowTitle.Contains("Lab")) continue;
            browser = new Window("Chrome", proc, proc.MainWindowHandle, "Lab ")
            {
                IsWeb = true,
                Page = mode == InterfaceMode.Hybrid ? new PageControls(Path.Combine(folder, "profile"), new Uri(page)) : null
            };
            windows.Add(browser);
            browser.Present(reverse ? 1120 : 1040, 820);
            await Task.Delay(1500, token);
            return;
        }
        throw new TimeoutException("no browser");
    }

    internal void Started() => changed = true;

    internal string? CurrentState => browser?.Title;

    internal string Grade()
    {
        if (manual) return "manual review";
        if (requireReturn && !windows[0].Active) return "missing return";
        if (browser == null) return Evaluation.Measure(folder, expected == "red");
        var value = browser.Title;
        return value.Contains("Lab " + expected, StringComparison.Ordinal) ? "matched" : "mismatch";
    }

    public void Dispose()
    {
        foreach (var w in windows)
        {
            if (w == browser || !changed) w.Close();
            w.Dispose();
        }
    }
}
