using System.Windows;
using Aeris.Recording;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    static async Task RecordTest()
    {
        var (guard, _) = await SetCards();
        Assert(host.Recording == null && !host.Icon.Recording.IsVisible, "recording enabled without request");
        var options = new RecordingOptions(Enabled: true, Microphone: true, SystemAudio: true);
        var archive = new Archive(host.DataDirectory, options);
        Assert(!Directory.Exists(archive.Folder), "unexpected video file");
        var clips = new List<Clip?>();
        void Closed(Clip? file) => clips.Add(file);
        host.Recorded += Closed;
        int ask = 0;
        host.SaveChoice = _ => ++ask == 1;
        host.Configure(host.Options with { Recording = options });
        Assert(host.Icon.Recording.IsVisible && host.Recording != null, "indicator");
        var first = host.Recording!;
        await Until(() => first.Frames >= 2, "record screen");
        Render(host.Icon, "recording");
        byte[] left = Enumerable.Repeat((byte)12, 6400).ToArray();
        byte[] right = Enumerable.Repeat((byte)15, 6400).ToArray();
        first.Audio(Track.Microphone, Environment.TickCount64, left.ToArray());
        first.Audio(Track.System, Environment.TickCount64, right.ToArray());
        await Until(() => first.Frames >= 4, "audio packets");
        if (Display.All().Length > 1)
        {
            var next = Display.All()[1];
            Native.SetWindowPos(guard, 0, next.Work.Right - 710, next.Work.Top + 80, 0, 0, 5);
            host.Switch(next);
            var n = first.Frames;
            await Until(() => first.Frames >= n + 4, "second screen");
        }
        host.Command(LocalCommand.End);
        Assert(!host.Icon.Recording.IsVisible && !host.Observer.Running && !host.Active && host.Recording == null, "late video");
        await host.RecordingFinished.WaitAsync(TimeSpan.FromSeconds(6));
        Assert(ask == 1 && clips.Count == 1 && clips[0] != null && archive.Items().Count == 1, "ask and save");
        var saved = clips[0]!;
        using (var player = new ClipReader(saved))
        {
            Assert(player.Read(player.Timeline.Single(p => p.Track == Track.Microphone)).SequenceEqual(left), "mic channel");
            Assert(player.Read(player.Timeline.Single(p => p.Track == Track.System)).SequenceEqual(right), "app channel");
            bool primary = false, secondary = false;
            foreach (var frame in player.Timeline.Where(p => p.Track == Track.Video))
            {
                string raw = await RawOcr(player.Read(frame));
                bool swapped = raw.Contains("OtherDisplay");
                Assert(CleanView(raw, swapped), "video shows an excluded marker " + raw);
                primary |= raw.Contains("Harbor") && raw.Contains("24680");
                secondary |= swapped;
            }
            Assert(primary && (Display.All().Length == 1 || secondary), "video did not follow display");
            Console.WriteLine($"Protected video: {player.Duration} ms {first.Frames} frames {saved.Bytes} bytes");
        }

        var person = new float[Speakers.Dimension];
        person[33] = 1;
        var id = host.Voices.Save("Просмотр", [person, person, person]);
        var play = host.Icon.Dispatcher.InvokeAsync(() => host.WatchMovie(host.Icon, saved));
        try
        {
            await Until(() => host.Playback?.Frame.Source != null, "preview");
            var movie = host.Playback!;
            Assert(movie.Play.IsEnabled && movie.VoiceTrack.IsChecked == true && movie.SystemTrack.IsChecked == true, "audio controls");
            movie.Play.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            await Until(() => movie.Timeline.Value > 60, "playback");
            movie.Timeline.Value = movie.Timeline.Maximum - 5;
            await Task.Delay(120);
            Assert(movie.Play.Content as string == "Воспроизвести", "paused after seeking");
            Render(movie, "archive");
            host.OnSpeech(new("utterance", Text: host.Options.Name + ", открой отчёт", Embedding: person,
                Words: [], Final: true, Start: Environment.TickCount64));
            Assert(!host.Active, "movie activated voice");
        }
        finally { host.Playback?.Close(); }
        await play;
        host.Voices.Delete(id);
        Assert(host.History.Count == 0 && host.Observer.Memory.Bytes == 0 && host.LastMessage == null, "movie restored history");

        await FocusFixture();
        host.Switch(Display.All()[0]);
        host.Activate();
        await Until(() => host.Recording?.Frames > 0, "new recording");
        host.Configure(host.Options with { Recording = options with { Enabled = false } });
        await host.RecordingFinished;
        Assert(ask == 2 && clips[^1] == null && host.Observer.Running && host.Recording == null, "refused archive");
        host.Configure(host.Options with { Recording = options with { After = Retention.Delete } });
        await Until(() => host.Recording?.Frames > 0, "record to delete");
        host.Command(LocalCommand.End);
        await host.RecordingFinished;
        Assert(clips.Count == 3 && clips[^1] == null && archive.Items().Count == 1 && ask == 2, "delete after end");
        host.Configure(host.Options with { Recording = options with { After = Retention.Archive, Encrypt = false } });
        host.Activate();
        await Until(() => host.Recording?.Frames > 0, "auto archive");
        host.Command(LocalCommand.End);
        await host.RecordingFinished;
        Assert(clips.Count == 4 && clips[^1] is { Encrypted: false } && archive.Items().Count == 2 && ask == 2, "auto archive");
        host.Settings();
        host.PreferencesWindow!.Navigate("Запись и архив");
        await Task.Delay(130);
        Render(host.PreferencesWindow, "record-settings");
        host.PreferencesWindow.Close();
        host.Configure(host.Options with { Recording = new() });
        host.SaveChoice = null;
        host.Recorded -= Closed;
        archive.Clear();
        await ClearCards();
        Console.WriteLine("Recording PASS: mixed DPI, protected frames, replay and seek, all retention modes, synthetic tracks");
    }
}
