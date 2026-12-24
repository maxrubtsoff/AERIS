using System.Windows;
using System.Windows.Controls;
using Aeris.Core;
using Aeris.Recording;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Preferences
{
    void RecordingPage()
    {
        var r = edit.Recording;
        Card(AppLocale.T("Локальная запись сеансов", "Local Session Recording"), () =>
        {
            Toggle(AppLocale.T("Записывать экран локально", "Record screen locally"), r.Enabled, v => edit.Recording = edit.Recording with { Enabled = v });
            Toggle(AppLocale.T("Шифровать (DPAPI)", "Encrypt (DPAPI)"), r.Encrypt, v => edit.Recording = edit.Recording with { Encrypt = v });
            Select(AppLocale.T("После сеанса", "After session"),
                [AppLocale.T("Удалить", "Delete"), AppLocale.T("Спросить", "Ask"), AppLocale.T("Сохранить в архиве", "Save to archive")],
                (int)r.After,
                i => edit.Recording = edit.Recording with { After = (Retention)i });
            Number(AppLocale.T("Кадров/с, до", "Max FPS"), r.Rate, 1, 12, v => edit.Recording = edit.Recording with { Rate = v });
            Toggle(AppLocale.T("Сохранять цвета рисунков", "Preserve annotation colors"), r.Illustrations,
                v => edit.Recording = edit.Recording with { Illustrations = v });

            Group(AppLocale.T("Звук", "Audio"));
            Toggle(AppLocale.T("Микрофон", "Microphone"), r.Microphone, v => edit.Recording = edit.Recording with { Microphone = v });
            Toggle(AppLocale.T("Звук активного окна", "Active window audio"), r.SystemAudio, v => edit.Recording = edit.Recording with { SystemAudio = v });

            Group(AppLocale.T("Архив", "Archive"));
            Number(AppLocale.T("Хранить, дней", "Keep for (days)"), r.Days, 1, 3650, v => edit.Recording = edit.Recording with { Days = v });
            Number(AppLocale.T("Лимит, МБ", "Size limit (MB)"), r.MaxMiB, 1, 1_000_000, v => edit.Recording = edit.Recording with { MaxMiB = v });

            string folder = r.Folder;
            var path = Label(r.Location(desktop.DataDirectory));
            var choose = new Button { Content = AppLocale.T("Папка…", "Folder…"), Margin = new(0, 0, 6, 0) };
            var reset = new Button { Content = AppLocale.T("Сбросить", "Reset") };
            choose.Click += (_, _) =>
            {
                var dialog = new OpenFolderDialog { Title = AppLocale.T("Папка записей", "Recordings folder"), Multiselect = false };
                if (dialog.ShowDialog(this) == true) path.Text = folder = dialog.FolderName;
            };
            reset.Click += (_, _) =>
            {
                folder = "";
                path.Text = new RecordingOptions().Location(desktop.DataDirectory);
            };
            apply.Add(() => edit.Recording = edit.Recording with { Folder = folder });
            Row(AppLocale.T("Папка архива", "Archive folder"), choose, reset);
            content.Children.Add(path);

            var refresh = new Button { Content = AppLocale.T("Показать записи", "Show recordings"), Margin = new(0, 0, 6, 0) };
            var clear = new Button { Content = AppLocale.T("Очистить архив", "Clear archive"), IsEnabled = false };
            var clips = new StackPanel { Margin = new(0, 4, 0, 0) };
            Row(AppLocale.T("Записи", "Recordings"), refresh, clear);
            content.Children.Add(clips);

            void Draw()
            {
                clips.Children.Clear();
                clear.IsEnabled = false;
                try
                {
                    var recording = r with { Folder = folder };
                    recording.Validate();
                    var archive = new Archive(desktop.DataDirectory, recording);
                    var items = archive.Items();
                    clear.IsEnabled = items.Count > 0;
                    var mb = AppLocale.T("МБ", "MB");
                    clips.Children.Add(Label(AppLocale.T($"Записей: {items.Count} · {items.Sum(x => x.Bytes) / 1048576d:N2} {mb}",
                        $"Recordings: {items.Count} · {items.Sum(x => x.Bytes) / 1048576d:N2} {mb}")));
                    foreach (var clip in items)
                    {
                        var bar = new DockPanel { Margin = new(0, 4, 0, 0) };
                        var open = new Button { Content = AppLocale.T("Смотреть", "Watch"), Margin = new(0, 0, 6, 0) };
                        var remove = new Button { Content = AppLocale.T("Удалить", "Delete") };
                        open.Click += (_, _) => desktop.WatchMovie(this, clip);
                        remove.Click += (_, _) =>
                        {
                            if (MessageBox.Show(this,
                                AppLocale.T($"Удалить запись от {clip.Started.LocalDateTime:g}?", $"Delete recording from {clip.Started.LocalDateTime:g}?"),
                                "AERIS",
                                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                            try
                            {
                                if (!archive.Delete(clip)) Error.Text = AppLocale.T("Файл изменился.", "File has changed.");
                                Draw();
                            }
                            catch (Exception ex) when (Archive.FileError(ex)) { Error.Text = AppLocale.T("Не удалось удалить запись.", "Failed to delete recording."); }
                        };
                        DockPanel.SetDock(remove, Dock.Right);
                        DockPanel.SetDock(open, Dock.Right);
                        bar.Children.Add(remove);
                        bar.Children.Add(open);
                        bar.Children.Add(Label($"{clip.Started.LocalDateTime:g} · {clip.Bytes / 1048576d:N2} {mb}" +
                            (clip.Encrypted ? " · DPAPI" : "")));
                        clips.Children.Add(bar);
                    }
                }
                catch (Exception ex) when (Archive.FileError(ex) || ex is FormatException)
                { clips.Children.Add(Label(AppLocale.T("Не удалось прочитать папку.", "Failed to read folder."))); }
            }
            choose.Click += (_, _) => Draw();
            reset.Click += (_, _) => Draw();
            refresh.Click += (_, _) => Draw();
            clear.Click += (_, _) =>
            {
                try
                {
                    var archive = new Archive(desktop.DataDirectory, r with { Folder = folder });
                    if (MessageBox.Show(this,
                        AppLocale.T($"Удалить все записи из папки?\n{archive.Folder}", $"Delete all recordings from folder?\n{archive.Folder}"),
                        "AERIS",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    archive.Clear();
                    Draw();
                }
                catch (Exception ex) when (Archive.FileError(ex)) { Error.Text = AppLocale.T("Не все записи удалось удалить.", "Could not delete all recordings."); }
            };
        });
    }
}
