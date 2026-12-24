using System.Windows.Threading;

namespace Aeris.Speech;

// Opt-in, bounded diagnostics for a live desktop session. No transcript,
// speaker vector, application identifiers, model text or images go to disk.
internal static class VoiceDiagnostics
{
    internal static void Attach(Desktop desktop)
    {
        var path = Path.Combine(AppContext.BaseDirectory, $"voice-check-{Environment.ProcessId}.log");
        var start = Environment.TickCount64;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        double level = 0;
        int samples = 0, lines = 0;
        bool listening = false;
        void Write(string status)
        {
            if (++lines > 1000) return;
            try { File.AppendAllText(path, $"{Environment.TickCount64 - start} {status}\n"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        void Level(double peak) { level = Math.Max(level, peak); samples++; }
        void OnSpeech(SpeechEvent e)
        {
            if (e.Event == "listening")
            {
                listening = true;
                desktop.Speech.Post(new { op = "meter", enabled = true });
            }
            if (e.Event is "capturing" or "listening" or "error" or "gap" or "onset" or "endpoint" or "noise") Write(e.Event);
            if (e.Event == "endpoint" && e.Through > 0) Write($"speech-end {e.Through - start}");
            if (e.Final) Write($"final text={!string.IsNullOrWhiteSpace(e.Text)} words={e.Words?.Length ?? 0}");
        }
        void OnEvent(string kind)
        {
            if (kind is "wake-local" or "begin" or "plan" or "plan-preview" or "plan-preview-reused" or "plan-preview-discarded" or "plan-first" or "revised" or "aside-resumed"
                or "decision-access" or "decision-text" or "decision-image" or "decision-ready" or "decision-invalid"
                or "step-not-started" or "replan" or "recheck-after-motion" or "input-blocked" or "verified" or "verified-visual"
                or "stt-local" or "stt-unavailable" or "stt-inworld" or "launch" or "marker" or "dispatch" or "task-verified" or "end" or "notification"
                or "point-found" or "point-empty" or "point-unmatched" or "point-recapture" or "frame-unavailable"
                or "card-restored" or "card-hidden" or "card-moved" or "consent" or "stop" or "provider" or "offline" or "launch-ready") Write(kind);
        }
        string? last = null;
        void Trace()
        {
            var status = desktop.VoiceTrace.Description;
            // Do not copy the planner's configured name or model ID.
            var intake = status.Split(['·', '\n'])[0].Trim();
            if (last != intake) Write(intake);
            last = intake;
        }
        timer.Tick += (_, _) =>
        {
            if (samples > 0) Write($"meter n={samples} peak={Math.Round(20 * Math.Log10(Math.Max(level, .000001)))}dB active={desktop.Active}");
            samples = 0;
            level = 0;
            if (Environment.TickCount64 - start < 600_000) return;
            timer.Stop();
            desktop.VoiceEvent -= OnSpeech;
            desktop.MicrophoneLevel -= Level;
            desktop.Trace -= OnEvent;
            desktop.VoiceTrace.Changed -= Trace;
            if (listening && desktop.PreferencesWindow == null)
                desktop.Speech.Post(new { op = "meter", enabled = false });
            Write("done");
        };
        desktop.VoiceEvent += OnSpeech;
        desktop.MicrophoneLevel += Level;
        desktop.Trace += OnEvent;
        desktop.VoiceTrace.Changed += Trace;
        Write("start");
        timer.Start();
    }
}
