using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Aeris.Core;
using Aeris.Speech;
using Aeris.UI;
using Aeris.Vision;
using Aeris.Windows;
using Control = Aeris.Core.Control;

namespace Aeris;

internal sealed partial class Desktop : IDisposable
{
    internal Drop Icon { get; } = new();
    internal Prompt Panel { get; } = new();
    internal Marker Marker { get; } = new();
    internal Control Control { get; } = new();
    internal ClockBook Clocks { get; } = new();
    internal Display Screen { get; private set; } = Display.All()[0];
    internal Capture Capture { get; }
    internal ProtectedScreen ProtectedScreen { get; }
    internal Observer Observer { get; }
    internal bool Active { get; private set; }
    internal bool Muted { get; private set; }
    internal Options Options { get; private set; }
    internal event Action<string>? Trace;
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(85) };
    readonly OptionsFile file;
    readonly Action quit;
    readonly Interrupts interrupts;
    readonly ScreenEvents changes;
    nint target;
    Box anchor;
    int marked;
    bool closed;
    volatile bool moving;
    long screenRevision;
    string lastStatus = "";
    internal bool HotkeyReady { get; private set; }
    internal bool Practice { get; init; }
    internal bool AllowShell { get; set; }
    internal bool ForceUnrestricted { get; set; }
    internal bool Unrestricted => !isolated || ForceUnrestricted;
    internal bool ShellEnabled => (!isolated || AllowShell || ForceUnrestricted) && Options.Tools.Contains(Tool.Automation) &&
        Protection.Allows(new("explorer", "shell"));

    internal Desktop(OptionsFile file, Action quit, Func<int, bool>? permitted = null, bool devices = true,
        Func<Action<SpeechEvent>, SpeechHost>? speech = null, Func<Input.Packet[], uint>? submit = null)
    {
        this.file = file;
        this.quit = async () =>
        {
            Control.Stop();
            Revoke();
            if (FileWindow != null) { quitAfterFile = true; return; }
            foreach (var draft in Drafts.ToArray())
            {
                draft.Close();
                if (draft.IsVisible) { ShowState(); return; }
            }
            Command(LocalCommand.End);
            await RecordingFinished;
            quit();
        };
        Options = file.Load();
        AppLocale.Apply(Options.Language);
        RefreshLocalizedUi();
        isolated = permitted != null;
        book = new(() => new Aeris.Cloud.Spending(file.Root) { Limits = Options.Limits });
        this.devices = devices;
        Speech = speech?.Invoke(OnSpeech) ?? new(OnSpeech);
        Voices = new(file.Root);
        Voices.Load();
        Protection.SetPersistent(Options.Exclusions);
        History = new(Protection);
        Session = new(Protection);
        Workspace = new(Protection, () => Options, () => Screen, permitted);
        Input = new(Control, submit);
        Capture = new(Workspace, Protection, () => Options);
        ProtectedScreen = new(Capture, Workspace, Protection, () => Screen);
        Observer = new(Capture, () => Screen, () => Options.Vision, () => speechActive || Control.Running, Protection);
        Speech.BeforeDispatch = e =>
        {
            var pending = Control.QueueSpeech(() => Input.Held);
            if (e.Event == "onset") Observer.Signal(important: true, onset: e.Start);
            return pending;
        };
        changes = new((window, important) =>
        {
            if (Active && !moving && Accessible.OnDisplay(window, Screen) &&
                Workspace.Identify(window) is { } source && Workspace.Visible(source)) Observer.Signal(important);
        });
        Observer.Failure += error => ui.InvokeAsync(() =>
        {
            if (!Active || closed) return;
            Control.Stop();
            ShowState();
            Message(AppLocale.T(
                $"Наблюдение приостановлено ({error}). Откройте сеанс заново.",
                $"Screen observation paused ({error}). Start a new session."));
        });
        Control.Settings = Options.Transfer;
        interrupts = new(Control, cmd => ui.InvokeAsync(() =>
        {
            // The input pump already applied Stop/Pause. Its delayed notification must not cancel a newer task.
            if (cmd == LocalCommand.Stop && Control.Running || cmd == LocalCommand.Pause && !Control.Paused) return;
            Command(cmd);
        }, DispatcherPriority.Send), OnActivity, () => Input.Held);
        HotkeyReady = interrupts.SetKeys(Options.Shortcuts).Length == 0;
        Icon.Opened += Open;
        Icon.Moving += drag =>
        {
            if (drag) BeginMove();
            else FinishMove(Display.At(Icon.Bounds().Center), false);
        };
        Icon.Closing += (_, e) => { if (!closed) { e.Cancel = true; ui.InvokeAsync(this.quit); } };
        Icon.Stop.Click += (_, _) => Command(LocalCommand.Stop);
        Icon.MicToggled += ToggleMicrophone;
        Panel.FirstVoice.Click += (_, _) => Enroll(Panel, null, Options.Voice.Retain);
        Panel.SizeChanged += (_, _) => Align();
        Icon.ContextMenuOpening += (_, _) => FillMenu();
        Icon.ContextMenu = new ContextMenu();
        watch.Tick += (_, _) => Track();
    }

    internal void RefreshLocalizedUi()
    {
        Aeris.Cloud.CloudLocale.IsRussian = AppLocale.IsRussian;
        Icon.ApplyLocalization();
        Panel.ApplyLocalization();
        Marker.ApplyLocalization();
        if (Practice)
        {
            Panel.Mic.Text = AppLocale.T("Учебный режим. Микрофон и облако выключены.", "Practice mode. Microphone and cloud are off.");
            Icon.Sphere.ToolTip = AppLocale.T("AERIS  ·  Учебный режим", "AERIS  ·  Practice Mode");
        }
    }

    internal void Start()
    {
        Listen();
        Track();
        Icon.Show();
        MaintainArchive(true);
        if (!isolated && Options.Tools.Contains(Tool.Integration))
            installed = Task.Run(InstalledPrograms.Read);
        RefreshLocalizedUi();
        var p = Options.Position;
        Screen = p is { } pos ? Display.At(pos) : Display.All()[0];
        Place(p);
        if (!interrupts.Available || !HotkeyReady)
            Message(AppLocale.T(
                "Защита ввода недоступна. Проверьте горячую клавишу и перезапустите AERIS.",
                "Input protection is unavailable. Check the Stop hotkey and restart AERIS."));
    }

    internal void ToggleMicrophone()
    {
        if (closed) return;
        ReloadExternalOptions();
        bool next = !Options.Voice.Microphone;
        if (!next && Control.Running) Command(LocalCommand.Stop);
        if (!next && Active) Command(LocalCommand.End);
        Options.Voice = Options.Voice with { Microphone = next };
        try { file.Save(Options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Listen();
        ShowState();
    }

    static System.Windows.Shapes.Path MenuIcon(string data, string strokeHex = "#94A3B8") => new()
    {
        Width = 14,
        Height = 14,
        Stretch = System.Windows.Media.Stretch.Uniform,
        Stroke = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(strokeHex)!,
        StrokeThickness = 1.6,
        StrokeStartLineCap = System.Windows.Media.PenLineCap.Round,
        StrokeEndLineCap = System.Windows.Media.PenLineCap.Round,
        StrokeLineJoin = System.Windows.Media.PenLineJoin.Round,
        Data = System.Windows.Media.Geometry.Parse(data)
    };

    void FillMenu()
    {
        var menu = Icon.ContextMenu!;
        menu.Items.Clear();
        void Add(string name, string iconData, Action run, string strokeHex = "#CBD5E1")
        {
            var item = new MenuItem { Header = name, Icon = MenuIcon(iconData, strokeHex) };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }

        if (Control.Running)
        {
            Add(AppLocale.T("Стоп", "Stop"), "M3,3 L11,3 L11,11 L3,11 Z", () => Command(LocalCommand.Stop), "#FB7185");
            Add(Control.Paused ? AppLocale.T("Продолжить", "Resume") : AppLocale.T("Пауза", "Pause"),
                Control.Paused ? "M4,2.5 L11.5,7 L4,11.5 Z" : "M4.5,2.5 L4.5,11.5 M9.5,2.5 L9.5,11.5",
                () => Command(Control.Paused ? LocalCommand.Resume : LocalCommand.Pause), "#FCD34D");
            menu.Items.Add(new Separator());
        }

        if (Options.Voice.Microphone)
            Add(AppLocale.T("Выключить микрофон", "Mute microphone"), "M7,1.5 A2.2,2.2 0 0 1 9.2,3.7 L9.2,6.8 M4.8,4.8 L4.8,6.8 A2.2,2.2 0 0 0 8.5,8.4 M2.8,6.6 A4.2,4.2 0 0 0 9.6,9.9 M7,10.8 L7,13 M4.8,13 L9.2,13 M2,2 L12,12", ToggleMicrophone, "#FDA4AF");
        else
            Add(AppLocale.T("Включить микрофон", "Unmute microphone"), "M7,1.5 A2.2,2.2 0 0 1 9.2,3.7 L9.2,6.8 A2.2,2.2 0 0 1 4.8,6.8 L4.8,3.7 A2.2,2.2 0 0 1 7,1.5 Z M2.8,6.6 A4.2,4.2 0 0 0 11.2,6.6 M7,10.8 L7,13 M4.8,13 L9.2,13", ToggleMicrophone, "#6EE7B7");

        if (Active && Panel.IsVisible && Pending == null)
            Add(AppLocale.T("Скрыть ответ", "Hide reply"), "M2,7 C4,3.5 10,3.5 12,7 C10,10.5 4,10.5 2,7 M2,2 L12,12", HideText);
        if (Marker.IsVisible)
            Add(AppLocale.T("Убрать подсказку", "Clear hint"), "M3,3 L11,11 M11,3 L3,11", ClearMark);

        menu.Items.Add(new Separator());
        if (!Practice)
            Add(AppLocale.T("Настройки", "Settings"), "M7,4.5 A2.5,2.5 0 1 0 7,9.5 A2.5,2.5 0 1 0 7,4.5 M7,1.5 L7,3 M7,11 L7,12.5 M1.5,7 L3,7 M11,7 L12.5,7 M3.1,3.1 L4.2,4.2 M9.8,9.8 L10.9,10.9 M10.9,3.1 L9.8,4.2 M4.2,9.8 L3.1,10.9", Settings, "#7DD3FC");
        Add(AppLocale.T("Выход", "Exit"), "M7,1.8 L7,7 M4,3.4 A4.8,4.8 0 1 0 10,3.4", quit, "#FCA5A5");
    }

    internal void Switch(Display screen)
    {
        if (moving) return;
        BeginMove();
        FinishMove(screen, true);
    }

    void BeginMove()
    {
        ForgetRead();
        moving = true;
        screenRevision++;
        Control.Moving(true);
        Observer.Stop(false);
        if (Pending != null)
        {
            decision?.TrySetResult(null);
            ClearReview();
        }
        Panel.Hide();
        ClearMark();
        target = 0;
    }

    void FinishMove(Display screen, bool reposition)
    {
        if (screen != Screen) notificationPosition = null;
        Screen = screen;
        Panel.Present(textStyle, Screen);
        if (reposition) Place(null);
        StorePosition();
        moving = false;
        Track();
        Control.Moving(false);
        if (Active) Observer.Start();
    }

    void StorePosition()
    {
        ReloadExternalOptions();
        var r = Icon.Bounds();
        Options.Position = new(r.Left, r.Top);
        try { file.Save(Options); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message(AppLocale.T("Не удалось сохранить позицию.", "Failed to save window position."));
        }
    }

    void Place(Pixel? where)
    {
        var area = Screen.Work;
        var point = where ?? new Pixel(area.Right - (int)(128 * Screen.Scale), area.Bottom - (int)(125 * Screen.Scale));
        Icon.PlaceOverlay(area.Clamp(point, (int)Math.Ceiling(Icon.Width * Screen.Scale), (int)Math.Ceiling(Icon.Height * Screen.Scale)));
        Align();
    }

    void Align()
    {
        if (!Panel.IsVisible) return;
        var area = Screen.Work;
        var b = Icon.Bounds();
        var width = (int)Math.Ceiling(Panel.ActualWidth * Screen.Scale);
        var height = (int)Math.Ceiling(Panel.ActualHeight * Screen.Scale);
        var x = b.Left - width - 5 >= area.Left ? b.Left - width - 5 : b.Right + 5;
        Pixel fallback = notificationPosition ?? new(x, b.Bottom - height);
        Panel.PlaceOverlay((Pending == null ? textStyle : new AnnotationStyle()).Place(area, width, height, fallback, Screen.Scale));
    }

    void Track()
    {
        if (moving) return;
        var w = Native.GetForegroundWindow();
        if (w == 0 || Native.Pid(w) == Environment.ProcessId && Workspace.Owned(w) == null) return;
        Native.GetWindowRect(w, out var rect);
        if (target != w || anchor != rect) ClearMark();
        target = Accessible.OnDisplay(w, Screen) ? w : 0;
        anchor = rect;
        if (!isolated)
        {
            Icon.RaiseTopmost();
            if (Panel.IsVisible) Panel.RaiseTopmost();
        }
    }

    void OnActivity(bool motion)
    {
        Interlocked.Increment(ref inputEpoch);
        // Every motion still revokes the input permit. A passive mark can survive a hover.
        if (motion && Volatile.Read(ref marked) == 1) return;
        if (Interlocked.Exchange(ref marked, 0) != 0) ui.InvokeAsync(() =>
        {
            if (Volatile.Read(ref marked) == 0) ClearMark();
        });
    }

    void ClearMark()
    {
        Interlocked.Exchange(ref marked, 0);
        if (Marker.Editable) annotationRevision++;
        Marker.Clear();
    }

    void Mark(Target t, string note, bool click)
    {
        annotationRevision++;
        Marker.Point(t.Rect, Screen, note, click);
        Interlocked.Exchange(ref marked, click ? 2 : 1);
        Trace?.Invoke("marker");
    }

    internal void Activate()
    {
        if (Active) return;
        localWake = 0;
        WebHandlers.Refresh();
        Track();
        SessionId = Guid.NewGuid();
        speechAllowedFrom = Environment.TickCount64;
        LastTaskId = null;
        Active = true;
        PrepareSpeech();
        _ = PreparePlanner();
        changes.Start();
        Observer.Start();
        StartRecording();
        stoppedVideo = false;
        StartVideo();
        watch.Start();
        ShowState();
        WatchNetwork(true);
        _ = BudgetStatus();
    }

    internal void Open()
    {
        Activate();
        Track();
        if (Practice) Message(AppLocale.T(
            "Ответы видны поверх рабочего окна. Завершить сеанс можно в меню «Капли».",
            "Replies appear over your active window. Use the Drop context menu to exit."));
        else if (LastMessage != null) { Panel.Show(); Align(); }
        else if (!Options.Voice.Microphone || !Unrestricted && Voices.Available.Count == 0) Message(SpeechStatus);
    }

    void ShowState(Pose? pose = null)
    {
        AccountTime();
        ShowReview();
        bool running = Control.Running;
        var state = Muted ? Pose.Muted : Control.Paused ? Pose.Held :
            microphoneState is { } mic && !running ? mic :
            hearing ? (endpoint > 0 ? Pose.Decoding : Pose.Hearing) :
            !Active && localWake == 0 ? Pose.Idle : pose ?? (running ? Pose.Work : Pose.Listen);
        Icon.Set(state, running || VideoRunning, Options.Motion);
        Icon.SetMicrophone(Options.Voice.Microphone);
        if (!isolated && Icon.IsVisible) Icon.RaiseTopmost();
        Panel.Mic.Visibility = Practice ? Visibility.Visible : Visibility.Collapsed;
        Panel.FirstVoice.Visibility = !Unrestricted && Active && devices && !running && !VideoRunning && !Muted &&
            Options.Voice.Microphone && Voices.Available.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void SetOrigin(string heading)
    {
        Panel.ReplyOrigin.Text = heading;
        Panel.ReplyOrigin.Visibility = heading.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Message(string text) => Message(text, "");

    void Message(string text, string heading)
    {
        SetOrigin(heading);
        if (Pending != null && question != null && !text.Contains(question, StringComparison.Ordinal))
            text += "\n\n" + question;
        lastMessage = text;
        annotationRevision++;
        Panel.Present(Pending == null ? textStyle : new(), Screen);
        Panel.Reply.Text = text;
        Panel.Scroll.ScrollToHome();
        Trace?.Invoke("notification");
        if (!Panel.IsVisible) Panel.Show();
        Align();
    }

    internal void Command(LocalCommand cmd)
    {
        if (closed) return;
        if (enrollment != null && cmd is LocalCommand.End or LocalCommand.Stop)
        {
            Speech.Command("off");
            enrollment.Close();
        }
        ForgetRead();
        if (cmd is LocalCommand.Stop or LocalCommand.Pause or LocalCommand.Mute or LocalCommand.End)
        {
            localWake = 0;
            StopTranscription();
        }
        switch (cmd)
        {
            case LocalCommand.Stop:
                if (Control.Current is { } cancelled) VoiceTrace.Finish(cancelled, StepStatus.Cancelled);
                Control.Stop();
                StopVideo(true);
                discardThrough = Environment.TickCount64;
                hearing = false;
                Revoke();
                ClearMark();
                if (Active) Message(AppLocale.T("Остановлено. Сеанс открыт.", "Stopped. Session remains open.") + (batchProgress == null ? "" : "\n" + batchProgress));
                batchProgress = null;
                Trace?.Invoke("stop");
                break;
            case LocalCommand.Pause: Control.Pause(); ClearMark(); if (Active) Message(AppLocale.T("На паузе.", "Paused.")); break;
            case LocalCommand.Resume:
                Control.Continue();
                if (Pending != null && question != null) Message(question); else Panel.Hide();
                break;
            case LocalCommand.End:
                Control.Stop();
                StopVideo();
                FinishRecording();
                Control.TransferNow();
                batchProgress = null;
                discardThrough = Environment.TickCount64;
                Speech.Command("clear");
                hearing = false;
                Revoke();
                ForgetContent();
                ForgetRoute();
                Protection.End();
                Active = Muted = false;
                WatchNetwork(false);
                _ = BudgetStatus();
                changes.Stop();
                Observer.Stop(true);
                watch.Stop();
                target = 0;
                Panel.Hide();
                break;
            case LocalCommand.Mute: Muted = true; break;
            case LocalCommand.Listen:
                Muted = false;
                speechAllowedFrom = Environment.TickCount64;
                PrepareSpeech();
                break;
            case LocalCommand.Erase: ClearMark(); break;
            case LocalCommand.Grant:
                Control.TransferNow();
                if (Pending == null) Panel.Hide();
                else if (question != null) Message(question);
                break;
            case LocalCommand.Keep: Control.KeepControl(); break;
            case LocalCommand.Silence: HideText(); ClearMark(); break;
        }
        ShowState();
    }

    Job? BeginCommand(long? segment, Guid? taskId = null)
    {
        if (segment <= interrupts.StoppedThrough) return null;
        var job = Control.BeginTurn(LastTaskId, taskId);
        if (hearing && segment < listeningSince) Control.Recognizing(true);
        if (segment == null || segment > interrupts.StoppedThrough) return job;
        Control.End(job);
        return null;
    }

    internal void Submit(string text, SpokenWord[]? words = null, long? segment = null, SpeechEvent? utterance = null)
    {
        if (closed) return;
        var early = TakeRead(segment);
        Commands.Addressed(Options.Name, text, out var body);
        Activate();
        if (body.Length == 0) return;
        var normalized = Commands.Normalize(body);
        foreach (var (cmd, name) in Options.Commands)
            if (normalized == Commands.Normalize(name)) { Command(cmd); return; }
        if (Muted) { Message(AppLocale.T($"Приём поручений на паузе. Скажите «{Options.Commands[LocalCommand.Listen]}».", $"Listening is paused. Say \"{Options.Commands[LocalCommand.Listen]}\".")); return; }
        if (Pending != null && ConsentOptions.Declined(body))
        {
            Respond(Pending.Id, false);
            return;
        }
        if (Control.Reviewed && ConsentOptions.Declined(body))
        {
            Command(LocalCommand.Stop);
            return;
        }
        bool consentPhrase = normalized == Commands.Normalize(Options.Consent.Strict) ||
            Options.Consent.Matches(text, true, true, Risk.Significant, Options.Name) ||
            Options.Consent.Matches(text, true, true, Risk.High, Options.Name);
        if (Pending != null && consentPhrase)
        {
            if (question != null) Message(question);
            return;
        }
        if (Pending == null && consentPhrase)
        {
            Message(AppLocale.T("Сейчас нет действия для подтверждения.", "There is no action waiting for confirmation."));
            return;
        }
        Track();
        // Keep ordinary output in place while the planner decides whether to edit it.
        if (Control.Running || Pending != null || Panel.Choices.Children.Count > 0 || !HasProvider)
        {
            ClearMark();
            Panel.Hide();
        }
        var suspended = Pending == null && !Control.Reviewed && !Control.Paused &&
            interruptible?.Owner == Control.Current ? interruptible : null;
        Revoke();
        batchProgress = null;
        var taskId = Control.Running ? null : utterance?.BillingId;
        var expectedPreviewId = taskId ?? Control.Current?.Id;
        if (preview != null && preview.Id != expectedPreviewId || nativePreview != null && nativePreview.Id != expectedPreviewId)
            DropPreview();
        if (BeginCommand(segment, taskId) is not { } job) { DropPreview(); return; }
        bool correction = job.Revision > 1 || Session.IsCorrection(body);
        History.Remember(correction ? Speaker.Correction : Speaker.User, body);
        Session.RecordUser(body, correction, Workspace.Identify(target)?.Surface);
        spokenRequest = (job, body, null);
        if (LastTaskId != job.Id) PreviousTaskId = LastTaskId;
        LastTaskId = job.Id;
        VoiceTrace.Begin(segment, job);
        ShowState();
        Trace?.Invoke("begin");
        if (job.Revision > 1) Trace?.Invoke("revised");
        _ = Run(job, body, words, early, suspended);
    }

    internal bool ForceNativeAgent { get; set; }

    async Task<Report> Resolve(Job job, string body, SpokenWord[]? words, SpokenView? early, Suspended? suspended)
    {
        if (!isolated) await ui.InvokeAsync(ReloadExternalOptions);
        if (!interrupts.Available || !HotkeyReady) return new(AppLocale.T("Проверьте доступность перехвата и горячей клавиши.", "Check input hook availability and the Stop hotkey."));
        if (!HasProvider) return new(NoProvider, true);
        if (ForceNativeAgent || Unrestricted && !isolated)
            return await new NativeAgent(this, job, body).Run();
        return await new AgentRun(this, job, body, words, early, suspended).Run();
    }

    async Task Run(Job job, string body, SpokenWord[]? words, SpokenView? early, Suspended? suspended)
    {
        var previousMark = Marker.Revision;
        Report outcome;
        try
        {
            // A revoked file review may still own the foreground.
            await filesIdle.WaitAsync(job.Cancellation);
            outcome = await Resolve(job, body, words, early, suspended);
        }
        catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested) { return; }
        catch (RequestBlocked ex) { outcome = new(ex.Message); }
        catch (TimeoutException) { outcome = new(AppLocale.T("Окно не отвечает. Проверьте результат перед повтором.", "Window did not respond. Check the result before retrying.")); }
        catch (InvalidOperationException) { outcome = new(AppLocale.T("Элемент изменился или найдено несколько совпадений. Уточните цель.", "The target changed or matched multiple controls. Please clarify.")); }
        catch (Exception ex) { outcome = new(AppLocale.T($"Не удалось проверить результат ({ex.GetType().Name}).", $"Could not verify result ({ex.GetType().Name}).")); }
        finally
        {
            if (spokenRequest?.Owner == job) spokenRequest = null;
        }
        if (!Control.End(job)) return;
        VoiceTrace.Finish(job, outcome.Status);
        batchProgress = null;
        Panel.Choices.Children.Clear();
        if (!outcome.EditedOverlay && Marker.Revision == previousMark) ClearMark();
        ShowState(Marker.IsVisible ? Pose.Point : null);
        if (!outcome.EditedOverlay)
        {
            string result = outcome.DisplayText;
            if (!outcome.LocalOnly)
            {
                var surface = Workspace.Identify(target)?.Surface;
                History.Remember(outcome.FromModel ? Speaker.Assistant : Speaker.Result, outcome.Text, surface);
                Session.RecordAssistant(outcome.Text, outcome.Status == StepStatus.Question ? "needs_input" : "done", surface);
            }
            if (outcome.Status is StepStatus.Answer or StepStatus.Calculated || outcome.Verified || outcome.Highlighted)
                RememberCard(result, outcome.Heading);
            Message(result, outcome.Heading);
            if (outcome.Verified) Trace?.Invoke("task-verified");
        }
        Trace?.Invoke("end");
    }

    void Waiting(Availability state) => ui.InvokeAsync(() =>
    {
        if (!Control.Running || moving || Control.Paused || Pending != null) return;
        state = Control.State();
        if (state.State is WaitReason.Ready or WaitReason.Listening or WaitReason.Pointer or WaitReason.PhysicalInput) return;
        var status = state.State switch
        {
            WaitReason.Countdown => AppLocale.T($"Возьму управление через {Math.Ceiling(state.RemainingMs / 1000d)} с", $"Taking control in {Math.Ceiling(state.RemainingMs / 1000d)} s"),
            WaitReason.NeedPermission => AppLocale.T("Передайте управление, когда будете готовы.", "Hand over control when you are ready."),
            _ => AppLocale.T("Жду освобождения управления", "Waiting for input to be released")
        };
        if (lastStatus == status && LastMessage == status && Panel.IsVisible && Panel.Choices.Children.Count > 0) return;
        ShowState(Pose.Held);
        lastStatus = status;
        Message(status);
        Panel.Choices.Children.Clear();
        Choice(AppLocale.T("Передать сейчас", "Hand over now"), () => Command(LocalCommand.Grant));
        Choice(AppLocale.T("Оставить мне", "Keep control"), () => Command(LocalCommand.Keep));
        Trace?.Invoke(state.State == WaitReason.Countdown ? "countdown" : "transfer-wait");
    });

    void Choice(string name, Action respond)
    {
        var button = new Button { Content = name, Margin = new Thickness(0, 0, 6, 4) };
        button.Click += (_, _) => respond();
        Panel.Choices.Children.Add(button);
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        CommandOnExit();
        foreach (var browser in Browsers.ToArray()) browser.Close();
        Disconnect();
        foreach (var draft in Drafts.ToArray()) { draft.Discard = isolated; draft.Close(); }
        AccountTime();
        flush.Wait(TimeSpan.FromSeconds(4));
        PreferencesWindow?.Close();
        interrupts.Dispose();
        Speech.Dispose();
        Panel.Exiting = true;
        Panel.Close();
        Marker.Close();
        Icon.Close();
    }

    void CommandOnExit()
    {
        StopTranscription();
        WatchNetwork(false);
        ForgetRead();
        StopVideo();
        FinishRecording();
        retentionTimer.Stop();
        watch.Stop();
        changes.Stop();
        Observer.Stop(true);
        Control.Stop();
        Revoke();
        ForgetContent();
    }
}
