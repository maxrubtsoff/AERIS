using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Aeris.Core;
using Aeris.Files;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Preferences
{
    void FolderAccess()
    {
        if (edit.Folders.Count == 0) return;
        Group(AppLocale.T("Подключённые папки", "Connected folders"));
        var list = new StackPanel();
        content.Children.Add(list);

        void Refresh()
        {
            list.Children.Clear();
            foreach (var folder in edit.Folders)
            {
                var bar = new DockPanel { Margin = new(0, 6, 0, 0) };
                var remove = new Button { Content = AppLocale.T("Убрать", "Remove") };
                DockPanel.SetDock(remove, Dock.Right);
                remove.Click += (_, _) => { edit.Folders.Remove(folder); Refresh(); };
                bar.Children.Add(remove);
                bar.Children.Add(Label(folder.Name + (folder.AllowCopies
                    ? AppLocale.T(" · чтение и копии", " · read & copy")
                    : AppLocale.T(" · чтение", " · read"))));
                list.Children.Add(bar);
                list.Children.Add(Label(folder.Directory));
            }
        }

        Refresh();
    }

    void FileToolsPage()
    {
        FolderAccess();
        Group(AppLocale.T("Файловые инструменты (JSON)", "File tools (JSON)"));
        var add = new Button { Content = AppLocale.T("Выбрать JSON…", "Choose JSON…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 0, 6) };
        content.Children.Add(add);
        var list = new StackPanel();
        content.Children.Add(list);

        void Refresh()
        {
            list.Children.Clear();
            if (edit.FileTools.Count == 0) list.Children.Add(Label(AppLocale.T("Нет подключённых инструментов.", "No connected tools.")));
            foreach (var tool in edit.FileTools)
            {
                var bar = new DockPanel { Margin = new(0, 8, 0, 0) };
                var remove = new Button { Content = AppLocale.T("Убрать", "Remove") };
                DockPanel.SetDock(remove, Dock.Right);
                remove.Click += (_, _) => { edit.FileTools.Remove(tool); Refresh(); };
                bar.Children.Add(remove);
                bar.Children.Add(Label(tool.Name, true));
                list.Children.Add(bar);
                list.Children.Add(Label($"{tool.Purpose}\n{tool.Executable}"));
            }
        }

        Refresh();
        add.Click += async (_, _) =>
        {
            var pick = new OpenFileDialog
            {
                Filter = AppLocale.T("Описание инструмента|*.json", "Tool manifest|*.json"),
                Title = AppLocale.T("Описание инструмента", "Tool manifest")
            };
            if (pick.ShowDialog(this) != true) return;
            Save.IsEnabled = add.IsEnabled = false;
            try
            {
                var tool = await Task.Run(() => FileTool.Import(pick.FileName));
                FileTool.Validate(edit.FileTools.Append(tool));
                edit.FileTools.Add(tool);
                Error.Text = "";
                Refresh();
                Scroll.ScrollToBottom();
            }
            catch (Exception ex) when (ex is ToolProblem or FormatException) { Error.Text = ex.Message; }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
                JsonException or BadImageFormatException or InvalidDataException)
            {
                Error.Text = AppLocale.T("Не удалось подключить инструмент.", "Failed to add file tool.");
            }
            finally { Save.IsEnabled = add.IsEnabled = true; }
        };
    }
}
