using System.Windows;
using Aeris.Core;
using Aeris.Windows;

namespace Aeris.UI;

internal partial class FileProgress : Window
{
    internal string ApplicationId { get; }

    internal FileProgress(string application, string name, string file, bool activate, Action cancel)
    {
        InitializeComponent();
        ShowActivated = activate;
        ApplicationId = application;
        Title = $"AERIS • {name}";
        Operation.Text = name;
        Destination.Text = file;
        Phase.Text = AppLocale.T("Сверяю файлы…", "Checking files…");
        CancelWork.Content = AppLocale.T("Стоп", "Stop");
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(this.Hwnd(), 0x11);
        CancelWork.Click += (_, _) => cancel();
        Closing += (_, args) =>
        {
            if (Exiting) return;
            args.Cancel = true;
            cancel();
        };
    }

    internal bool Exiting { get; set; }
}
