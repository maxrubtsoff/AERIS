using System.Windows;
using System.Windows.Controls;
using Aeris.Recording;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Preferences
{
    void RecordingPage()
    {
        var r = edit.Recording;
        Card("Локальная запись сеансов", () =>
        {
            Toggle("Записывать экран локально", r.Enabled, v => edit.Recording = edit.Recording with { Enabled = v });
            Toggle("Шифровать (DPAPI)", r.Encrypt, v => edit.Recording = edit.Recording with { Encrypt = v });
            Select("После сеанса", ["Удалить", "Спросить", "Сохранить в архиве"], (int)r.After,
                i => edit.Recording = edit.Recording with { After = (Retention)i });
            Number("Кадров/с, до", r.Rate, 1, 12, v => edit.Recording = edit.Recording with { Rate = v });
            Toggle("Сохранять цвета рисунков", r.Illustrations,
                v => edit.Recording = edit.Recording with { Illustrations = v });

            Group("Звук");
            Toggle("Микрофон", r.Microphone, v => edit.Recording = edit.Recording with { Microphone = v });
            Toggle("Звук активного окна", r.SystemAudio, v => edit.Recording = edit.Recording with { SystemAudio = v });

            Group("Архив");
            Number("Хранить, дней", r.Days, 1, 3650, v => edit.Recording = edit.Recording with { Days = v });
            Number("Лимит, МБ", r.MaxMiB, 1, 1_000_000, v => edit.Recording = edit.Recording with { MaxMiB = v });

            string folder = r.Folder;
            var path = Label(r.Location(desktop.DataDirectory));
            var choose = new Button { Content = "Папка…", Margin = new(0, 0, 6, 0) };
            var reset = new Button { Content = "Сбросить" };
            choose.Click += (_, _) =>
            {
                var dialog = new OpenFolderDialog { Title = "Папка записей", Multiselect = false };
                if (dialog.ShowDialog(this) == true) path.Text = folder = dialog.FolderName;
            };
            reset.Click += (_, _) =>
            {
                folder = "";
                path.Text = new RecordingOptions().Location(desktop.DataDirectory);
            };
            apply.Add(() => edit.Recording = edit.Recording with { Folder = folder });
            Row("Папка архива", choose, reset);
            content.Children.Add(path);

            var refresh = new Button { Content = "Показать записи", Margin = new(0, 0, 6, 0) };
            var clear = new Button { Content = "Очистить архив", IsEnabled = false };
            var clips = new StackPanel { Margin = new(0, 4, 0, 0) };
            Row("Записи", refresh, clear);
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
                    clips.Children.Add(Label($"Записей: {items.Count} · {items.Sum(x => x.Bytes) / 1048576d:N2} МБ"));
                    foreach (var clip in items)
                    {
                        var bar = new DockPanel { Margin = new(0, 4, 0, 0) };
                        var open = new Button { Content = "Смотреть", Margin = new(0, 0, 6, 0) };
                        var remove = new Button { Content = "Удалить" };
                        open.Click += (_, _) => desktop.WatchMovie(this, clip);
                        remove.Click += (_, _) =>
                        {
                            if (MessageBox.Show(this, $"Удалить запись от {clip.Started.LocalDateTime:g}?", "AERIS",
                                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                            try
                            {
                                if (!archive.Delete(clip)) Error.Text = "Файл изменился.";
                                Draw();
                            }
                            catch (Exception ex) when (Archive.FileError(ex)) { Error.Text = "Не удалось удалить запись."; }
                        };
                        DockPanel.SetDock(remove, Dock.Right);
                        DockPanel.SetDock(open, Dock.Right);
                        bar.Children.Add(remove);
                        bar.Children.Add(open);
                        bar.Children.Add(Label($"{clip.Started.LocalDateTime:g} · {clip.Bytes / 1048576d:N2} МБ" +
                            (clip.Encrypted ? " · DPAPI" : "")));
                        clips.Children.Add(bar);
                    }
                }
                catch (Exception ex) when (Archive.FileError(ex) || ex is FormatException)
                { clips.Children.Add(Label("Не удалось прочитать папку.")); }
            }
            choose.Click += (_, _) => Draw();
            reset.Click += (_, _) => Draw();
            refresh.Click += (_, _) => Draw();
            clear.Click += (_, _) =>
            {
                try
                {
                    var archive = new Archive(desktop.DataDirectory, r with { Folder = folder });
                    if (MessageBox.Show(this, $"Удалить все записи из папки?\n{archive.Folder}", "AERIS",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    archive.Clear();
                    Draw();
                }
                catch (Exception ex) when (Archive.FileError(ex)) { Error.Text = "Не все записи удалось удалить."; }
            };
        });
    }
}
