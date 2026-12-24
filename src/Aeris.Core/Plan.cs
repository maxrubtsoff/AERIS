using System.Text.Json;

namespace Aeris.Core;

// Providers propose data. They cannot select a transport, invoke an API, skip a
// check, define a new action, or provide a shell command for the executor.
public enum ActionKind
{
    Answer, Ask, Look, Layout, Arrow, Check, Point, Teach, Click, On, Off, Select, Write,
    Open, Search, Visit, Switch, Scroll, Find, Attachment, Transform, Windows, Window, Read, Device, Control, Gesture, Status, Mouse,
    Fragment, Revise, Programs, Clipboard, Language, Range, Tab, Files, Watch, Sources, Source, Calculate, Redisplay, Annotate,
    Tap, Highlight, Stroke, Drag, Wheel, Key, Type, Privacy, Monitor, Cost, Clock, Recall, Return, Document, Aside, Note
}

public enum StrokeMotion { Trace, Stretch }
public enum PathCoordinates { Screen, Uniform }
public enum WatchedState { Visible, Enabled, Selected, Checked, Unchecked }
public enum ClipboardOperation { Copy, Paste, Read }
public enum MouseOperation { Hover, Context, Double }
public enum PlanEvidence { Both, Controls, Image }
public enum PlanTopic { General, Windows, Fragment, Programs, Sources, Page }

public sealed record Step(ActionKind Action, string Target, string Value, string Expect, Consequence Impact, string FileName = "", bool Complete = false)
{
    public PlanEvidence Observation { get; init; }
    public TaskAccess Access { get; init; }
    public string Launch { get; init; } = "";
    public bool NewWindow { get; init; }
    public DirectRequest? Direct { get; init; }
    public EditRequest? Edit { get; init; }
    public AnnotationEdit? Annotation { get; init; }
    public ScreenPath? Path { get; init; }
    public StrokeMotion Motion { get; init; }
    public bool Independent { get; init; }
    public ChoiceOrder? Order { get; init; }
    public bool Compared => Order is ChoiceOrder.Minimum or ChoiceOrder.Maximum;
    public WatchedState? Watch { get; init; }
    public WindowChange? Window { get; init; }
    public Navigation? Navigation { get; init; }
    public FolderQuery? Files { get; init; }
    public string[]? SourceIds { get; init; }
    public Calculation? Calculation { get; init; }
    public TextMove? TextMove { get; init; }
    public InputLanguage? Language { get; init; }
    public ClipboardOperation? Clipboard { get; init; }
    public DeviceChange? Device { get; init; }
    public WidgetChange? Widget { get; init; }
    public Pointing? Gesture { get; init; }
    public MouseOperation? Mouse { get; init; }
    public SystemQuery? Query { get; init; }
    public bool Passive => Edit?.Kind == EditKind.Read || Action is ActionKind.Recall or ActionKind.Cost or ActionKind.Clock or ActionKind.Highlight or ActionKind.Annotate or ActionKind.Answer or ActionKind.Aside or ActionKind.Redisplay or ActionKind.Ask or ActionKind.Look or ActionKind.Note or ActionKind.Read or ActionKind.Layout or ActionKind.Windows
        or ActionKind.Sources or ActionKind.Source or ActionKind.Calculate or ActionKind.Watch or ActionKind.Check
        or ActionKind.Point or ActionKind.Teach or ActionKind.Status or ActionKind.Fragment or ActionKind.Programs ||
        Action == ActionKind.Files && Files is { Copies: false } ||
        Action == ActionKind.Language && Language is { Passive: true } ||
        Action == ActionKind.Clipboard && Clipboard == ClipboardOperation.Read ||
        Action == ActionKind.Device && Device?.Action == DeviceAction.Read ||
        Action == ActionKind.Gesture && Gesture?.Action == PointerAction.Identify;
}

public sealed partial record Plan(IReadOnlyList<Step> Steps)
{
    static string Read(JsonElement row, string name, int maximum, bool required)
    {
        if (!row.TryGetProperty(name, out var item) || item.ValueKind == JsonValueKind.Null)
        {
            if (!required) return "";
            throw new JsonException($"missing:{name}");
        }
        var text = item.GetString()?.Trim() ?? throw new JsonException($"bad-string:{name}");
        if (text.Length > maximum) throw new JsonException($"too-long:{name}");
        if (required && text.Length == 0) throw new JsonException($"empty:{name}");
        return Privacy.Clean(text);
    }

    static T Name<T>(JsonElement row, string key) where T : struct, Enum
    {
        // This is a closed protocol enum. Scrubbing it as free text turns
        // the "key" action into a redaction and makes navigation impossible.
        var name = row.GetProperty(key).GetString()?.Trim() ?? throw new JsonException($"missing-enum:{key}");
        return ParseEnum<T>(name, key);
    }

    static T ParseEnum<T>(string name, string key) where T : struct, Enum
    {
        if (name.Length is 0 or > 18) throw new JsonException($"bad-enum:{key}:{name}");
        if (!Enum.TryParse<T>(name, true, out var result) || !Enum.IsDefined(result)
            || !string.Equals(result.ToString(), name, StringComparison.OrdinalIgnoreCase))
            throw new JsonException($"bad-enum:{key}:{name}");
        return result;
    }

    public static Plan? Parse(string json, bool constrained = false, bool compact = false, bool unrestricted = false) =>
        Parse(json, out _, constrained, compact, unrestricted);

    public static Plan? Parse(string json, out string? error, bool constrained = false, bool compact = false, bool unrestricted = false)
    {
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 96_000) { error = "empty-or-oversize"; return null; }
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.EnumerateObject().Any(p => p.Name != "steps")) { error = "extra-root-property"; return null; }
            var result = new List<Step>();
            foreach (var item in root.GetProperty("steps").EnumerateArray())
            {
                if (result.Count > 0 && result[^1].Complete)
                {
                    if (unrestricted) break;
                    error = "step-after-complete";
                    return null;
                }
                var step = ParseStep(compact ? ExpandEffect(item) : item, constrained, compact, unrestricted);
                if (!unrestricted && step.Independent && (result.Count == 0 || result.Any(prior => prior.Action != ActionKind.Click ||
                    Commands.Normalize(prior.Target) == Commands.Normalize(step.Target)))) { error = "invalid-independent"; return null; }
                if (!unrestricted && !step.Passive && (step.Target.Contains(Privacy.Hidden) || step.Value.Contains(Privacy.Hidden))) { error = "hidden-in-action"; return null; }
                if (step.Query != null && result.Any(s => s.Query == step.Query)) { error = "duplicate-query"; return null; }
                result.Add(step);
            }
            if (!unrestricted && result.Count > 1 && result.Any(step => Standalone(step.Action) || step.Compared)) { error = "standalone-in-series"; return null; }
            if (result.Any(s => s.Query != null) && result.Any(s => s.Query == null))
            {
                if (!unrestricted) { error = "mixed-query"; return null; }
                bool firstQuery = result[0].Query != null;
                result = result.TakeWhile(s => (s.Query != null) == firstQuery).ToList();
            }
            if (result.Count == 0) { error = "empty-steps"; return null; }
            return new(result);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            error = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            return null;
        }
    }

    // In compact mode, a model can emit a valid reversible action series followed
    // by a trailing non-series/standalone step (e.g. [on, write, check] or [off, write, look]).
    // Keep only the maximal valid executable series prefix from complete JSON so a healthy
    // HTTP 200 reply never aborts as an interrupted stream after steps[0] already ran.
    public static Plan? ParseSeriesPrefix(string json, bool constrained = false, bool compact = false, bool unrestricted = false)
    {
        if (!compact || string.IsNullOrWhiteSpace(json) || json.Length > 96_000) return null;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Any(p => p.Name != "steps") ||
                !root.TryGetProperty("steps", out var stepsEl) || stepsEl.ValueKind != JsonValueKind.Array)
                return null;
            var result = new List<Step>();
            int total = 0;
            int maxSteps = unrestricted ? 8 : 4;
            foreach (var item in stepsEl.EnumerateArray())
            {
                total++;
                if (result.Count >= maxSteps) break;
                if (result.Count > 0 && result[^1].Complete) break;
                Step step;
                try { step = ParseStep(ExpandEffect(item), constrained, compact: true, unrestricted); }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
                {
                    if (result.Count == 0) return null;
                    break;
                }
                if (!unrestricted && (Standalone(step.Action) || step.Passive || step.Compared || step.Independent ||
                    !IsSeriesAction(step.Action) || step.Query != null ||
                    step.Target.Contains(Privacy.Hidden) || step.Value.Contains(Privacy.Hidden)))
                {
                    if (result.Count == 0) return null;
                    break;
                }
                if (unrestricted && (step.Passive || step.Action is ActionKind.Check or ActionKind.Look or ActionKind.Answer or ActionKind.Ask))
                {
                    if (result.Count == 0)
                    {
                        result.Add(step);
                        break;
                    }
                    break;
                }
                result.Add(step);
            }
            if (result.Count == 0) return null;
            if (result.Count < total && result[^1].Complete &&
                !(unrestricted && result.Count == 1 && result[0].Action is ActionKind.Answer or ActionKind.Ask or ActionKind.Check))
                result[^1] = result[^1] with { Complete = false };
            return new Plan(result);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    public static bool IsSeriesAction(ActionKind action, bool unrestricted = false) => unrestricted
        ? action is not (ActionKind.Read or ActionKind.Ask or ActionKind.Answer or ActionKind.Check or ActionKind.Look or ActionKind.Aside)
        : action is ActionKind.Click or ActionKind.On or ActionKind.Off
            or ActionKind.Select or ActionKind.Write or ActionKind.Tap or ActionKind.Stroke or ActionKind.Drag
            or ActionKind.Key or ActionKind.Type or ActionKind.Wheel;

    static Step ParseStep(JsonElement item, bool constrained, bool compact = false, bool unrestricted = false)
    {
        var action = Name<ActionKind>(item, "action");
        item = CheckFields(item, action, constrained, compact, unrestricted);
        bool targetRequired = !Targetless(action) && action is not (ActionKind.Answer or ActionKind.Look) &&
            !(unrestricted && action is ActionKind.Type or ActionKind.Tap or ActionKind.Drag or ActionKind.Highlight or ActionKind.Stroke
                or ActionKind.Check or ActionKind.Key or ActionKind.Open or ActionKind.Switch or ActionKind.Visit
                or ActionKind.Scroll or ActionKind.Find or ActionKind.Wheel or ActionKind.Document or ActionKind.Window);
        bool valueRequired = RequiresValue(action) &&
            !(unrestricted && action is ActionKind.Files or ActionKind.Clipboard or ActionKind.Wheel or ActionKind.Note
                or ActionKind.Answer or ActionKind.Ask);
        var target = action == ActionKind.Search ? SearchTarget(item, unrestricted)
            : unrestricted && action == ActionKind.Visit ? ReadRaw(item, "target", 2000, false)
            : Read(item, "target", 300, targetRequired);
        var value = action == ActionKind.Revise ? Replacement(item)
            : unrestricted && action is ActionKind.Type or ActionKind.Write ? ReadRaw(item, "value", 12_000, valueRequired)
            : Read(item, "value", 12_000, valueRequired);
        var expect = Read(item, "expect", 250, false);
        var file = Read(item, "fileName", 90, action == ActionKind.Attachment);
        bool complete = item.TryGetProperty("complete", out var done) && done.ValueKind == JsonValueKind.True;
        var risk = Name<Risk>(item, "risk");
        bool confirm = item.GetProperty("confirm").GetBoolean();
        bool reversible = item.GetProperty("reversible").GetBoolean();
        bool others = item.GetProperty("others").GetBoolean();
        bool reasonRequired = !unrestricted && !(compact && risk == Risk.Low && !confirm && reversible && !others);
        var consequences = new Consequence(risk, confirm, reversible, others,
            Read(item, "reason", 600, reasonRequired));

        if (unrestricted)
        {
            if (action == ActionKind.Type && target.Length == 0) target = "caret";
            else if (action is ActionKind.Tap or ActionKind.Drag or ActionKind.Highlight or ActionKind.Stroke && target.Length == 0) target = "auto";
            else if (action == ActionKind.Check && target.Length == 0) target = PlanTool.PreviousResult;
            else if (action is ActionKind.Key or ActionKind.Open or ActionKind.Switch or ActionKind.Visit or ActionKind.Scroll or ActionKind.Find
                && target.Length == 0 && value.Length > 0)
            {
                target = value;
                value = "";
            }
            else if (action == ActionKind.Clipboard && value.Length == 0 && target.Length > 0)
            {
                value = target;
                target = "";
            }
            else if (action == ActionKind.Wheel)
            {
                var tLow = target.ToLowerInvariant();
                var vLow = value.ToLowerInvariant();
                if (tLow is not ("up" or "down") && vLow is "up" or "down")
                    (target, value) = (vLow, target);
                else if (tLow is "up" or "down")
                    target = tLow;
                if (value.Length == 0) value = "500,500";
            }
            else if (action == ActionKind.Note)
            {
                if (value.Length == 0 && target.Length > 0) value = target;
                if (value.Length > 2000) value = value[..2000];
            }
            else if (action is ActionKind.Answer or ActionKind.Ask && value.Length == 0)
            {
                value = target.Length > 0 ? target : consequences.Explanation;
                if (value.Length == 0) throw new JsonException($"empty:value:{action}");
                target = "";
            }
            else if (action == ActionKind.Document && target.Length == 0 && value.Length > 0 &&
                Enum.TryParse<EditKind>(value, true, out _))
            {
                target = value;
                value = "";
            }
            if (action is ActionKind.Open or ActionKind.Switch or ActionKind.Visit or ActionKind.Key or ActionKind.Scroll or ActionKind.Find
                && target.Length == 0)
                throw new JsonException($"empty:target:{action}");
        }

        if (!unrestricted && !RequiresValue(action) && value.Length != 0 && action is not (ActionKind.Status or ActionKind.Recall or ActionKind.Document or ActionKind.Look))
            throw new JsonException($"unexpected-value:{action}");
        if (action == ActionKind.Look && value.Length != 0 && ScreenPath.ParseRegion(value) == null)
        {
            if (unrestricted) value = "";
            else throw new JsonException("invalid-look-region");
        }
        if (action == ActionKind.Note && (value.Length == 0 || (!unrestricted && (value.Length > 260 || Scope.ContainsPath(value))) || value.Contains(Privacy.Hidden)))
            throw new JsonException("invalid-note");
        if (expect.Length != 0 && !SupportsExpectation(action, target))
        {
            if (compact || unrestricted) expect = "";
            else throw new JsonException($"unexpected-expect:{action}");
        }
        if (complete && !CanComplete(action))
        {
            if (compact || unrestricted) complete = false;
            else throw new JsonException($"cannot-complete:{action}");
        }
        if (target.Length != 0 && Targetless(action))
        {
            if (unrestricted) target = "";
            else throw new JsonException($"unexpected-target:{action}");
        }

        var step = new Step(action, target, value, expect, consequences, file, complete);
        if (item.TryGetProperty("newWindow", out var separateWindow)) step = step with { NewWindow = separateWindow.GetBoolean() };
        if (action == ActionKind.Stroke && item.TryGetProperty("motion", out _))
            step = step with { Motion = Name<StrokeMotion>(item, "motion") };
        PathCoordinates? coordinates = action == ActionKind.Stroke && item.TryGetProperty("coordinates", out _)
            ? Name<PathCoordinates>(item, "coordinates") : null;
        if (item.TryGetProperty("order", out _))
            step = step with { Order = Name<ChoiceOrder>(item, "order") };
        if (item.TryGetProperty("independent", out var separate) && separate.GetBoolean())
        {
            if (consequences is not { Risk: Risk.Low, Reversible: true, OthersAffected: false } ||
                Scope.Sending(target) || RiskPolicy.MayChangeData(target)) throw new JsonException("invalid-independent");
            step = step with { Independent = true, Impact = consequences with { Confirm = true } };
        }
        return action switch
        {
            ActionKind.Read => ReadAccess(item, step),
            ActionKind.Document => step with { Edit = DocumentEdit(item, step, unrestricted) },
            ActionKind.Tap or ActionKind.Highlight or ActionKind.Stroke or ActionKind.Drag or ActionKind.Wheel =>
                step with
                {
                    Path = ScreenPath.Parse(action,
                        compact && action == ActionKind.Stroke && !(target.Length == 7 && target[0] == '#' && target.Skip(1).All(char.IsAsciiHexDigit))
                            ? "auto" : target,
                        value, coordinates, lenient: unrestricted) ?? throw new JsonException($"invalid-path:{action}")
                },
            ActionKind.Key when KeyChord.Parse(target, unrestricted) == null || !unrestricted && (consequences.Risk == Risk.High || consequences.OthersAffected) => throw new JsonException($"invalid-key:{target}"),
            ActionKind.Type when (!unrestricted && (target != "caret" || value.Length > 500 || value.Any(char.IsControl) || Scope.ContainsPath(value))) ||
                (unrestricted && (value.Length > 4000 || value.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))) => throw new JsonException("invalid-type"),
            ActionKind.Annotate => step with { Annotation = ParseAnnotation(item, step) },
            ActionKind.Window => step with { Target = unrestricted && step.Target.Length == 0 ? "active" : step.Target, Window = ParseWindow(item, step, unrestricted) },
            ActionKind.Files => step with { Files = ParseFiles(item, step, unrestricted) },
            ActionKind.Tab when !TabPosition.Valid(target) => throw new JsonException($"invalid-tab:{target}"),
            ActionKind.Source => step with { SourceIds = ParseSourceIds(item) },
            ActionKind.Calculate => step with { Calculation = Name<Calculation>(item, "value") },
            ActionKind.Range => step with { TextMove = ParseRange(item) },
            ActionKind.Language => step with { Language = InputLanguage.Parse(target) ?? throw new JsonException($"invalid-language:{target}") },
            ActionKind.Clipboard => step with { Clipboard = ParseEnum<ClipboardOperation>(step.Value, "value") },
            ActionKind.Device => step with { Device = ParseDevice(item, step) },
            ActionKind.Control => step with { Widget = ParseWidget(item, step) },
            ActionKind.Gesture => step with { Gesture = ParseGesture(item, step) },
            ActionKind.Mouse => ParseMouseStep(step, unrestricted),
            ActionKind.Status => ParseQuery(item, step),
            ActionKind.Watch when target.Any(char.IsControl) || !target.Any(char.IsLetterOrDigit) ||
                target.Contains(Privacy.Hidden) || Privacy.SensitiveField(target) => throw new JsonException("invalid-watch"),
            ActionKind.Watch => step with { Watch = Name<WatchedState>(item, "value") },
            ActionKind.Scroll or ActionKind.Find => step with
            {
                Navigation = Navigation.Parse(action, target, Read(item, "reference", 300, false), unrestricted) ?? throw new JsonException($"invalid-nav:{action}:{target}")
            },
            ActionKind.Transform when FileSelection.Parse(value) == null || !Scope.RegistrationName(target) => throw new JsonException("invalid-transform"),
            ActionKind.Attachment when !Scope.SafeFileName(file) || value.Contains('\0') => throw new JsonException("invalid-attachment"),
            ActionKind.Arrow when PageKeys.Parse(target) == null || value is not ("once" or "series") ||
                value == "series" && (complete || expect.Length != 0) => throw new JsonException("invalid-arrow"),
            ActionKind.Revise when target != "fragment" => throw new JsonException("invalid-revise"),
            ActionKind.Visit when target != "requested" && !(unrestricted && Uri.TryCreate(target.Contains("://") ? target : "https://" + target, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") => throw new JsonException($"invalid-visit:{target}"),
            _ => step
        };
    }

    static Step ReadAccess(JsonElement item, Step step)
    {
        string subject = Read(item, "subject", 300, false), content = Read(item, "content", 3000, false);
        var grants = AccessPlan.Parse(step.Target);
        if (grants == TaskAccess.None) throw new JsonException();
        var launch = Read(item, "launch", 41, false);
        if (step.NewWindow && launch.Length == 0) throw new JsonException();
        if (step.Complete && (launch.Length == 0 || step.Target != "act")) throw new JsonException();
        if (launch.Length > 0 && (!grants.HasFlag(TaskAccess.Control) || !Scope.RegistrationName(launch) ||
            !step.Impact.LowRiskEstimate)) throw new JsonException();
        step = step with { Access = grants, Launch = launch, Observation = item.TryGetProperty("observation", out _)
            ? Name<PlanEvidence>(item, "observation") : PlanEvidence.Both };
        if (step.Target is "send" or "remove" or "pay")
        {
            if (launch.Length > 0 || subject.Length == 0 || (step.Target == "remove") != (content.Length == 0)) throw new JsonException();
            return step with { Direct = new(step.Target, subject, content) };
        }
        if (subject.Length != 0 || content.Length != 0)
            throw new JsonException();
        return step;
    }

    static EditRequest DocumentEdit(JsonElement row, Step step, bool unrestricted = false)
    {
        var kind = ParseEnum<EditKind>(step.Target, "target");
        var field = Read(row, "reference", 200, false);
        var index = OptionalNumber(row, "amount") ?? 0;
        var val = unrestricted && kind is EditKind.Read or EditKind.Restore ? "" : step.Value;
        if ((kind == EditKind.Paragraph) != (index > 0) || index < 0 ||
            kind is not (EditKind.Read or EditKind.Write) && field.Length > 0 ||
            kind == EditKind.Write && (field.Length == 0 || !unrestricted && Scope.FileField(field)) ||
            kind is EditKind.Read or EditKind.Restore && val.Length != 0 ||
            kind is EditKind.Write or EditKind.Append or EditKind.Paragraph && val.Length == 0 ||
            !unrestricted && Scope.ContainsPath(val) || field.Contains(Privacy.Hidden))
            throw new JsonException($"invalid-document:{kind}");
        return new(kind, field, val, Index: index);
    }

    // Whitespace at each end is part of the edit, unlike a tool name or label.
    static string Replacement(JsonElement item)
    {
        var text = item.GetProperty("value").GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > TextFragment.MaxContent || Privacy.Clean(text) != text)
            throw new JsonException("invalid-replacement");
        return text.ReplaceLineEndings("\n");
    }

    static Step ParseMouseStep(Step step, bool unrestricted)
    {
        var action = ParseEnum<MouseOperation>(step.Value, "value");
        if (step.Target.Any(char.IsControl) || (!unrestricted && !step.Target.Any(char.IsLetterOrDigit)))
            throw new JsonException("invalid-mouse-target");
        var expect = step.Expect;
        if (expect.Length > 0 && action != MouseOperation.Double)
        {
            if (unrestricted) expect = "";
            else throw new JsonException("invalid-mouse-expect");
        }
        return step with { Mouse = action, Expect = expect };
    }

    static string[] ParseSourceIds(JsonElement item)
    {
        var ids = item.GetProperty("ids").EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
        if (ids.Length < 2 || !ids.All(PlanTool.SourceId) || ids.Distinct().Count() != ids.Length)
            throw new JsonException();
        return ids;
    }

    static Step ParseQuery(JsonElement item, Step step)
    {
        if (step.Value.Any(c => !char.IsAsciiLetter(c))) throw new JsonException();
        var query = new SystemQuery(Name<SystemMetric>(item, "target"), step.Value.ToUpperInvariant());
        if (!query.Valid) throw new JsonException();
        return step with { Query = query, Value = query.Drive };
    }

    static bool Targetless(ActionKind action) => action is ActionKind.Aside or ActionKind.Redisplay or ActionKind.Ask or ActionKind.Note or ActionKind.Layout or ActionKind.Windows
        or ActionKind.Clock or ActionKind.Fragment or ActionKind.Programs or ActionKind.Clipboard or ActionKind.Sources or ActionKind.Source
        or ActionKind.Calculate;

    static bool RequiresValue(ActionKind action) => action is ActionKind.Aside or ActionKind.Privacy or ActionKind.Annotate or ActionKind.Ask or ActionKind.Answer or ActionKind.Note or ActionKind.Write
        or ActionKind.Tap or ActionKind.Highlight or ActionKind.Stroke or ActionKind.Drag or ActionKind.Wheel or ActionKind.Type
        or ActionKind.Search or ActionKind.Attachment or ActionKind.Transform or ActionKind.Arrow or ActionKind.Revise
        or ActionKind.Window or ActionKind.Device or ActionKind.Control or ActionKind.Gesture or ActionKind.Mouse
        or ActionKind.Clipboard or ActionKind.Range or ActionKind.Files or ActionKind.Watch or ActionKind.Calculate;

    static bool SupportsExpectation(ActionKind action, string target) =>
        action is ActionKind.Click or ActionKind.On or ActionKind.Off or ActionKind.Select or ActionKind.Write
            or ActionKind.Tap or ActionKind.Drag or ActionKind.Key or ActionKind.Wheel or ActionKind.Type
            or ActionKind.Arrow or ActionKind.Find or ActionKind.Scroll or ActionKind.Attachment or ActionKind.Mouse ||
        action == ActionKind.Answer && target.Length != 0;

    static bool Standalone(ActionKind action) => action is ActionKind.Aside or ActionKind.Privacy or ActionKind.Document or ActionKind.Cost or ActionKind.Clock or ActionKind.Recall or ActionKind.Return or ActionKind.Monitor or ActionKind.Annotate or ActionKind.Redisplay or ActionKind.Ask or ActionKind.Answer or ActionKind.Look or ActionKind.Note
        or ActionKind.Highlight
        or ActionKind.Transform or ActionKind.Layout or ActionKind.Fragment or ActionKind.Revise or ActionKind.Programs
        or ActionKind.Arrow or ActionKind.Visit or ActionKind.Window or ActionKind.Windows or ActionKind.Read or ActionKind.Device
        or ActionKind.Control or ActionKind.Gesture or ActionKind.Mouse or ActionKind.Clipboard or ActionKind.Language
        or ActionKind.Range or ActionKind.Tab or ActionKind.Files or ActionKind.Watch or ActionKind.Sources or ActionKind.Source
        or ActionKind.Calculate;

    static bool WindowId(string id) => id.Length is >= 2 and <= 5 && id[0] == 'w' && id[1] != '0' && id.Skip(1).All(char.IsAsciiDigit);

    static int? OptionalNumber(JsonElement row, string key)
    {
        if (!row.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null) return null;
        return item.TryGetInt32(out int number) ? number : throw new JsonException($"bad-int:{key}");
    }

    static WindowChange ParseWindow(JsonElement row, Step step, bool unrestricted = false)
    {
        var target = unrestricted && step.Target.Length == 0 ? "active" : step.Target;
        if (target != "active" && !WindowId(target)) throw new JsonException($"invalid-window-target:{target}");
        var reference = Read(row, "reference", 5, false);
        if (reference != "" && (!WindowId(reference) || reference == target)) throw new JsonException($"invalid-window-ref:{reference}");
        var change = new WindowChange(Name<Placement>(row, "value"), OptionalNumber(row, "pixels"),
            reference == "" ? null : reference, OptionalNumber(row, "percent"));
        return change.Valid ? change : throw new JsonException($"invalid-window:{change.Kind}");
    }

    static FolderQuery ParseFiles(JsonElement row, Step step, bool unrestricted = false)
    {
        string? Optional(string key)
        {
            if (!row.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null) return null;
            var s = item.GetString() ?? throw new JsonException($"bad-string:{key}");
            return unrestricted && s.Length == 0 ? null : s;
        }
        if (!unrestricted && !step.Complete) throw new JsonException("files-incomplete");
        var choice = unrestricted && string.IsNullOrWhiteSpace(step.Value)
            ? FileChoice.List : Name<FileChoice>(row, "value");
        var query = new FolderQuery(step.Target, choice, Optional("extension"),
            Optional("reference"), Optional("destination"));
        return query.Valid ? query : throw new JsonException($"invalid-files:{step.Target}:{choice}");
    }

    static TextMove ParseRange(JsonElement row)
    {
        string? quote = null;
        if (row.TryGetProperty("reference", out var item) && item.ValueKind != JsonValueKind.Null)
        {
            var s = item.GetString() ?? throw new JsonException("bad-string:reference");
            if (s.Length > 0) quote = s;
        }
        var move = new TextMove(Name<TextPart>(row, "target"), Name<TextPosition>(row, "value"),
            OptionalNumber(row, "amount"), quote);
        return move.Valid ? move : throw new JsonException($"invalid-range:{move.Part}:{move.Position}");
    }

    static DeviceChange ParseDevice(JsonElement row, Step step)
    {
        if (step.Target.Length > 60 || !step.Target.All(c => char.IsAsciiLetterOrDigit(c) || c == '.'))
            throw new JsonException($"invalid-device-target:{step.Target}");
        var change = new DeviceChange(Name<DeviceAction>(row, "value"), OptionalNumber(row, "amount"));
        return change.Valid ? change : throw new JsonException($"invalid-device:{change.Action}");
    }

    static WidgetChange ParseWidget(JsonElement row, Step step)
    {
        if (step.Target.Any(char.IsControl)) throw new JsonException("invalid-widget-target");
        double? amount = null;
        if (row.TryGetProperty("amount", out var item) && item.ValueKind != JsonValueKind.Null)
            amount = item.TryGetDouble(out var value) ? value : throw new JsonException("bad-number:amount");
        var change = new WidgetChange(Name<WidgetAction>(row, "value"), amount);
        return change.Valid ? change : throw new JsonException($"invalid-widget:{change.Action}");
    }

    static Pointing ParseGesture(JsonElement row, Step step)
    {
        var action = Name<PointerAction>(row, "value");
        var reference = row.TryGetProperty("reference", out _) ? Read(row, "reference", 80, true) : null;
        var gesture = new Pointing(action, step.Target, reference);
        return gesture.Valid ? gesture : throw new JsonException($"invalid-gesture:{action}");
    }

    static string ReadRaw(JsonElement row, string key, int maximum, bool required)
    {
        if (!row.TryGetProperty(key, out var item) || item.ValueKind == JsonValueKind.Null)
            return required ? throw new JsonException($"missing:{key}") : "";
        var text = item.GetString() ?? throw new JsonException($"bad-string:{key}");
        if (text.Length > maximum) throw new JsonException($"too-long:{key}");
        if (required && text.Length == 0) throw new JsonException($"empty:{key}");
        return text;
    }

    // URL queries normally disappear at the privacy boundary. The single literal
    // placeholder here is the only permitted exception, never a concrete value.
    static string SearchTarget(JsonElement item, bool unrestricted = false)
    {
        var target = item.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String
            ? t.GetString()?.Trim() ?? "" : "";
        if (unrestricted && target.Length == 0) return "browser";
        if (target is "browser" or "images") return target;
        if (WebSearch.ValidTemplate(target)) return target;
        if (unrestricted && target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && target.Length <= 500)
            return target;
        throw new JsonException($"invalid-search-target:{target}");
    }
}
