using System.Windows;
using System.Windows.Threading;
using Aeris.Speech;
using Aeris.Windows;

namespace Aeris.UI;

public partial class Enrollment : Window
{
    readonly string[] phrases;
    readonly List<float[]> samples = [];
    readonly List<byte[]> audio = [];
    readonly Desktop desktop;
    readonly Guid? replace;
    readonly bool retain;
    string? request;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };

    internal Enrollment(Desktop desktop, Guid? replace, bool retain)
    {
        InitializeComponent();
        this.desktop = desktop;
        this.replace = replace;
        this.retain = retain;
        phrases = Core.Speakers.EnrollmentPhrases(desktop.Options.Name, desktop.Options.Commands, desktop.Options.Consent);
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(this.Hwnd(), 0x11);
        Loaded += (_, _) =>
        {
            var area = desktop.Screen.Work;
            var bounds = this.Bounds();
            this.Place(area.Clamp(new(area.Center.X - bounds.Width / 2, area.Center.Y - bounds.Height / 2),
                bounds.Width, bounds.Height));
            ProfileName.Focus();
        };
        ProfileName.Text = replace is { } id ? desktop.Voices.Available[id].Name : "";
        Detail.Text = "После пяти фраз можно сохранить профиль. Ещё четыре образца помогут узнавать короткие слова. " +
            "Профиль хранится только здесь и даёт право подтверждать действия. " +
            (retain ? "Образцы останутся внутри зашифрованного профиля." : "Исходная запись не сохраняется.");
        Update();
        Finish.Click += (_, _) => Save();
        Cancel.Click += (_, _) => Close();
        Record.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(ProfileName.Text)) { State.Text = "Введите имя профиля."; ProfileName.Focus(); return; }
            request = Guid.NewGuid().ToString("N");
            State.Text = "Подготовка микрофона…";
            Record.IsEnabled = false;
            Finish.IsEnabled = false;
            timer.Interval = TimeSpan.FromSeconds(65);
            timer.Start();
            desktop.Speech.Enroll(request, retain, samples.Count >= 3);
        };
        timer.Tick += (_, _) =>
        {
            desktop.Speech.Command("off");
            Failed("Не услышал фразу. Проверьте микрофон и повторите.");
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            foreach (var v in samples) Array.Clear(v);
            foreach (var bytes in audio) Array.Clear(bytes);
        };
    }

    void Update()
    {
        Step.Text = $"ФРАЗА {samples.Count + 1} ИЗ {phrases.Length}";
        Phrase.Text = phrases[samples.Count];
        State.Text = "Нажмите «Записать фразу» и дождитесь приглашения.";
        Record.IsEnabled = true;
        Finish.Visibility = samples.Count >= 5 ? Visibility.Visible : Visibility.Collapsed;
        Finish.IsEnabled = true;
    }

    void Failed(string message)
    {
        timer.Stop();
        request = null;
        Record.IsEnabled = true;
        Finish.Visibility = samples.Count >= 5 ? Visibility.Visible : Visibility.Collapsed;
        Finish.IsEnabled = true;
        State.Text = message;
    }

    internal void Event(SpeechEvent e)
    {
        if (e.Event == "gap")
        {
            desktop.Speech.Command("off");
            Failed("Часть речи потеряна. Повторите фразу.");
            return;
        }
        if (e.Event == "error") { Failed(e.Source == "sample" ? "Слишком коротко. Повторите." : "Ошибка локальной речи. Проверьте устройство."); return; }
        if (request == null || e.Id != request) return;
        if (e.Event == "listening")
        {
            timer.Stop();
            timer.Interval = TimeSpan.FromSeconds(15);
            timer.Start();
            State.Text = "Говорите сейчас…";
        }
        if (e is not { Event: "sample", Embedding: { } vector }) return;
        timer.Stop();
        request = null;
        samples.Add(vector);
        if (e.Audio is { } bytes) audio.Add(bytes);
        if (samples.Count < phrases.Length) { Update(); return; }
        Save();
    }

    void Save()
    {
        if (request != null || samples.Count < 5) return;
        try
        {
            desktop.Voices.Save(ProfileName.Text, samples.ToArray(), retain ? audio.Select(x => x.ToArray()).ToArray() : null, replace, phrases);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            foreach (var vector in samples) Array.Clear(vector);
            samples.Clear();
            foreach (var clip in audio) Array.Clear(clip);
            audio.Clear();
            Update();
            Failed(ex is ArgumentException ? ex.Message : "Не удалось зашифровать или записать профиль.");
        }
    }
}
