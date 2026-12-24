using System.Diagnostics;
using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Opt-in live verification for Taskbar/Desktop pointing and Chrome Google search submission.
    static async Task ShellAndBrowserLive()
    {
        var root = Directory.CreateDirectory(Path.Combine(Output, "shell-live")).FullName;
        var file = new OptionsFile(Path.Combine(root, "profile-" + Guid.NewGuid().ToString("N")[..8]));
        file.Save(new Options
        {
            Cloud = new(true, Model.Terra),
            Limits = new(Session: .35m, Month: 1.00m),
            Vision = new(),
            Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) }
        });

        var chromePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google", "Chrome", "Application", "chrome.exe");
        var nonce = "Search-" + Guid.NewGuid().ToString("N")[..8];
        var page = Path.Combine(root, nonce + ".html");
        File.WriteAllText(page, $"<!doctype html><meta charset=utf-8><title>{nonce}</title><h1>Стартовая страница</h1>");
        var info = new ProcessStartInfo(chromePath) { UseShellExecute = false };
        foreach (var arg in new[]
        {
            "--user-data-dir=" + Path.Combine(root, nonce), "--no-first-run",
            "--no-default-browser-check", "--disable-background-networking", "--disable-sync", "--disable-extensions",
            "--window-size=1200,860", "--window-position=120,80", "--new-window", new Uri(page).AbsoluteUri
        })
            info.ArgumentList.Add(arg);
        using var chrome = Process.Start(info)!;
        await Until(() => { chrome.Refresh(); return chrome.MainWindowHandle != 0 && chrome.MainWindowTitle.StartsWith(nonce); }, "chrome startup", 15000);
        var hwnd = chrome.MainWindowHandle;
        var pid = chrome.Id;
        bool Owned() => Native.Pid(hwnd) == pid;

        host = new Desktop(file, () => { }, id => id == pid, devices: false) { AllowShell = true, ForceUnrestricted = true };
        var proxy = new OptionsFile(OptionsFile.Home).Load().Cloud.NetworkProxy();
        using var wire = new Wire();
        using var provider = new ProviderConnection(host.Book, proxy);
        host.SimulatedProvider = new SplitClient("live", provider, wire, () => true);
        var sw = Stopwatch.StartNew();
        host.Trace += name => Console.WriteLine($"+{sw.ElapsedMilliseconds} {name}");
        try
        {
            host.Start();
            await Task.Delay(1200);
            if (Native.GetForegroundWindow() != hwnd)
            {
                fixture = chrome;
                try { await FocusOwned(hwnd, pid); }
                finally { fixture = null!; }
            }
            host.Activate();
            await Task.Delay(500);

            async Task RunPhrase(string phrase, Func<bool> check, string label)
            {
                Console.WriteLine($"=== LIVE PHRASE: {phrase} ===");
                sw.Restart();
                host.Submit(phrase);
                await Until(() => !host.Control.Running || host.Pending != null, label, 30_000);
                Console.WriteLine($"Result ({sw.ElapsedMilliseconds} ms) {host.LastMessage} | Marker={host.Marker.IsVisible}");
                Assert(host.Pending == null, $"{label}: unexpected consent: {host.LastMessage}");
                Assert(check(), $"{label}: check failed (reply={host.LastMessage}, marker={host.Marker.IsVisible})");
                Console.WriteLine($"PASS: {label}");
                await Task.Delay(300);
            }

            await RunPhrase("Покажи мне, где иконка Пуск",
                () => host.Marker.IsVisible && host.LastMessage!.Contains("Пуск", StringComparison.OrdinalIgnoreCase),
                "taskbar-start");

            await RunPhrase("Покажи мне, где иконка Антигравити",
                () => host.Marker.IsVisible && host.LastMessage!.Contains("Antigravity", StringComparison.OrdinalIgnoreCase),
                "taskbar-antigravity");

            await RunPhrase("Покажи мне на рабочем столе, где у меня лежит Блокировки",
                () => host.Marker.IsVisible && host.LastMessage!.Contains("Блокировки", StringComparison.OrdinalIgnoreCase),
                "desktop-file");

            Native.ShowWindowAsync(hwnd, 9);
            await Task.Delay(300);
            if (Native.GetForegroundWindow() != hwnd)
            {
                fixture = chrome;
                try { await FocusOwned(hwnd, pid); }
                finally { fixture = null!; }
            }
            await Task.Delay(300);
            await RunPhrase("Набери в Гугле: горы картинка",
                () =>
                {
                    var title = Native.Title(hwnd);
                    Console.WriteLine($"Chrome title after search: {title}");
                    return title.Contains("горы картинка", StringComparison.OrdinalIgnoreCase) && !title.StartsWith(nonce);
                },
                "chrome-google-search");

            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"SHELL_LIVE PASS calls={bill.Requests} usd={bill.Estimate} held={bill.Held}");
        }
        finally
        {
            host.Command(LocalCommand.End);
            if (Owned()) PostMessageW(hwnd, 0x10, 0, 0);
        }
    }
}
