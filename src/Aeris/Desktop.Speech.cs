using System.Windows;
using Aeris.Core;
using Aeris.Speech;
using Aeris.UI;

namespace Aeris;

internal sealed partial class Desktop
{
    internal SpeechHost Speech { get; }
    internal VoiceTrace VoiceTrace { get; } = new();
    internal Profiles Voices { get; }
    readonly bool devices;
    Enrollment? enrollment;
    bool restartSpeech, retriedStartup;
    Pose? microphoneState;
    volatile bool speechActive;
    bool hearing
    {
        get => speechActive;
        set
        {
            speechActive = value;
            // An unverified sound must not drop an object midway through a drag.
            Control.Recognizing(value && !Input.Held);
        }
    }
    long listeningSince, voicedAt, previewThrough, endpoint, speechScreen, lastEndpointTick;

    void SampleSpeech(long through, bool preview)
    {
        if (!Active || moving || speechScreen != screenRevision || through < voicedAt) return;
        int frames = Observer.Memory.SamplesBetween(voicedAt, through, Screen.Handle);
        VoiceTrace.Sample(listeningSince, frames, preview);
    }

    // A standalone name can be too short to identify a speaker. It may
    // prime one local turn only. Never open a session on unverified audio.
    long localWake, wakeUntil;
    const int WakeWaitMs = 7000;
    async Task WaitForSpeaker(long start)
    {
        localWake = start;
        wakeUntil = Environment.TickCount64 + WakeWaitMs;
        Trace?.Invoke("wake-local");
        ShowState();
        await Task.Delay(WakeWaitMs);
        if (closed || localWake != start || hearing && listeningSince > start) return;
        localWake = 0;
        ShowState();
    }

    int inputGeneration;
    long discardThrough = -1;
    internal event Action<SpeechEvent>? VoiceEvent;
    internal event Action<double>? MicrophoneLevel;
    enum SpeechStatusKind { Ready, Off, NeedsWhisper, NeedsVoice, Starting, Active, Failed }
    SpeechStatusKind speechStatusKind = SpeechStatusKind.Ready;
    internal string SpeechStatus => speechStatusKind switch
    {
        SpeechStatusKind.Off => AppLocale.T("Микрофон выключен.", "Microphone is off."),
        SpeechStatusKind.NeedsWhisper => AppLocale.T(
            "Голосовой движок Whisper не установлен. Откройте Настройки → Основное.",
            "Local Whisper engine is not installed. Open Settings → General."),
        SpeechStatusKind.NeedsVoice => AppLocale.T(
            $"Чтобы вызвать меня по имени «{Options.Name}», добавьте голос.",
            $"Add your voice to wake me by saying \"{Options.Name}\"."),
        SpeechStatusKind.Starting => AppLocale.T("Включаю микрофон…", "Starting microphone…"),
        SpeechStatusKind.Active => AppLocale.T("Микрофон включён", "Microphone active"),
        SpeechStatusKind.Failed => AppLocale.T(
            "Не удалось включить голосовое управление. Проверьте микрофон и нажмите «Сохранить».",
            "Could not enable voice control. Check your microphone and click \"Save\"."),
        _ => AppLocale.T("Микрофон готов.", "Microphone ready.")
    };

    internal void Listen()
    {
        localWake = 0;
        if (!devices || closed) return;
        StopTranscription();
        restartSpeech = false;
        inputGeneration++;
        hearing = false;
        var listen = Options.Voice.Microphone && (Unrestricted || Voices.Available.Count > 0);
        if (listen && !isolated && !SpeechSetup.Inspect(Options.Voice.Recognizer).Ready)
        {
            microphoneState = Pose.Setup;
            speechStatusKind = SpeechStatusKind.NeedsWhisper;
            Speech.Command("off");
            ShowState();
            Panel.Mic.Text = SpeechStatus;
            PreferencesWindow?.ShowSpeechStatus(SpeechStatus);
            return;
        }
        microphoneState = listen ? Pose.Starting : Options.Voice.Microphone ? Pose.Setup : Pose.Off;
        speechStatusKind = !Options.Voice.Microphone ? SpeechStatusKind.Off :
            !listen ? SpeechStatusKind.NeedsVoice : SpeechStatusKind.Starting;
        Speech.Listen(Options.Voice, Options.Name, listen, Options.Commands[LocalCommand.Stop],
            stream: StreamSpeech, language: Options.ResolvedSpeechLanguage, shortPrompt: Options.ShortSpeechPrompt());
        ShowState();
        Panel.Mic.Text = SpeechStatus;
        PreferencesWindow?.ShowSpeechStatus(SpeechStatus);
    }

    internal bool EnsureSpeechReady(Window? owner = null, string? recognizerMode = null)
    {
        if (!devices || isolated || closed) return true;
        var mode = string.IsNullOrWhiteSpace(recognizerMode) ? Options.Voice.Recognizer : recognizerMode;
        var state = SpeechSetup.Inspect(mode);
        if (state.Ready) return true;

        var dialog = new SpeechSetupWindow(state);
        if (owner != null)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        if (dialog.ShowDialog() == true && dialog.InstalledSuccessfully)
        {
            var nextMode = dialog.SelectedGpu ? "auto" : "cpu";
            if (!dialog.SelectedGpu && Options.Voice.Recognizer == "cuda")
            {
                Options.Voice = Options.Voice with { Recognizer = nextMode };
                try { file.Save(Options); } catch { }
            }
            return true;
        }
        return false;
    }

    internal void Enroll(Window owner, Guid? id, bool retain)
    {
        if (closed || enrollment != null || !devices) return;
        localWake = 0;
        if (Control.Running) Command(LocalCommand.Stop);
        StopTranscription();
        Speech.Command("off");
        microphoneState = Pose.Setup;
        ShowState();
        var window = enrollment = new(this, id, retain) { Owner = owner };
        bool saved;
        try { saved = window.ShowDialog() == true; }
        finally
        {
            enrollment = null;
            discardThrough = Environment.TickCount64;
            Listen();
        }
        if (saved && owner == Panel && Active)
        {
            Message(AppLocale.T(
                $"Голос добавлен. Когда откроются глаза, скажите «{Options.Name}, который час?»",
                $"Voice added. When the eyes open, say \"{Options.Name}, what time is it?\""));
        }
    }

    internal void DeleteVoice(Guid id)
    {
        Voices.Delete(id);
        discardThrough = Environment.TickCount64;
        Revoke();
        Listen();
    }

    internal void OnSpeech(SpeechEvent e)
    {
        if (closed || Playback != null) return;
        if (e.Event == "meter")
        {
            if (enrollment == null && Options.Voice.Microphone)
            {
                MicrophoneLevel?.Invoke(e.Level);
            }
            return;
        }
        if (e.Event == "pcm")
        {
            if (transcription is { } turn && turn.Start == e.Start && e.Pcm != null)
                turn.Push(e.Pcm);
            return;
        }
        if (e.Event is "gap" or "error")
        {
            localWake = 0;
            StopTranscription();
        }
        if (enrollment == null && (e.Event == "noise" || e.Event == "utterance" && e.Final) &&
            AwaitTranscription(e)) return;
        VoiceEvent?.Invoke(e.Pcm == null ? e : e with { Pcm = null });
        if (enrollment != null) { enrollment.Event(e); return; }
        switch (e.Event)
        {
            case "gap":
                ForgetRead();
                bool interrupted = hearing || Control.Running || Pending != null;
                if (hearing) discardThrough = Math.Max(discardThrough, listeningSince);
                if (Control.Running || Pending != null) Command(LocalCommand.Stop);
                hearing = false;
                VoiceTrace.Gap(e.Source == "overload");
                if (Active && interrupted) Message(AppLocale.T("Часть речи потеряна. Повторите поручение целиком.", "Part of the speech was lost. Please repeat your request."));
                ShowState();
                return;
            case "error":
                ForgetRead();
                if (hearing && (Control.Running || Pending != null))
                    Command(LocalCommand.Stop);
                if (e.Source == "process" && e.Kind == "decoder-timeout" && !retriedStartup &&
                    !Active && !Muted && !Control.Running)
                {
                    retriedStartup = true;
                    discardThrough = Environment.TickCount64;
                    Listen();
                    return;
                }
                microphoneState = Pose.Failed;
                speechStatusKind = SpeechStatusKind.Failed;
                Panel.Mic.Text = SpeechStatus;
                PreferencesWindow?.ShowSpeechStatus(SpeechStatus);
                if (Active) Message(SpeechStatus);
                restartSpeech = true;
                inputGeneration++;
                hearing = false;
                ShowState();
                return;
            case "listening" when e.Source == "warming":
                retriedStartup = false;
                return; // A cached recognizer can beat the first microphone callback.
            case "capturing":
            case "listening":
                if (!Options.Voice.Microphone || !Unrestricted && Voices.Available.Count == 0) return;
                restartSpeech = false;
                if (e.Event == "listening") retriedStartup = false;
                microphoneState = null;
                speechStatusKind = SpeechStatusKind.Active;
                Panel.Mic.Text = SpeechStatus;
                PreferencesWindow?.ShowSpeechStatus(SpeechStatus);
                ShowState();
                return;
            case "onset":
                if (e.Start <= discardThrough || e.Start <= interrupts.StoppedThrough ||
                    hearing && e.Start <= listeningSince) return;
                ForgetRead();
                DropPreview();
                if (transcription is { } previous)
                    discardThrough = Math.Max(discardThrough, previous.Start);
                StopTranscription(release: false);
                listeningSince = e.Start;
                StartTranscription(e.Start);
                voicedAt = Math.Max(e.VoicedAt, e.Start);
                speechScreen = screenRevision;
                endpoint = previewThrough = 0;
                hearing = true;
                VoiceTrace.Onset(e.Start);
                // Only an already active session can capture before speaker verification.
                if (Active && !moving) Observer.Signal(important: true, onset: e.Start);
                ShowState();
                return;
            case "speechPause":
                if (hearing && e.Start == listeningSince && transcription is { } speaking && speaking.Start == e.Start)
                {
                    speaking.Paused = e.Paused;
                    speaking.FreshRemote = false;
                    if (e.Paused) ConsiderPreview(speaking);
                }
                return;
            case "endpoint":
                if (!hearing || e.Start != listeningSince || e.Through < voicedAt) return;
                lastEndpointTick = Environment.TickCount64;
                if (transcription is { } finalizing && finalizing.Start == e.Start)
                {
                    finalizing.Paused = true;
                    ConsiderPreview(finalizing);
                    finalizing.Packets.Writer.TryComplete();
                    FinalizeAtEndpoint(finalizing, e);
                }
                endpoint = e.Through;
                VoiceTrace.Endpoint(e.Start, e.Through);
                ShowState();
                SampleSpeech(endpoint, preview: false);
                break;
            case "noise":
                if (e.Start > localWake) localWake = 0;
                if (e.Start != listeningSince) return;
                DropPreview();
                VoiceTrace.Heard(e.Start, SpeechIntent.Ignore, recognized: false, words: false);
                ForgetRead();
                hearing = false;
                ShowState();
                return;
            case "utterance":
                try { HandleSpeech(e); }
                finally
                {
                    if (e.Final)
                    {
                        // Process cancellation before unlocking the next reviewed action.
                        // A newer segment may already have started while this one was decoding.
                        if (e.Start == listeningSince || !hearing)
                        {
                            hearing = false;
                            ForgetRead();
                        }
                        ShowState();
                    }
                }
                break;
        }
    }

    void HandleSpeech(SpeechEvent e)
    {
        if (e.Start <= interrupts.StoppedThrough) return;
        if (e.Text == null || e.Start <= discardThrough || !Options.Voice.Microphone)
        {
            return;
        }
        if (e.Kind == "interrupt")
        {
            // The optional CPU recognizer can only ask to stop. It never completes a turn or a review.
            Commands.Addressed(Options.Name, e.Text, out var control);
            if (e.Final || Commands.Normalize(control) != Commands.Normalize(Options.Commands[LocalCommand.Stop])) return;
        }
        var vector = e.Embedding ?? [];
        bool matchesConsent = e.Final && Pending is { } offer &&
            Options.Consent.Matches(e.Text, true, true, offer.Risk, Options.Name) &&
            Speakers.RecognizesPhrase(Voices.Available.Values, vector, e.Text, control: null);
        bool enrolled = Unrestricted || matchesConsent || Speakers.Identify(Voices.Available, vector, false) != null;
        if (!enrolled && Active)
        {
            Commands.Addressed(Options.Name, e.Text, out var body);
            if (e.Final)
                foreach (var key in new[] { LocalCommand.Listen, LocalCommand.Pause, LocalCommand.Silence })
                    if (Commands.Normalize(body) == Commands.Normalize(Options.Commands[key]))
                        enrolled = Speakers.RecognizesPhrase(Voices.Available.Values, vector, body, key);
            foreach (var key in new[] { LocalCommand.Stop, LocalCommand.End })
                if (Commands.Normalize(body) == Commands.Normalize(Options.Commands[key]))
                    enrolled = Speakers.RecognizesStop(Voices.Available.Values, vector, key);
        }
        bool followUp = false;
        if (e.Final && !Active && !Muted && !Control.Paused && Pending == null)
        {
            if (localWake > 0 && e.Start > localWake)
            {
                followUp = enrolled && e.Start <= wakeUntil;
                localWake = 0;
            }
            if (!enrolled && e.Start > 0 && Voices.Available.Count > 0 &&
                Commands.Normalize(e.Text) == Commands.Normalize(Options.Name))
                _ = WaitForSpeaker(e.Start);
        }
        var turn = SpeechPolicy.Route(e.Text, enrolled, e.Final, Active || followUp, Muted, Pending != null,
            Options.Name, Options.Commands);
        if (e.Final)
        {
            if (hearing && e.Start == listeningSince) SampleSpeech(endpoint > 0 ? endpoint : e.Through, preview: false);
            if (turn.Intent != SpeechIntent.Task) DropPreview();
            VoiceTrace.Heard(e.Start, turn.Intent, enrolled, !string.IsNullOrWhiteSpace(e.Text));
            if (!string.IsNullOrWhiteSpace(e.Text))
                AgentTraceLog.Write(isolated,
                    $"=== SPEECH [src={e.Source ?? "local"} active={Active} intent={turn.Intent}] {Privacy.Clean(e.Text)} ===");
        }
        else if (turn.Intent != SpeechIntent.Control)
        {
            // The interval covered by a prefix is its revision. An older
            // hypothesis cannot replace a newer segment or reopen a turn.
            if (e.Through > 0 && (!hearing || e.Start != listeningSince || e.Through <= previewThrough ||
                endpoint > 0 && e.Through > endpoint)) return;
            previewThrough = e.Through;
            if (turn.Intent != SpeechIntent.Prepare && earlyRead?.Segment == e.Start) ForgetRead();
            if (enrolled && hearing && e.Start == listeningSince) SampleSpeech(e.Through, preview: true);
        }
        switch (turn.Intent)
        {
            case SpeechIntent.Activate:
                Activate();
                break;
            case SpeechIntent.Ignore:
                if (e.Final && !enrolled && !Muted && !Control.Running && Pending == null &&
                    Active && e.Start == listeningSince && !string.IsNullOrWhiteSpace(e.Text) &&
                    (Unrestricted || Commands.Addressed(Options.Name, e.Text, out _)))
                    Message(AppLocale.T(
                        "Слышу речь, но не узнал голос. Повторите ближе к микрофону или проверьте профиль в настройках голоса.",
                        "I heard speech, but did not recognize your voice. Move closer to the microphone or check your voice profile."));
                break;
            case SpeechIntent.Control:
                Command(turn.Control!.Value);
                if (turn.Control == LocalCommand.Stop) discardThrough = Math.Max(discardThrough, e.Start);
                break;
            case SpeechIntent.Consent:
                bool authorized = Unrestricted || matchesConsent || Speakers.Identify(Voices.Available, vector, true) != null;
                if (!VoiceConsent(e.Text, authorized, e.Final, e.Start) && question != null)
                {
                    if (e.Start < listeningSince)
                    {
                        Message(AppLocale.T(
                            "Слышу продолжение. Если действие актуально, подтвердите его ещё раз.",
                            "I heard you keep speaking. If this action is still needed, please confirm it again."));
                        break;
                    }
                    // A new utterance invalidates the pending review. Only the exact
                    // enrolled confirmation phrase can authorize the original ticket.
                    Submit(turn.Body, e.Words, e.Start);
                }
                break;
            case SpeechIntent.Prepare:
                Activate();
                PrepareObservation(e.Start);
                if (transcription is { } current && current.Start == e.Start && enrolled)
                {
                    current.LocalPreview = turn.Body;
                    ConsiderPreview(current);
                }
                break;
            case SpeechIntent.Task:
                Submit(e.Text, e.Words, e.Start, e);
                break;
        }
    }
}
