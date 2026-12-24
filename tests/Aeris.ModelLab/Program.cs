using System.Text.Json;
using System.Net;
using System.Net.Http;
using Aeris.Cloud;

namespace Aeris.ModelLab;

static class Program
{
    // One session across all invocations. Use the existing live-test ledger.
    static readonly Guid Series = new("5804bf44-ef35-4c93-b800-e8b1468ea475");

    static readonly Guid ComparisonSeries = new("88617503-da82-4c12-881b-30639d59b02f");

    static IWebProxy? Proxy()
    {
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS", "settings.json");
        using var settings = JsonDocument.Parse(File.ReadAllBytes(config));
        return settings.RootElement.GetProperty("Cloud").TryGetProperty("ProtectedProxy", out var value)
            ? ModelProxy.Read(value.GetString())?.Create() : null;
    }

    sealed class Preview(bool batch, InterfaceMode mode) : IModelClient
    {
        public Task<Reply> AskAsync(Query query, CancellationToken token)
        {
            JsonElement? reference = null;
            foreach (var model in Candidate.List)
            {
                using var doc = JsonDocument.Parse(Comparison.Encode(query, model));
                var request = doc.RootElement;
                reference ??= request.Clone();
                if (request.GetProperty("model").GetString() != model.Id ||
                    request.GetProperty("provider").GetProperty("allow_fallbacks").GetBoolean() ||
                    !JsonElement.DeepEquals(reference.Value.GetProperty("messages"), request.GetProperty("messages")) ||
                    !JsonElement.DeepEquals(reference.Value.GetProperty("response_format"), request.GetProperty("response_format")))
                    throw new InvalidDataException();
            }
            if (mode == InterfaceMode.Tree ? query.Image != null : query.Image is not { Length: > 1000 }) throw new InvalidDataException("missing pixels");
            var stop = new Move("stop", 0, 0, 0, 0, "", "");
            return Task.FromResult(new Reply(batch ? JsonSerializer.Serialize(new Plan([stop])) : JsonSerializer.Serialize(stop), null));
        }
    }

    static async Task<int> Main(string[] args)
    {
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args is ["--measure", "red" or "yellow", var path])
        {
            bool red = args[1] == "red";
            Console.WriteLine(File.Exists(path) ? Evaluation.MeasureDocument(path, red) : Evaluation.Measure(path, red));
            return 0;
        }
        if (args is ["--background", "--tree" or "--hybrid"])
            return await BackgroundCheck.Run(args[1] == "--tree" ? InterfaceMode.Tree : InterfaceMode.Hybrid);

        if (args is ["--check-stream"]) return await StreamCheck.Run();
        bool diagnostic = args is ["--speech-check", "--loop" or "--clean" or "--levels"];
        string diagnosticSource = diagnostic ? args[1] : "--loop";
        if (diagnostic) args = ["--live", "form"];
        bool conversation = args is ["--conversation", "--tree" or "--mixed" or "--pixels" or "--hybrid", _, _];
        if (conversation) args[0] = "--listen-local";
        bool fast = args is ["--fast" or "--fast-mic" or "--listen" or "--listen-local", "--pixels" or "--tree" or "--mixed" or "--hybrid", _, _];
        bool local = fast && args[0] == "--listen-local";
        bool human = local || fast && args[0] == "--listen";
        bool voice = human || fast && args[0] == "--fast-mic";
        if (fast) args = args[1..];
        Candidate? candidate = null;
        bool batch = args is ["--batch", _, _] or ["--preview-batch", _];
        string route = args.FirstOrDefault() ?? "";
        bool previewMode = args is ["--preview", _, _];
        string variant = previewMode ? args[1] : route;
        var mode = variant switch
        {
            "--tree" => InterfaceMode.Tree, "--mixed" => InterfaceMode.Mixed,
            "--hybrid" => InterfaceMode.Hybrid, _ => InterfaceMode.Pixels
        };
        bool experiment = variant is "--pixels" or "--tree" or "--mixed" or "--hybrid";
        if (experiment)
        {
            batch = true;
            if (previewMode) args = ["--preview", args[2]];
            else if (args.Length != 3) return 2;
        }
        Replay? replay = null;
        if (args is ["--replay", var source, var count] && int.TryParse(count, out int limit) && limit is >= 1 and <= 13)
        {
            try { replay = new Replay(source, limit); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or
                KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException)
            {
                Console.WriteLine("invalid replay source");
                return 2;
            }
            batch = replay.Batch;
            args = ["--replay", replay.TrialName];
        }
        if (args is ["--preview-batch", _]) args[0] = "--preview";
        if (args is ["--compare" or "--batch" or "--pixels" or "--tree" or "--mixed" or "--hybrid", var id, var taskName])
        {
            candidate = Candidate.List.SingleOrDefault(x => x.Name == id);
            if (candidate == null) return 2;
            args = ["--live", taskName];
        }
        if (candidate == null && experiment && !previewMode) return 2;
        var session = candidate == null && !diagnostic ? Series : ComparisonSeries;
        if (args is ["--replay", _] && replay == null) return 2;
        if (args is not ["--replay" or "--preview" or "--live" or "--mic", "paint" or "revision" or "form" or "delivery" or "layout" or "transfer" or "return" or "compound"])
            return 2;
        bool live = args[0] is "--live" or "--mic";
        var root = Path.GetFullPath("artifacts/night/windows/openrouter");
        if (live && !File.Exists(Path.Combine(root, "usage.sqlite"))) return 3;
        var job = Guid.NewGuid();
        var folder = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts/model-lab",
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{args[1]}-{job.ToString("N")[..6]}"))).FullName;
        Console.WriteLine(folder);
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var watch = new System.Threading.Timer(_ =>
        {
            if (Native.Down(Keys.Escape)) stop.Cancel();
        }, null, 0, 20);
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        using var fixtures = new Fixtures(folder, mode);
        // Both comparison phases share the same ledger, including earlier holds.
        // Before Haiku: $0.31092981 series, $0.356389993351 day. Add at most
        // $0.80 total, rounding down and leaving $0.001 for the first Luna cache write.
        var book = live ? new Spending(root) { Limits = candidate == null && !diagnostic
            ? new(Session: .08m, Day: .45m)
            // Extra $0.10 authorised only for the timed Terra comparison, including holds.
            // Follow-up voice series has a separate $0.03 extension for concurrent reservations.
            : conversation && candidate?.Name == "terra"
                ? new(Session: 1.139m, Day: 1.185m)
            : fast && !voice && candidate?.Name == "terra"
                ? new(Session: 1.209m, Day: 1.255m)
                : new(Session: 1.109m, Day: 1.155m) } : null;
        string verdict = "aborted", grade = "unknown";
        Comparison? comparison = null;
        string? failure = null;
        long? warmMs = null;
        SpeechTurn? speech = null;
        try
        {
            var proxy = live ? Proxy() : null;
            if (diagnostic)
            {
                if (diagnosticSource == "--levels")
                {
                    await SpeechTurn.CompareLevels(Fixtures.Order, book!, proxy, session, job, stop.Token);
                    verdict = "measured";
                    return 0;
                }
                speech = new SpeechTurn(Fixtures.Order, book!, proxy, session, job, stop.Token, diagnosticSource);
                await speech.Final;
                verdict = "transcribed";
                return 0;
            }
            using var provider = book == null || candidate != null ? null : new ProviderConnection(book, proxy);
            if (candidate != null) comparison = new Comparison(candidate, book!, proxy, folder);
            var warm = fast ? comparison!.Prepare(stop.Token) : null;
            Trial trial;
            try { trial = await fixtures.Open(args[1], stop.Token); }
            finally { if (warm != null) warmMs = await warm; }
            if (args[0] == "--mic")
                trial = trial with { Goal = await Microphone.Record(trial.Goal, book!, proxy, Series, job, stop.Token) };
            await trial.Windows[0].Focus(stop.Token);
            if (live || replay != null) fixtures.Started();
            if (human) trial = trial with { Goal = "", Correction = null };
            SpeechTurn BeginTurn() => speech = new SpeechTurn(trial.Goal, book!, proxy, session, job,
                stop.Token, local ? "--human-local" : human ? "--human" : "--loop");
            if (voice) BeginTurn();
            verdict = await trial.Run(comparison ?? (IModelClient?)provider ?? (IModelClient?)replay ?? new Preview(batch, mode), session, job, stop.Token, batch, mode, fast, speech, conversation ? BeginTurn : null);
            if (replay != null && verdict == "stop") verdict = "replayed";
            else if (!live && replay == null) verdict = "preview";
            grade = human ? "manual review" : live || replay != null ? fixtures.Grade() : "preview";
            if (human) Console.WriteLine(JsonSerializer.Serialize(new { observedResult = fixtures.CurrentState }));
            Console.WriteLine($"model={verdict} independent={grade}");
            if (replay != null) return verdict == "replayed" ? 0 : 1;
            return live && (verdict != "done" || !human && grade != "matched") ? 1 : 0;
        }
        catch (HttpRequestException ex) { Console.WriteLine(failure = $"HTTP {(int?)ex.StatusCode} {ex.HttpRequestError}"); return 4; }
        catch (Exception ex)
        {
            Console.WriteLine(failure = ex is InvalidOperationException or TimeoutException or InvalidDataException
                ? ex.Message : ex.GetType().Name);
            return 5;
        }
        finally
        {
            if (speech != null)
            {
                stop.Cancel();
                await speech.Final.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
            comparison?.Dispose();
            var fees = book?.Read(Period.Task, session, job);
            File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new
            {
                batch, candidate = candidate?.Name, model = candidate?.Id, failure,
                reported = comparison?.Reported, receipts = comparison?.Receipts,
                mode = diagnostic ? "diagnostic" + diagnosticSource : human ? (conversation ? "conversation" : "free") + route :
                    fast ? (voice ? "voice" : "fast") + route : route,
                warmMs, trial = args[1], verdict, grade,
                calls = fees?.Requests, speechCalls = fees?.Items.Where(x => x.Label == Inworld.Label).Sum(x => x.Calls),
                speechEstimate = fees?.Items.Where(x => x.Label == Inworld.Label).Sum(x => x.Estimated),
                usdEstimate = fees?.Estimate, usdHeld = fees?.Held
            }));
            if (book != null && fees != null)
            {
                var all = book.Read(Period.Session, session);
                Console.WriteLine($"calls={fees.Requests} usd={fees.Estimate} held={fees.Held} series={all.Estimate} held={all.Held}");
            }
        }
    }
}
