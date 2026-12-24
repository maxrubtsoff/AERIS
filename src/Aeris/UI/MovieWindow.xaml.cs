using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Aeris.Recording;
using Aeris.Windows;
using NAudio.Wave;

namespace Aeris.UI;

public partial class MovieWindow : Window
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(42) };
    readonly bool devices;
    readonly Clip file;
    ClipReader? movie;
    ClipAudio? sound;
    WasapiPlayer? player;
    Packet[] frames = [];
    long shown = -1, began;
    bool tick, closed;

    internal MovieWindow(Clip clip, bool useSound)
    {
        InitializeComponent();
        devices = useSound;
        file = clip;
        SourceInitialized += (_, _) => Native.SetWindowDisplayAffinity(this.Hwnd(), 0x11);
        Header.Text = $"Запись от {clip.Started.LocalDateTime:g}   ·   {(clip.Encrypted ? "Зашифровано" : "Без шифрования")}";
        Loaded += async (_, _) => await LoadMovie();
        Play.Click += (_, _) => { if (timer.IsEnabled) PauseMovie(); else PlayMovie(); };
        timer.Tick += (_, _) =>
        {
            tick = true;
            Timeline.Value = Math.Min(Timeline.Maximum, Environment.TickCount64 - began);
            tick = false;
            if (Timeline.Value >= Timeline.Maximum) PauseMovie();
        };
        Timeline.ValueChanged += (_, _) =>
        {
            if (!tick && timer.IsEnabled) PauseMovie();
            ShowFrame();
        };
        VoiceTrack.Click += (_, _) => PauseMovie();
        SystemTrack.Click += (_, _) => PauseMovie();
        Closed += (_, _) =>
        {
            closed = true;
            PauseMovie();
            movie?.Dispose();
            sound?.Dispose();
            Frame.Source = null;
        };
    }

    async Task LoadMovie()
    {
        try
        {
            var loaded = await Task.Run(() => new ClipReader(file));
            if (closed) { loaded.Dispose(); return; }
            movie = loaded;
            frames = loaded.Timeline.Where(p => p.Track == Track.Video).ToArray();
            if (frames.Length == 0) { Note.Text = "В записи нет кадров."; return; }
            VoiceTrack.IsChecked = VoiceTrack.IsEnabled = loaded.Timeline.Any(p => p.Track == Track.Microphone);
            SystemTrack.IsChecked = SystemTrack.IsEnabled = loaded.Timeline.Any(p => p.Track == Track.System);
            Timeline.Maximum = Math.Max(1L, loaded.Duration);
            Play.IsEnabled = true;
            ShowFrame();
        }
        catch (Exception) { Note.Text = "Запись повреждена или недоступна этому профилю Windows."; }
    }

    void ShowFrame()
    {
        if (movie == null || frames.Length == 0) return;
        long ms = (long)Timeline.Value;
        string Clock(long n) => TimeSpan.FromMilliseconds(n).ToString(n >= 3600000 ? @"hh\:mm\:ss" : @"mm\:ss");
        Position.Text = $"{Clock(ms)}   /   {Clock(movie.Duration)}";
        int lo = 0, hi = frames.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (frames[mid].At <= ms) lo = mid + 1; else hi = mid;
        }
        var packet = frames[Math.Max(0, lo - 1)];
        if (packet.Offset == shown) return;
        try
        {
            using var stream = new MemoryStream(movie.Read(packet));
            var image = new PngBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Frame.Source = image;
            shown = packet.Offset;
        }
        catch (Exception)
        {
            Frame.Source = null;
            Note.Text = "Ошибка при чтении кадра.";
            PauseMovie();
        }
    }

    void PauseMovie()
    {
        timer.Stop();
        Play.Content = "Воспроизвести";
        player?.Dispose();
        player = null;
    }

    void PlayMovie()
    {
        if (Timeline.Value >= Timeline.Maximum) Timeline.Value = 0;
        if (devices && (VoiceTrack.IsChecked == true || SystemTrack.IsChecked == true))
        {
            try
            {
                sound ??= new ClipAudio(file);
                sound.Microphone = VoiceTrack.IsChecked == true;
                sound.SystemAudio = SystemTrack.IsChecked == true;
                sound.Seek((long)Timeline.Value);
                player = new WasapiPlayerBuilder().Build();
                player.Init(sound);
                player.Play();
            }
            catch (Exception)
            {
                player?.Dispose();
                player = null;
                Note.Text = "Звук недоступен. Продолжаю показ без звука.";
            }
        }
        began = Environment.TickCount64 - (long)Timeline.Value;
        timer.Start();
        Play.Content = "Пауза";
    }
}
