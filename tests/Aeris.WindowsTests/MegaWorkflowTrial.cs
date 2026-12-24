using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Aeris.Cloud;
using Aeris.Core;
using Aeris.Windows;
using Microsoft.Win32;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // Live multi-step, cross-window, multi-tool end-to-end stress test:
    // 1) Download a long-named image in real Chrome -> switch to Chat window ->
    //    open native Windows OpenFileDialog (defaulting to a DIFFERENT folder) ->
    //    discover the downloaded file via universal tools -> attach -> click "Отправить".
    // 2) Compound multi-tool task: clock + files(downloads, newest) -> write two lines into editor ->
    //    select all -> copy to Windows clipboard.
    static async Task MegaWorkflowLive()
    {
        var root = Directory.CreateDirectory(Path.Combine(Output, "mega-live")).FullName;
        var profileDir = Path.Combine(root, "profile-" + Guid.NewGuid().ToString("N")[..8]);
        var file = new OptionsFile(profileDir);
        file.Save(new Options
        {
            Cloud = new(true, Model.Terra),
            Limits = new(Session: .60m, Month: 2.00m),
            Vision = new(),
            Shortcuts = new() { [LocalCommand.Stop] = new(7, 0x79) }
        });

        var downloadsDir = Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
            "{374DE290-123F-4565-9164-39C4925E467B}", null) as string
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        downloadsDir = Environment.ExpandEnvironmentVariables(downloadsDir);

        var uniqueTag = Guid.NewGuid().ToString("N")[..8];
        // Deliberately >= 32 ASCII chars before .png to verify Privacy.opaque no longer hides real filenames.
        var downloadName = $"mountain_photo_2026_hd_wallpaper_{uniqueTag}.png";
        var expectedDownloadPath = Path.Combine(downloadsDir, downloadName);
        var startedUtc = DateTime.UtcNow;
        var priorDownloads = Directory.EnumerateFiles(downloadsDir, "*.png").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var decoyFolder = Directory.CreateDirectory(Path.Combine(root, "decoy-" + uniqueTag)).FullName;
        File.WriteAllText(Path.Combine(decoyFolder, "readme.txt"), "wrong folder");

        // 1x1 valid PNG (red pixel) as data URI for instant local Chrome download.
        const string pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAADklEQVQI12P4z8DwHwgABXgB/W0n2pQAAAAASUVORK5CYII=";
        var page = Path.Combine(root, $"gallery-{uniqueTag}.html");
        File.WriteAllText(page, $$"""
            <!doctype html>
            <meta charset="utf-8">
            <title>Галерея {{uniqueTag}}</title>
            <body style="font-family:Segoe UI;padding:32px;background:#f8fafc;">
              <h1>Фото гор</h1>
              <img src="data:image/png;base64,{{pngBase64}}" width="160" height="160" style="border:2px solid #334155;display:block;margin-bottom:20px;">
              <a id="dl" href="data:image/png;base64,{{pngBase64}}" download="{{downloadName}}"
                 style="display:inline-block;padding:14px 26px;background:#2563eb;color:white;font-size:18px;text-decoration:none;border-radius:8px;">
                Скачать картинку
              </a>
            </body>
            """);

        var chromePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Google", "Chrome", "Application", "chrome.exe");
        var chromeInfo = new ProcessStartInfo(chromePath) { UseShellExecute = false };
        var chromeUserData = Path.Combine(root, "chrome-" + uniqueTag);
        Directory.CreateDirectory(Path.Combine(chromeUserData, "Default"));
        File.WriteAllText(Path.Combine(chromeUserData, "Default", "Preferences"),
            System.Text.Json.JsonSerializer.Serialize(new
            {
                download = new { default_directory = downloadsDir, prompt_for_download = false }
            }));
        foreach (var arg in new[]
        {
            "--user-data-dir=" + chromeUserData, "--no-first-run", "--no-default-browser-check",
            "--disable-background-networking", "--disable-sync", "--disable-extensions",
            "--window-size=1100,780", "--window-position=80,60", "--new-window", new Uri(page).AbsoluteUri
        })
            chromeInfo.ArgumentList.Add(arg);

        using var chrome = Process.Start(chromeInfo)!;
        await Until(() => { chrome.Refresh(); return chrome.MainWindowHandle != 0 && chrome.MainWindowTitle.Contains(uniqueTag); }, "chrome startup", 15000);
        var chromeHwnd = chrome.MainWindowHandle;
        var chromePid = chrome.Id;

        // Build a real WPF Chat window that opens the genuine native Windows OpenFileDialog in the decoy folder!
        string? attachedFile = null;
        string? sentFile = null;
        var statusText = new TextBlock { Text = "Вложение не выбрано", Margin = new Thickness(0, 8, 0, 12), FontSize = 15 };
        var attachBtn = new Button { Content = "Прикрепить фото", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 0, 10, 0), FontSize = 15 };
        var sendBtn = new Button { Content = "Отправить", Padding = new Thickness(14, 8, 14, 8), FontSize = 15, IsEnabled = false };
        var editor = new TextBox
        {
            AcceptsReturn = true,
            Height = 140,
            FontSize = 15,
            Margin = new Thickness(0, 14, 0, 0),
            Name = "Заметка"
        };
        System.Windows.Automation.AutomationProperties.SetName(editor, "Поле заметки");
        var chatWin = new Window
        {
            Title = "Чат с коллегой",
            Width = 620,
            Height = 420,
            Left = 180,
            Top = 140,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children =
                {
                    new TextBlock { Text = "Чат: отправка фото и заметок", FontSize = 18, FontWeight = FontWeights.SemiBold },
                    statusText,
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { attachBtn, sendBtn } },
                    new TextBlock { Text = "Заметка:", Margin = new Thickness(0, 14, 0, 2), FontSize = 14 },
                    editor
                }
            }
        };
        attachBtn.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog
            {
                Title = "Выбор фото",
                InitialDirectory = decoyFolder,
                Filter = "Изображения|*.png;*.jpg;*.jpeg;*.webp|Все файлы|*.*"
            };
            if (dlg.ShowDialog(chatWin) == true)
            {
                attachedFile = dlg.FileName;
                statusText.Text = "Прикреплено: " + Path.GetFileName(attachedFile);
                sendBtn.IsEnabled = true;
            }
        };
        sendBtn.Click += (_, _) =>
        {
            if (attachedFile != null)
            {
                sentFile = attachedFile;
                statusText.Text = "Отправлено: " + Path.GetFileName(sentFile);
            }
        };
        chatWin.Show();
        var chatHwnd = new WindowInteropHelper(chatWin).Handle;

        var selfPid = Environment.ProcessId;
        host = new Desktop(file, () => { }, id => id == chromePid || id == selfPid, devices: false)
        {
            AllowShell = true,
            ForceUnrestricted = true
        };
        host.Workspace.Documents[chatHwnd] = new AppWindow(chatHwnd, selfPid, new Surface("Чат", "chat-" + uniqueTag));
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
            if (Native.GetForegroundWindow() != chromeHwnd)
            {
                fixture = chrome;
                try { await FocusOwned(chromeHwnd, chromePid); }
                finally { fixture = null!; }
            }
            host.Activate();
            await Task.Delay(500);

            // === SCENARIO 1: Chrome Download -> Switch to Chat -> Native OpenFileDialog -> Pick from Downloads -> Send ===
            Console.WriteLine("=== MEGA SCENARIO 1: Download in Chrome -> Attach in Chat -> Send ===");
            sw.Restart();
            host.Submit("Скачай картинку на этой странице в Chrome, потом переключись в окно «Чат с коллегой», нажми «Прикрепить фото», выбери только что скачанную картинку из папки Загрузки и нажми «Отправить»");
            await Until(() => !host.Control.Running || host.Pending != null, "mega-scenario-1", 120_000);
            var actualDownloaded = File.Exists(expectedDownloadPath) ? expectedDownloadPath
                : Directory.EnumerateFiles(downloadsDir, "*.png")
                    .Where(p => !priorDownloads.Contains(p) || File.GetLastWriteTimeUtc(p) >= startedUtc)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            var actualName = actualDownloaded != null ? Path.GetFileName(actualDownloaded) : downloadName;
            Console.WriteLine($"Scenario 1 ({sw.ElapsedMilliseconds} ms) Reply={host.LastMessage} | Downloaded={actualDownloaded} | Attached={attachedFile} | Sent={sentFile}");
            Assert(host.Pending == null, $"Scenario 1 unexpected consent: {host.LastMessage}");
            Assert(actualDownloaded != null && File.Exists(actualDownloaded), $"Scenario 1 no new PNG downloaded into {downloadsDir}");
            Assert(string.Equals(sentFile, actualDownloaded, StringComparison.OrdinalIgnoreCase),
                $"Scenario 1 expected sent file '{actualDownloaded}', got '{sentFile}' (attached='{attachedFile}')");
            Console.WriteLine($"PASS: mega-scenario-1 (Chrome download '{actualName}' -> Chat -> OpenFileDialog -> Downloads -> Send)");

            // === SCENARIO 2: Multi-tool continuation (clock + files) -> Multiline input -> Ctrl+A -> Clipboard Copy ===
            Console.WriteLine("=== MEGA SCENARIO 2: Multi-tool (clock + files) -> Multiline edit -> Copy to clipboard ===");
            if (Native.GetForegroundWindow() != chatHwnd) chatWin.Activate();
            await Task.Delay(300);
            Clipboard.Clear();
            sw.Restart();
            host.Submit("Узнай текущее время и имя самого нового файла в папке Загрузки, затем введи в «Поле заметки» две строки: на первой строке время, на второй имя файла, выдели всё в этом поле и скопируй в буфер обмена");
            await Until(() => !host.Control.Running || host.Pending != null, "mega-scenario-2", 90_000);
            var editorText = editor.Text;
            var clipText = Clipboard.ContainsText() ? Clipboard.GetText() : "";
            Console.WriteLine($"Scenario 2 ({sw.ElapsedMilliseconds} ms) Reply={host.LastMessage}");
            Console.WriteLine($"Editor text:\n{editorText}");
            Console.WriteLine($"Clipboard text:\n{clipText}");
            Assert(host.Pending == null, $"Scenario 2 unexpected consent: {host.LastMessage}");
            Assert(editorText.Contains(actualName, StringComparison.OrdinalIgnoreCase), $"Scenario 2 editor missing filename '{actualName}': '{editorText}'");
            Assert(editorText.Contains(':') && editorText.Contains('\n'), $"Scenario 2 editor missing time or newline: '{editorText}'");
            Assert(clipText.Contains(actualName, StringComparison.OrdinalIgnoreCase), $"Scenario 2 clipboard missing filename '{actualName}': '{clipText}'");
            Console.WriteLine("PASS: mega-scenario-2 (clock + files -> multiline edit -> clipboard)");

            var bill = host.Book.Read(Period.Session, ContextPlanner.Series);
            Console.WriteLine($"MEGA_LIVE PASS calls={bill.Requests} usd={bill.Estimate} held={bill.Held}");
        }
        finally
        {
            host.Command(LocalCommand.End);
            host.Workspace.Documents.TryRemove(chatHwnd, out _);
            chatWin.Close();
            if (Native.Pid(chromeHwnd) == chromePid) PostMessageW(chromeHwnd, 0x10, 0, 0);
            foreach (var f in Directory.EnumerateFiles(downloadsDir, "*.png")
                .Where(p => !priorDownloads.Contains(p) || p.Equals(expectedDownloadPath, StringComparison.OrdinalIgnoreCase)))
                try { File.Delete(f); } catch { }
        }
    }
}
