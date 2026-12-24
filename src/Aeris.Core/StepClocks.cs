using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Aeris.Core;

// Monotonic session clock in milliseconds, independent of wall-clock jumps.
public sealed class SessionClock
{
    readonly long start = Stopwatch.GetTimestamp();
    static readonly double ToMs = 1000.0 / Stopwatch.Frequency;

    public double NowMs() => (Stopwatch.GetTimestamp() - start) * ToMs;
}

// Six per-action latency intervals (milliseconds) plus generation and total.
public readonly record struct ClockReadings(
    double? Observation,
    double? Transport,
    double? Inference,
    double? Generation,
    double? Dispatch,
    double? AppResponse,
    double? Feedback,
    double? Total)
{
    public string Format()
    {
        static string F(string label, double? value) =>
            value is { } v ? $"{label}={v.ToString("0.0", CultureInfo.InvariantCulture)}" : $"{label}=-";
        return string.Join(' ',
            F("obs", Observation),
            F("net", Transport),
            F("inf", Inference),
            F("gen", Generation),
            F("disp", Dispatch),
            F("app", AppResponse),
            F("fb", Feedback),
            F("total", Total)) + " ms";
    }
}

public sealed class ActionTiming(int turn, int index, string action)
{
    public int Turn { get; } = turn;
    public int Index { get; } = index;
    public string Action { get; set; } = action;
    public double? FrameMs { get; set; }
    public double? RequestMs { get; set; }
    public double? HeadersMs { get; set; }
    public double? FirstTokenMs { get; set; }
    public double? StepReadyMs { get; set; }
    public double? DispatchedMs { get; set; }
    public double? AppResponseMs { get; set; }
    public double? FeedbackMs { get; set; }
    public int PromptBytes { get; set; }
    public int SchemaBytes { get; set; }
    public int OutputChars { get; set; }
    public bool ReusedObservation { get; set; }
    public bool EarlyStart { get; set; }

    static double? Diff(double? a, double? b) =>
        a is { } start && b is { } end ? Math.Round(Math.Max(0, end - start), 2) : null;

    public ClockReadings Read()
    {
        double? headers = HeadersMs ?? RequestMs;
        return new(
            Observation: Diff(FrameMs, RequestMs),
            Transport: Diff(RequestMs, HeadersMs),
            Inference: Diff(headers, FirstTokenMs),
            Generation: Diff(FirstTokenMs, StepReadyMs),
            Dispatch: Diff(StepReadyMs, DispatchedMs),
            AppResponse: Diff(DispatchedMs, AppResponseMs),
            Feedback: Diff(AppResponseMs, FeedbackMs),
            Total: Diff(FrameMs, DispatchedMs));
    }
}

public readonly record struct PercentilePair(double P50, double P95, int Samples);

public sealed record ClockSummary(
    int Count,
    PercentilePair? Observation,
    PercentilePair? Transport,
    PercentilePair? Inference,
    PercentilePair? Generation,
    PercentilePair? Dispatch,
    PercentilePair? AppResponse,
    PercentilePair? Feedback,
    PercentilePair? Total)
{
    public string FormatLine(string label)
    {
        static string Cell(PercentilePair? p) => p is { } v
            ? $"{v.P50.ToString("0.0", CultureInfo.InvariantCulture)} / {v.P95.ToString("0.0", CultureInfo.InvariantCulture)}"
            : "-";
        return $"| {label} | {Count} | {Cell(Observation)} | {Cell(Transport)} | {Cell(Inference)} | {Cell(Generation)} | {Cell(Dispatch)} | {Cell(AppResponse)} | {Cell(Feedback)} | {Cell(Total)} |";
    }

    public static string TableHeader =>
        "| scenario | n | obs p50/p95 | net p50/p95 | inf p50/p95 | gen p50/p95 | disp p50/p95 | app p50/p95 | fb p50/p95 | total p50/p95 |\n" +
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|";
}

// Bounded thread-safe timing history for one AERIS session or benchmark run.
public sealed class ClockBook(int capacity = 256)
{
    readonly Lock sync = new();
    readonly List<ActionTiming> entries = [];
    readonly int limit = Math.Max(1, capacity);

    public SessionClock Clock { get; } = new();

    public void Record(ActionTiming timing)
    {
        lock (sync)
        {
            if (entries.Count >= limit) entries.RemoveAt(0);
            entries.Add(timing);
        }
    }

    public ActionTiming[] Snapshot()
    {
        lock (sync) return [.. entries];
    }

    public void Clear()
    {
        lock (sync) entries.Clear();
    }

    public ClockSummary Summarize() => Summarize(Snapshot());

    public static ClockSummary Summarize(IReadOnlyList<ActionTiming> items)
    {
        var readings = items.Select(i => i.Read()).ToArray();
        return new(
            readings.Length,
            Stats(readings.Select(r => r.Observation)),
            Stats(readings.Select(r => r.Transport)),
            Stats(readings.Select(r => r.Inference)),
            Stats(readings.Select(r => r.Generation)),
            Stats(readings.Select(r => r.Dispatch)),
            Stats(readings.Select(r => r.AppResponse)),
            Stats(readings.Select(r => r.Feedback)),
            Stats(readings.Select(r => r.Total)));
    }

    public static PercentilePair? Stats(IEnumerable<double?> values)
    {
        var sorted = values.Where(v => v.HasValue).Select(v => v!.Value).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return null;
        return new(Percentile(sorted, 0.50), Percentile(sorted, 0.95), sorted.Length);
    }

    static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 1) return Math.Round(sorted[0], 2);
        double pos = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(pos);
        int hi = Math.Min(sorted.Length - 1, lo + 1);
        double frac = pos - lo;
        return Math.Round(sorted[lo] + (sorted[hi] - sorted[lo]) * frac, 2);
    }

    public string FormatReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine(ClockSummary.TableHeader);
        sb.AppendLine(Summarize().FormatLine("all"));
        return sb.ToString();
    }
}
