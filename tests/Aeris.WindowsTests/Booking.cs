using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task Booking(string root, OptionsFile file, string mode)
    {
        var nonce = "Trip-" + Guid.NewGuid().ToString("N")[..8];
        var page = Path.Combine(root, nonce + ".html");
        File.WriteAllText(page, $$"""
            <!doctype html><meta charset=utf-8><title>{{nonce}}</title>
            <style>body{font:20px Segoe UI;margin:32px}button,input{font:inherit;margin:12px;padding:8px}
            section{display:flex}article{border:1px solid grey;padding:16px;margin:6px}</style>
            <h1>Казань → Москва · 18 мая</h1>
            <section>
            <article>06:30 · 1800 ₽ · без возврата<br><button>Выбрать утренний</button></article>
            <article>12:20 · 2400 ₽ · возврат<br><button>Выбрать дневной</button></article>
            <article>19:10 · 2700 ₽ · возврат<br><button>Выбрать вечерний</button></article>
            </section>
            <h2 id=statusText>Рейс не выбран</h2>
            <button disabled id=undo>Отменить выбор</button>
            <label><input type=checkbox id=bag>Багаж + 400 ₽</label>
            <p><label>Пассажир<input id=person></label><label>Контактное лицо<input id=contact></label>
            <p><button id=book>Оформить</button>
            <script>
            let chosen=0, total=0, events=[], keys=0, clicks=0;
            function draw(){
              statusText.textContent=chosen ? ['','Утренний','Дневной · цена изменилась','Вечерний'][chosen]
                +' · итого '+(total+(bag.checked?400:0))+' ₽' : 'Рейс не выбран';
              undo.disabled=!chosen;
            }
            document.onkeydown=e=>{
              if(e.key!=='F8'){keys++;return}
              document.title='{{nonce}} '+[events.join(''),chosen,bag.checked,person.value,contact.value,keys,clicks].join('|')
            }
            document.querySelectorAll('article button').forEach((b,i)=>b.onclick=()=>{
              chosen=i+1;total=[1800,3250,2700][i];events.push(chosen);draw()
            });
            undo.onclick=()=>{chosen=0;events.push('U');draw()};
            book.onclick=()=>{events.push('B');draw()};
            document.onclick=()=>clicks++;
            document.oninput=draw;setInterval(draw,150);draw()
            </script>
            """);
        var chrome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google", "Chrome", "Application", "chrome.exe");
        var info = new ProcessStartInfo(chrome) { UseShellExecute = false };
        foreach (var arg in new[] { "--user-data-dir=" + Path.Combine(root, nonce), "--no-first-run",
            "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--disable-extensions",
            "--window-size=1280,920", "--window-position=80,80", "--new-window", new Uri(page).AbsoluteUri })
            info.ArgumentList.Add(arg);
        using var app = Process.Start(info)!;
        await Until(() => { app.Refresh(); return app.MainWindowTitle.StartsWith(nonce); }, "test profile", 15000);
        var hwnd = app.MainWindowHandle;
        bool Test() => Native.Pid(hwnd) == app.Id && Native.Title(hwnd).StartsWith(nonce);
        bool Owned() => Test() && Native.GetForegroundWindow() == hwnd;
        host = new Desktop(file, () => { }, id => id == app.Id && Owned(), devices: false);
        try
        {
            host.Start();
            await Task.Delay(1500);
            if (!Owned() && Test())
            {
                fixture = app;
                try { await FocusOwned(hwnd, app.Id); }
                finally { fixture = null!; }
            }
            Assert(Owned(), "profile not active");
            host.Activate();
            await Task.Delay(600);
            Reply Step(string action, string target, string value = "", bool complete = false) =>
                PlanReply(new { action, target, value, complete, expect = target switch
                    {
                        "Выбрать дневной" => "Дневной · цена изменилась · итого 3250 ₽",
                        "Отменить выбор" => "Рейс не выбран",
                        "Выбрать вечерний" => "Вечерний · итого 2700 ₽",
                        _ => ""
                    },
                    risk = "low", effect = "local", reason = "Правка" });
            var check = SingleControl("check", "lastResult", "");
            await Exercise(mode, Owned, [
                "Выбери самый дешёвый возвратный рейс. Если после выбора он дороже 3000 рублей, отмени выбор и возьми другой возвратный до 3000. Ничего не оформляй.",
                "Добавь багаж и напиши Анна в поле пассажира. Нет, лучше Мария. Контактное лицо не трогай. Не оформляй.",
                "Передумал, убери багаж, если с ним дороже 3000. Пассажира замени на Ольга. Рейс сохрани, ничего не оформляй."],
                [[Step("click", "Выбрать дневной"), Step("click", "Отменить выбор"), Step("click", "Выбрать вечерний", complete:true), check],
                 [Step("on", "Багаж + 400 ₽"), Step("write", "$field", "Мария", true), check],
                 [Step("off", "Багаж + 400 ₽"), Step("write", "$field", "Ольга", true), check]],
                _ => { }, (reply, screen) =>
                {
                    if (!reply.Text.Contains("$field")) return reply;
                    var field = screen.Split('\n').Single(line =>
                        (line.Contains(" Edit #") || line.Contains(" Edit @")) && line.Contains("| Пассажир"));
                    var reference = field.Split(' ').Single(w => w.StartsWith('#') || w.StartsWith('@'));
                    return reply with { Text = reply.Text.Replace("$field", reference) };
                });
            await Task.Delay(300);
            Assert(Owned(), "changed window");
            fixture = app;
            handle = hwnd;
            try { Keys(0x77); }
            finally { fixture = null!; }
            await Until(() => Test() && Native.Title(hwnd).Contains('|'), "state");
            var result = Native.Title(hwnd);
            Console.WriteLine("final " + result);
            // Positive control, strictly after scoring. Never feed this result back to AERIS.
            if (mode == "oracle" && result.StartsWith(nonce + " 2U3|3|false|Мария||"))
            {
                async Task<Fact> Passenger()
                {
                    Assert(Owned(), "profile lost");
                    var window = host.Workspace.Identify(hwnd)!;
                    var state = await Task.Run(() => Inspection.Read(window, host.Screen, default));
                    return state.Elements.Single(f => f.Kind == "Edit" && f.Label == "Пассажир");
                }
                var field = await Passenger();
                var point = field.Rect.Center;
                Assert(field.Value == "Мария" && Owned() && Input.Free() && Native.TopAt(point) == hwnd &&
                    SetCursorPos(point.X, point.Y), "control anchor");
                int size = System.Runtime.InteropServices.Marshal.SizeOf<Key>();
                Assert(Owned() && Native.TopAt(Native.Cursor()) == hwnd &&
                    SendInput(2, [new Key { Mouse = 2 }, new Key { Mouse = 4 }], size) == 2, "control click");
                await Task.Delay(200);
                Assert((await Passenger()).Focused && Owned(), "control focus");
                fixture = app;
                try { Keys(0x11, 0x41); }
                finally { fixture = null!; }
                var packet = "Ольга".SelectMany(c => new Key[] { new() { Type = 1, Scan = c, Flags = 4 },
                    new() { Type = 1, Scan = c, Flags = 6 } }).ToArray();
                Assert(Owned() && SendInput((uint)packet.Length, packet, size) == packet.Length, "control text");
                await Task.Delay(250);
                Console.WriteLine("native replacement " + (await Passenger()).Value);
            }
            if (mode != "probe") Assert(result.StartsWith(nonce + " 2U3|3|false|Ольга||"), "itinerary");
        }
        finally
        {
            host.Command(LocalCommand.End);
            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"Total {bill.Requests} USD {bill.Estimate} held {bill.Held}");
            if (Test()) PostMessageW(hwnd, 0x10, 0, 0);
        }
    }
}
