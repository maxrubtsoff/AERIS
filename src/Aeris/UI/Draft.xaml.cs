using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace Aeris.UI;

public partial class Draft : Window
{
    string saved = "";
    internal Draft(string text)
    {
        InitializeComponent();
        Editor.Text = text;
        SaveCopy.Click += (_, _) => Save();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) { Save(); e.Handled = true; }
        };
        Closing += (_, e) =>
        {
            if (saved == Editor.Text || Discard) return;
            var decision = MessageBox.Show(this, "Сохранить изменения перед закрытием?", "Черновик",
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            e.Cancel = decision == MessageBoxResult.Cancel || decision == MessageBoxResult.Yes && !Save();
        };
    }

    internal bool Discard { get; set; }
    bool Save()
    {
        var dialog = new SaveFileDialog { Filter = "Текст UTF-8|*.txt|Markdown|*.md", DefaultExt = ".txt",
            AddExtension = true, OverwritePrompt = true, FileName = "Документ" };
        if (dialog.ShowDialog(this) != true) return false;
        try
        {
            var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if (ext is not (".txt" or ".md")) { Info.Text = "Выберите расширение .txt или .md."; return false; }
            File.WriteAllText(dialog.FileName, Editor.Text);
            saved = Editor.Text;
            Info.Text = $"Сохранено в {Path.GetFileName(dialog.FileName)}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Info.Text = "Файл не сохранён. Проверьте права и доступность папки."; return false; }
    }
}
