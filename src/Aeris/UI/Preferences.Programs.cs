using System.Windows;
using System.Windows.Controls;
using Aeris.Core;

namespace Aeris.UI;

public partial class Preferences
{
    void IntegrationsCard()
    {
        Card(AppLocale.T("Поиск и интеграции", "Search & Integrations"), () =>
        {
            Field(AppLocale.T("Поиск ({query})", "Search ({query})"), edit.Search.General, v => edit.Search = edit.Search with { General = v }, 280);
            Field(AppLocale.T("Картинки ({query})", "Images ({query})"), edit.Search.Images, v => edit.Search = edit.Search with { Images = v }, 280);
            FileToolsPage();
            if (edit.Programs.Count == 0) return;
            Group(AppLocale.T("Сохранённые программы", "Saved programs"));
            var panel = new StackPanel();
            content.Children.Add(panel);
            void Draw()
            {
                panel.Children.Clear();
                foreach (var app in edit.Programs)
                {
                    var bar = new DockPanel { Margin = new(0, 6, 0, 0) };
                    var remove = new Button { Content = AppLocale.T("Убрать", "Remove") };
                    DockPanel.SetDock(remove, Dock.Right);
                    remove.Click += (_, _) => { edit.Programs.Remove(app); Draw(); };
                    bar.Children.Add(remove);
                    bar.Children.Add(Label(app.Purpose.Length > 0 ? $"{app.Name} · {app.Purpose}" : app.Name));
                    panel.Children.Add(bar);
                    panel.Children.Add(Label(app.Executable));
                }
            }
            Draw();
        });
    }
}
