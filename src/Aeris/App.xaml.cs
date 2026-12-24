using System.Windows;

namespace Aeris;

public partial class App : Application
{
    Desktop? desktop;
    Mutex? singleton;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool practice = e.Args is ["--practice"];
        if (e.Args.Length > 0 && !practice) { Shutdown(2); return; }
        singleton = new Mutex(true, @"Local\AERIS.Desktop", out var owns);
        if (!owns)
        {
            if (practice)
                MessageBox.Show("Уже открыт AERIS. Его режим и доступы не изменились. " +
                    "Чтобы начать пробу, выйдите из AERIS через меню «Капли» и снова откройте учебный режим.",
                    "AERIS • Учебный режим не запущен", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(practice ? 2 : 0);
            return;
        }
        try
        {
            desktop = practice
                ? new Desktop(new OptionsFile(Directory.CreateTempSubdirectory("Aeris-practice-").FullName),
                    Shutdown, _ => false, devices: false) { Practice = true }
                : new Desktop(new OptionsFile(OptionsFile.Home), Shutdown);
            if (!practice && AppContext.TryGetSwitch("Aeris.VoiceDiagnostics", out bool diagnostics) && diagnostics)
                Speech.VoiceDiagnostics.Attach(desktop);
            if (!practice && desktop.Options.Voice.Microphone)
                desktop.EnsureSpeechReady();
            desktop.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось запустить AERIS ({ex.GetType().Name}). Проверьте настройки в %LOCALAPPDATA%\\AERIS.", "AERIS");
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        desktop?.Dispose();
        singleton?.Dispose();
        base.OnExit(e);
    }
}
