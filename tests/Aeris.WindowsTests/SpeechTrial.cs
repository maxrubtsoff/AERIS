using System.Diagnostics;
using System.Text.Json;
using Aeris.Speech;
using Aeris.Windows;

namespace Aeris.WindowsTests;

internal static partial class Program
{
    // One high resolution clock shared by the test audio driver and Windows.
    // No PCM, transcripts, device identifiers, model requests or screen contents.
    sealed class SpeechTrial(string code, string speaker, string path) : IDisposable
    {
        sealed record Event(string Name, double Ms);
        sealed class Turn
        {
            public double First { get; set; }
            public double Last { get; set; }
            public List<Event> Events { get; } = [];
        }

        readonly List<Turn> turns = [];
        readonly double start = Now();
        readonly Dictionary<long, Turn> segments = [];
        Turn? running, submitting;
        int retries;
        static double Now() => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);

        internal void Start()
        {
            host.VoiceEvent += Voice;
            host.Trace += Trace;
        }

        internal bool Passed { get; set; }
        internal void Retry() => retries++;

        void Trace(string name)
        {
            if (turns.Count == 0) return;
            if (name == "begin")
            {
                // In A5 the same task series includes a typed command after the
                // voice command. Only measure the first job started by a transcript.
                running = submitting;
                submitting = null;
            }
            if (name is "stop" or "browser-open" or "read-ahead" or "question-answered") Mark(name);
            else if (running != null) Mark(name, running);
            if (name is "stop" or "end" or "consent") running = null;
        }

        void Mark(string name, Turn? origin = null)
        {
            if (turns.Count == 0) return;
            var turn = origin ?? turns[^1];
            turn.Events.Add(new(name, Math.Round(Now() - turn.Last, 2)));
        }

        void Voice(SpeechEvent e)
        {
            if (e.Event == "signal")
            {
                double first = e.Start / 1000d;
                turns.Add(new() { First = first, Last = first + e.Position });
            }
            else if (e.Event == "onset" && turns.Count > 0)
            {
                segments[e.Start] = turns[^1];
                Mark(e.Event);
            }
            else if (e.Event is "noise" or "error") Mark(e.Event, segments.GetValueOrDefault(e.Start));
            else if (e.Event == "utterance")
            {
                var turn = segments.GetValueOrDefault(e.Start);
                Mark(e.Final ? "final" : e.Kind == "interrupt" ? "interrupt" : "partial", turn);
                if (e.Final)
                {
                    int pid = Native.Pid(Native.GetForegroundWindow());
                    if (pid != Environment.ProcessId && pid != fixture.Id) Mark("outside-fixture", turn);
                }
                if (e.Final) submitting = turn;
                // Time a reviewed action from the reply, excluding the time spent
                // reading the question. A side question never owns the running job.
                if (e.Final && host.Pending is { } offer && e.Text != null && turns.Count > 0 &&
                    host.Options.Consent.Matches(e.Text, true, true, offer.Risk, host.Options.Name))
                {
                    Mark("review-reply", turn);
                    running = turn;
                }
            }
            else if (e.Event == "vad-end" && turns.Count > 0)
                turns[^1].Events.Add(new("vad-end", Math.Round(e.Start / 1000d - turns[^1].Last, 2)));
        }

        public void Dispose()
        {
            host.VoiceEvent -= Voice;
            host.Trace -= Trace;
            var line = JsonSerializer.Serialize(new
            {
                format = 1, code, speaker, passed = Passed, retries, elapsed = Math.Round(Now() - start, 2),
                turns = turns.Select(t => new { begin = Math.Round(t.First - start, 2),
                    end = Math.Round(t.Last - start, 2), events = t.Events })
            }, JsonSerializerOptions.Web);
            File.AppendAllText(path, line + "\n");
            Console.WriteLine($"Speech trial {code}, {turns.Count} turns, {retries} retries, passed {Passed}");
        }
    }
}
