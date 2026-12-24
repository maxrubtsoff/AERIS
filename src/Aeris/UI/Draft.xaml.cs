using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using Aeris.Core;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Draft : Window
{
    string saved = "";
    internal Draft(string text)
    {
        InitializeComponent();
        Title = AppLocale.T("Новый документ • AERIS", "New Document • AERIS");
        SaveCopy.Content = AppLocale.T("Сохранить как…", "Save as…");
        DraftHeading.Text = AppLocale.T("Черновик", "Draft");
        Info.Text = AppLocale.T("Текст остаётся в этом окне до сохранения файла.", "Text stays in this window until saved to a file.");
        AutomationProperties.SetName(Editor, AppLocale.T("Документ", "Document"));
        Editor.Text = text;
        SaveCopy.Click += (_, _) => Save();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save(); e.Handled = true; }
        };
        Closing += (_, e) =>
        {
            if (saved == Editor.Text || Discard) return;
            var decision = MessageBox.Show(this,
                AppLocale.T("Сохранить изменения перед закрытием?", "Save changes before closing?"),
                AppLocale.T("Черновик", "Draft"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            e.Cancel = decision == MessageBoxResult.Cancel || decision == MessageBoxResult.Yes && !Save();
        };
    }

    internal bool Discard { get; set; }
    bool Save()
    {
        var dialog = new SaveFileDialog
        {
            Filter = AppLocale.T("Текст UTF-8|*.txt|Markdown|*.md", "UTF-8 Text|*.txt|Markdown|*.md"),
            DefaultExt = ".txt",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = AppLocale.T("Документ", "Document")
        };
        if (dialog.ShowDialog(this) != true) return false;
        try
        {
            var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if (ext is not (".txt" or ".md"))
            {
                Info.Text = AppLocale.T("Выберите расширение .txt или .md.", "Choose a .txt or .md extension.");
                return false;
            }
            File.WriteAllText(dialog.FileName, Editor.Text);
            saved = Editor.Text;
            Info.Text = AppLocale.T($"Сохранено в {Path.GetFileName(dialog.FileName)}", $"Saved to {Path.GetFileName(dialog.FileName)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Info.Text = AppLocale.T("Файл не сохранён. Проверьте права и доступность папки.", "File not saved. Check permissions and folder access.");
            return false;
        }
    }
}
