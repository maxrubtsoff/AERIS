using System.Threading.Channels;
using Aeris.Cloud;
using Aeris.Core;
using Aeris.Speech;

namespace Aeris;

internal sealed partial class Desktop
{
    internal ITranscriber? TestTranscriber { get; set; }
    bool StreamSpeech
    {
        get
        {
            if (!Options.Cloud.Enabled) return false;
            var speech = Options.Cloud.EffectiveSpeech;
            if (speech.Provider == SpeechProvider.Local) return false;
            if (isolated) return TestTranscriber != null;
            return speech.Provider switch
            {
                SpeechProvider.Inworld => Credentials.Installed(Model.Custom, OpenRouter.Qwen4),
                SpeechProvider.OpenAiCompatible => speech.Endpoint is { } ep &&
                    (speech.LocalEndpoint || File.Exists(Credentials.CustomPath(ep))),
                _ => false
            };
        }
    }
    ITranscriber? recognizer;
    void PrepareSpeech()
    {
        if (!Active || Muted || !Options.Voice.Microphone || !Unrestricted && Voices.Available.Count == 0 ||
            !StreamSpeech || Control.Paused || !Connected) return;
        try
        {
            if (recognizer == null)
            {
                if (isolated) recognizer = TestTranscriber;
                else
                {
                    var speech = Options.Cloud.EffectiveSpeech;
                    var resolvedSpeechLang = Options.ResolvedSpeechLanguage;
                    recognizer = speech.Provider switch
                    {
                        SpeechProvider.Inworld => new Inworld(Book, Options.Cloud.NetworkProxy(), resolvedSpeechLang ?? Options.ResolvedUiLanguage),
                        SpeechProvider.OpenAiCompatible => new OpenAiTranscriber(speech, Options.Cloud.NetworkProxy(), resolvedSpeechLang),
                        _ => null
                    };
                }
            }
            recognizer?.Prepare();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Trace?.Invoke("stt-unavailable"); }
    }

    long speechAllowedFrom;
    long deliveredSttStart;
    AudioTurn? transcription;

    sealed class AudioTurn(long start, Guid? activeTask)
    {
        internal readonly long Start = start;
        internal readonly Guid Job = activeTask ?? Guid.NewGuid();
        internal readonly bool NewTask = activeTask == null;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Channel<byte[]> Packets = Channel.CreateBounded<byte[]>(160);
        internal Task<string> Result = null!;
        internal bool Finishing;
        internal string? LocalPreview, RemotePreview;
        internal bool Proposed, Paused, FreshRemote;
        internal int? Rejected;
        internal SpeechEvent? LocalFallback;

        internal async Task<string> Run(ITranscriber recognizer, Guid session, Action<string> preview)
        {
            try { return await recognizer.Recognize(session, Job, Read(), Stop.Token, preview); }
            catch (HttpRequestException ex) when (ex.StatusCode != null)
            {
                Rejected = (int)ex.StatusCode;
                return "";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { return ""; }
            finally
            {
                Packets.Writer.TryComplete();
                while (Packets.Reader.TryRead(out var packet)) Array.Clear(packet);
            }
        }

        async IAsyncEnumerable<byte[]> Read()
        {
            await foreach (var packet in Packets.Reader.ReadAllAsync(Stop.Token))
            {
                try { yield return packet; }
                finally { Array.Clear(packet); }
            }
        }

        internal void Push(byte[] bytes)
        {
            if (Stop.IsCancellationRequested || Result.IsCompleted) return;
            var copy = bytes.ToArray();
            if (Packets.Writer.TryWrite(copy)) return;
            Array.Clear(copy);
            Stop.Cancel(); // Never splice a partial command across a dropped packet.
        }
    }

    void StartTranscription(long start)
    {
        if (!Active || Muted || Control.Paused || !Connected || !StreamSpeech ||
            !Options.Voice.Microphone || start < speechAllowedFrom || Pending != null) return;
        if (recognizer == null) PrepareSpeech();
        if (recognizer is not { } current) return;
        var turn = transcription = new(start, Control.Current?.Id);
        var session = SessionId;
        turn.Result = Task.Run(() => turn.Run(current, session, text => ui.InvokeAsync(() =>
        {
            if (turn != transcription || !hearing) return;
            Commands.Addressed(Options.Name, text, out var body);
            turn.RemotePreview = body;
            turn.FreshRemote = turn.Paused;
            ConsiderPreview(turn);
        })));
    }

    void StopTranscription(bool release = true)
    {
        if (release)
        {
            DropPreview();
            recognizer?.Reset();
            recognizer = null;
        }
        if (transcription is not { } old) return;
        transcription = null;
        old.Packets.Writer.TryComplete();
        old.Stop.Cancel();
        _ = old.Result.ContinueWith(_ => old.Stop.Dispose(), TaskScheduler.Default);
        if (old.Finishing && old.Start == listeningSince) hearing = false;
    }

    void FinalizeAtEndpoint(AudioTurn turn, SpeechEvent endpointEvent)
    {
        if (!Unrestricted || enrollment != null || turn.Finishing) return;
        turn.Finishing = true;
        turn.Packets.Writer.TryComplete();
        _ = FinishTranscription(turn, endpointEvent, fromEndpoint: true);
    }

    bool AwaitTranscription(SpeechEvent local)
    {
        if (local.Source != "inworld" && local.Start == deliveredSttStart) return true;
        if (transcription is not { } turn || turn.Start != local.Start) return false;
        if (turn.Finishing)
        {
            turn.LocalFallback ??= local;
            return true;
        }
        if (local.Text != null)
        {
            var intent = SpeechPolicy.Route(local.Text, true, true, Active, Muted, Pending != null,
                Options.Name, Options.Commands);
            if (intent.Intent is SpeechIntent.Control or SpeechIntent.Consent)
            {
                StopTranscription();
                return false;
            }
            if (intent.Intent == SpeechIntent.Task && (Unrestricted || Speakers.Identify(Voices.Available, local.Embedding ?? [], false) != null))
            {
                turn.LocalPreview = intent.Body;
                ConsiderPreview(turn);
            }
        }
        turn.Finishing = true;
        turn.Packets.Writer.TryComplete();
        _ = FinishTranscription(turn, local, fromEndpoint: false);
        return true;
    }

    async Task FinishTranscription(AudioTurn turn, SpeechEvent local, bool fromEndpoint)
    {
        string text;
        try { text = await turn.Result.WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { text = ""; }
        if (transcription != turn) return;
        turn.Finishing = false;
        StopTranscription(release: false);
        if (closed || !Active || Muted || !hearing || listeningSince != turn.Start) return;
        if (turn.Rejected is not (>= 400 and < 500)) PrepareSpeech();
        _ = BudgetStatus();
        if (turn.NewTask) local = local with { BillingId = turn.Job };
        if (string.IsNullOrWhiteSpace(text))
        {
            if (turn.Rejected is { } code) Trace?.Invoke($"stt-http-{code}");
            VoiceTrace.Transcription(turn.Start, false, turn.Rejected);
            Trace?.Invoke("stt-local");
            AgentTraceLog.Write(isolated, $"=== STT-EMPTY [fromEndpoint={fromEndpoint} rejected={turn.Rejected?.ToString() ?? "none"} hasLocal={turn.LocalFallback != null}] ===");
            if (fromEndpoint)
            {
                if (turn.LocalFallback is { } fallback)
                    OnSpeech(turn.NewTask ? fallback with { BillingId = turn.Job } : fallback);
                else
                {
                    // Local Whisper may still arrive shortly; reset stuck Decoding pose if it does not.
                    var started = turn.Start;
                    _ = Task.Delay(2500).ContinueWith(_ => ui.InvokeAsync(() =>
                    {
                        if (!closed && hearing && listeningSince == started && deliveredSttStart != started)
                        {
                            hearing = false;
                            ShowState();
                        }
                    }), TaskScheduler.Default);
                }
                return;
            }
            OnSpeech(local);
            return;
        }
        deliveredSttStart = turn.Start;
        VoiceTrace.Transcription(turn.Start, true, null);
        Trace?.Invoke("stt-inworld");
        // Word timings belong to the local decoder and may describe different words.
        OnSpeech(local with { Event = "utterance", Final = true, Source = "inworld", Text = text,
            Words = local.Text != null && Commands.Normalize(text) == Commands.Normalize(local.Text) ? local.Words : null });
    }
}
