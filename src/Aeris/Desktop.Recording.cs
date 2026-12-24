using System.Windows;
using Aeris.Core;
using Aeris.Recording;
using Aeris.UI;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    internal SessionRecorder? Recording { get; private set; }
    internal Task RecordingFinished { get; private set; } = Task.CompletedTask;
    internal Func<Clip, bool>? SaveChoice { get; set; }
    internal event Action<Clip?>? Recorded;
    internal MovieWindow? Playback { get; private set; }

    internal void WatchMovie(Window owner, Clip clip)
    {
        if (Control.Running) Command(Core.LocalCommand.Pause);
        Speech.Command("off");
        microphoneState = UI.Pose.Off;
        ShowState();
        try
        {
            Playback = new MovieWindow(clip, devices && !isolated) { Owner = owner };
            Playback.ShowDialog();
        }
        finally
        {
            Playback = null;
            discardThrough = Environment.TickCount64;
            if (!closed) Listen();
        }
    }

    void StartRecording()
    {
        if (closed || !Active || !Options.Recording.Enabled || Recording != null) return;
        try
        {
            Options.Recording.Validate();
            var folder = new Archive(file.Root, Options.Recording);
            var active = Recording = new SessionRecorder(folder, ProtectedScreen, Workspace, Protection, () => Screen,
                () => Active && !closed && !moving && enrollment == null && Playback == null && Observer.Running, devices && !isolated,
                warning => ui.InvokeAsync(() => { if (!closed && Recording != null) Panel.Mic.Text = warning; }));
            Icon.Recording.Visibility = Visibility.Visible;
            Trace?.Invoke("recording-started");
            _ = ObserveRecording(active);
        }
        catch (Exception ex) when (Archive.FileError(ex) || ex is FormatException)
        {
            Message(AppLocale.T("Ошибка настроек записи. Проверьте папку и параметры архива.", "Recording configuration error. Check the archive folder and settings."));
        }
    }

    async Task ObserveRecording(SessionRecorder active)
    {
        try { await active.Completion; }
        catch
        {
            if (Recording != active) return;
            Recording = null;
            Icon.Recording.Visibility = Visibility.Collapsed;
            Message(AppLocale.T("Запись остановлена. Проверьте место на диске и доступ к папке архива.", "Recording stopped. Check disk space and archive folder permissions."));
        }
    }

    void FinishRecording()
    {
        if (Recording is not { } recording) return;
        Recording = null;
        Icon.Recording.Visibility = Visibility.Collapsed;
        recording.Stop();
        RecordingFinished = Settle(recording, RecordingFinished);
        Trace?.Invoke("recording-stopped");
    }

    async Task Settle(SessionRecorder recording, Task previous)
    {
        try
        {
            await previous;
            var clip = await recording.Completion;
            var archive = recording.Archive;
            bool? save = null;
            if (archive.Settings.After == Retention.Ask)
            {
                save = isolated ? SaveChoice?.Invoke(clip) == true :
                    MessageBox.Show(
                        AppLocale.T(
                            $"Сохранить запись от {clip.Started.LocalDateTime:g} в архиве?\n\nОбъём {clip.Bytes / 1048576d:N2} МБ. При отказе запись будет удалена.",
                            $"Save recording from {clip.Started.LocalDateTime:g} to the archive?\n\nSize: {clip.Bytes / 1048576d:N2} MB. Declining deletes the recording."),
                        AppLocale.T("AERIS • Запись сеанса", "AERIS • Session Recording"),
                        MessageBoxButton.YesNo, MessageBoxImage.Question,
                        MessageBoxResult.No) == MessageBoxResult.Yes;
            }
            var saved = await Task.Run(() => archive.Decide(clip, save));
            if (saved == null && (save == true || archive.Settings.After == Retention.Archive) && !closed)
                Message(AppLocale.T("Запись превысила лимит архива и была удалена.", "Recording exceeded the archive limit and was deleted."));
            Recorded?.Invoke(saved);
        }
        catch (Exception)
        {
            if (!closed) Message(AppLocale.T("Не удалось завершить запись. Проверьте папку архива.", "Failed to finalize recording. Check the archive folder."));
        }
    }

    readonly System.Windows.Threading.DispatcherTimer retentionTimer = new() { Interval = TimeSpan.FromHours(1) };
    void MaintainArchive(bool startup = false)
    {
        if (isolated) return;
        if (startup)
        {
            retentionTimer.Tick += (_, _) => MaintainArchive();
            retentionTimer.Start();
        }
        var settings = Options.Recording;
        var before = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _ = Task.Run(() =>
        {
            settings.Validate();
            var archive = new Archive(file.Root, settings);
            if (startup) archive.DiscardUnfinished(before);
            archive.Prune();
        }).ContinueWith(t =>
        {
            if (t.Exception != null) ui.InvokeAsync(() =>
            {
                if (!closed) Panel.Mic.Text = AppLocale.T("Не удалось очистить старые записи. Проверьте папку архива.", "Failed to prune old recordings. Check the archive folder.");
            });
        }, TaskScheduler.Default);
    }
}
