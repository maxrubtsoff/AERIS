using Aeris.Core;
using Aeris.UI;

namespace Aeris;

internal sealed partial class Desktop
{
    internal Preferences? PreferencesWindow { get; private set; }

    internal bool ReloadExternalOptions()
    {
        if (closed || !file.ChangedExternally) return false;
        Options loaded;
        try { loaded = file.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or InvalidDataException)
        {
            return false;
        }
        var previous = Options;
        loaded.Position = previous.Position;
        AppLocale.Apply(loaded.Language);
        if (!previous.Exclusions.SequenceEqual(loaded.Exclusions))
            ChangeRules(() => Options = loaded);
        else
            Options = loaded;
        Control.Settings = Options.Transfer;
        Observer.Memory.Expire(Environment.TickCount64, Options.Vision);
        Disconnect();
        if (book.IsValueCreated) Book.Limits = Options.Limits;
        if (Options.Cloud.Inworld != previous.Cloud.Inworld || Options.Cloud.Speech != previous.Cloud.Speech ||
            Options.Voice != previous.Voice || Options.Language != previous.Language || Options.Name != previous.Name ||
            Options.Commands[LocalCommand.Stop] != previous.Commands[LocalCommand.Stop])
        {
            discardThrough = Environment.TickCount64;
            Listen();
        }
        RefreshLocalizedUi();
        ShowState();
        return true;
    }

    internal void Settings()
    {
        ReloadExternalOptions();
        if (PreferencesWindow is { } existing) { existing.Activate(); return; }
        Track();
        var window = new Preferences(this, Workspace.Identify(target));
        PreferencesWindow = window;
        window.Closed += (_, _) => PreferencesWindow = null;
        window.Show();
        window.Activate();
    }

    void SelectMode(PlannerRef model)
    {
        if (Control.Running || PreferencesWindow != null || !Options.Cloud.Enabled ||
            Options.Cloud.Primary == model) return;
        try
        {
            var next = Options.Cloud with { Primary = model,
                Fallbacks = Options.Cloud.Fallbacks.Where(k => k != model).ToList() };
            // A mode change never adds the previous (possibly more expensive) model as a fallback.
            var options = Options with { Cloud = next };
            file.Save(options);
            ForgetRead();
            Disconnect();
            Options = options;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        { Message(AppLocale.T("Не удалось сохранить режим. Текущая модель прежняя.", "Could not save mode. Keeping the current model.")); }
    }

    internal void Configure(Options next)
    {
        ForgetRead();
        next.Validate();
        var previous = Options;
        try
        {
            if (interrupts.SetKeys(next.Shortcuts).Length > 0)
                throw new FormatException(AppLocale.T("Сочетание занято. Выберите другое.", "That shortcut is already in use. Choose another one."));
            next.Position = Options.Position;
            file.Save(next);
        }
        catch
        {
            HotkeyReady = interrupts.SetKeys(previous.Shortcuts).Length == 0;
            throw;
        }
        StopTranscription();
        HotkeyReady = true;
        AppLocale.Apply(next.Language);
        if (!previous.Exclusions.SequenceEqual(next.Exclusions))
            ChangeRules(() => Options = next);
        else
        {
            if (Control.Running) { Control.Stop(); Revoke(); ClearMark(); }
            Options = next;
        }
        Control.Settings = Options.Transfer;
        Observer.Memory.Expire(Environment.TickCount64, Options.Vision);
        if (Options.Recording != previous.Recording)
        {
            FinishRecording();
            MaintainArchive();
            StartRecording();
        }
        StopVideo();
        Disconnect();
        if (book.IsValueCreated) Book.Limits = Options.Limits;
        _ = BudgetStatus();
        if (Options.Cloud.Video != previous.Cloud.Video) stoppedVideo = false;
        if (!Options.Cloud.Video || Options.Cloud.Stream != previous.Cloud.Stream) videoNote = null;
        StartVideo();
        if (restartSpeech || Options.Cloud.Inworld != previous.Cloud.Inworld || Options.Cloud.Speech != previous.Cloud.Speech || Options.Cloud.Enabled != previous.Cloud.Enabled ||
            Options.Voice != previous.Voice || Options.Language != previous.Language || Options.Name != previous.Name ||
            Options.Commands[LocalCommand.Stop] != previous.Commands[LocalCommand.Stop])
        {
            discardThrough = Environment.TickCount64;
            Listen();
        }
        RefreshLocalizedUi();
        ShowState();
    }
}
