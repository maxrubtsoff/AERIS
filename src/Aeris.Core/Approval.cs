using System.Text.RegularExpressions;

namespace Aeris.Core;

public enum Risk { Low, Significant, High }
public enum Effect { Observe, Highlight, Open, Filter, Select, Draft, Write, Replace, Message, Send, Post, Remove, Press, Drag, Media, Unknown, Arrange, Device, CopyFile }

public sealed record Consequence(Risk Risk, bool Confirm, bool Reversible, bool OthersAffected, string Explanation)
{
    public bool LowRiskEstimate => Risk == Risk.Low && !Confirm && Reversible && !OthersAffected;
}

public sealed record Operation(
    Surface Surface, Effect Effect, string Identity, string Version, string Target, string Payload,
    string Evidence, Consequence? Model = null, string? Exception = null)
{
    // Values verified by the local reader, never populated from a proposed plan.
    public string? Subject { get; init; }
    public string? Content { get; init; }
    public string Describe() => string.Join(" · ", new[] { Surface.App, Target, Payload }.Where(x => x.Length != 0));
}

public readonly record struct Decision(Risk Level, bool Clarify, string Reason)
{
    public bool RequiresConsent => Level != Risk.Low;
}

public static class RiskPolicy
{
    static readonly Regex destructive = new(
        @"удал|замен|перезапис|уничтож|сброс|очист|форматир|восстановить баз|загрузить баз|обновить баз|база данных|конфигурац|оплат|платеж|перевести средств|delete|overwrite|replac|\berase\b|drop database|purchase|payment|reset|\b(?:купить|pay|buy|checkout|remove)\b",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    static readonly Regex safeReset = new(
        @"\b(?:сброс\w*\s+(?:фильтр\w*|масштаб\w*|поиск\w*|выделен\w*)|очист\w*\s+(?:запис\w*|пол\w*|ввод\w*|поиск\w*|фильтр\w*|значен\w*)|reset\s+(?:filter|zoom|search|view)|clear\s+(?:entry|input|field|search|filter|value))\b",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    static readonly Regex external = new(
        @"отправ|отосла|провест|проведен|изменит\w*\s+(?:прав|доступ|парол|реквизит)|подтверд|сохран|опубликов|подписа|публикац|передат|разрешит|установит\w*\s+(?:программ|обновлен|приложен|пакет|драйвер|сертификат)|доступ|открыть счет|дверь|access|grant|unlock|submit|send|post|publish|share|install|save|allow|apply changes",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static string StripSafeClear(string text) => safeReset.Replace(text, "");
    static bool IsDestructive(string text) => destructive.IsMatch(StripSafeClear(text));
    static readonly Regex filter = new(@"\b(?:фильтр\w*|filter\w*)\b",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    static readonly Regex applyFilter = new(
        @"\b(?:(?:применить|применяет|включить|включает|установить|показать|изменяет) (?:локальный )?фильтр|фильтр локального списка|apply (?:a |the )?filter)\b",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    // A proposed low-risk click still needs local evidence of a reversible control.
    // These rules classify consequences across applications. They never choose a target.
    public static Effect Presentation(string label)
    {
        var words = Commands.Normalize(label);
        if (Regex.IsMatch(words, @"^(?:открыть|показать|просмотр|просмотреть|развернуть|свернуть|open|view|preview|expand|collapse)\b"))
            return Effect.Open;
        if (Regex.IsMatch(words, @"^(?:воспроизвести|пауза|play|pause|(?:следующ\w*|предыдущ\w*|next|previous) (?:трек|песня|композиция|track|song))$"))
            return Effect.Media;
        return Effect.Press;
    }

    public static Effect Button(string text, bool toggleOrImage)
    {
        var label = Commands.Normalize(text);
        if (toggleOrImage && label is "фильтр" or "filter") return Effect.Filter;
        if (label is "ок" or "ok" or "оk" or "oк" or "да" or "yes" or "" or "применить" or "принять" or
            "готово" or "продолжить" or "далее" or "выполнить" or "подтвердить" or "apply" or "continue" or "next" or
            "done" or "confirm" or "accept") return Effect.Unknown;
        return Scope.Sending(label) ? Effect.Send : Effect.Press;
    }

    // A provider cannot make a button into a link. Require a real web
    // destination from the local accessibility tree as well as an inert label.
    public static bool WebNavigation(string label, string help, string destination)
    {
        if (string.IsNullOrWhiteSpace(label) || label.Contains(Privacy.Hidden) || help.Contains(Privacy.Hidden) ||
            Button(label, false) != Effect.Press || MayChangeData(label + " " + help) ||
            !Uri.TryCreate(destination, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0) return false;
        return !MayChangeData(Uri.UnescapeDataString(address.PathAndQuery + address.Fragment));
    }

    public static Decision Review(Operation step)
    {
        if (step.Exception != null) return new(Risk.High, true, step.Exception);
        var meaning = Commands.Normalize($"{step.Target} {step.Evidence}");
        bool passive = step.Effect is Effect.Observe or Effect.Highlight;
        string evidence = Commands.Normalize(step.Evidence);
        bool knownFilter = step.Effect == Effect.Unknown && applyFilter.IsMatch(evidence);
        bool uncertain = !passive && (string.IsNullOrEmpty(step.Identity) || string.IsNullOrEmpty(step.Version)
            || step.Effect == Effect.Unknown && !knownFilter && !IsDestructive(evidence)
                && !external.IsMatch(evidence));
        bool lowModel = step.Model is { LowRiskEstimate: true };
        bool plainPress = step.Effect == Effect.Press && Button(step.Target.Split(" — ")[^1], false) == Effect.Press;
        var level = step.Effect switch
        {
            Effect.Replace or Effect.Remove or Effect.Post or Effect.Send or Effect.CopyFile => Risk.High,
            Effect.Message => Risk.Significant,
            Effect.Write or Effect.Drag => lowModel ? Risk.Low : Risk.Significant,
            Effect.Press => lowModel && plainPress ? Risk.Low : Risk.Significant,
            Effect.Unknown when !knownFilter => Risk.Significant,
            _ => Risk.Low
        };
        if (!passive)
        {
            if (IsDestructive(meaning)) level = Risk.High;
            else if (external.IsMatch(meaning)) level = Max(level, Risk.Significant);
            if (step.Effect == Effect.Filter && !filter.IsMatch(meaning)) level = Max(level, Risk.Significant);
        }
        if (step.Model is { } model)
        {
            level = Max(level, model.Risk);
            if (model.Confirm || !model.Reversible || model.OthersAffected) level = Max(level, Risk.Significant);
            if (!model.Reversible && model.OthersAffected) level = Risk.High;
        }
        return new(level, uncertain, uncertain ? AppLocale.T("Назначение элемента неизвестно.", "Control purpose is unknown.")
            : step.Effect is Effect.Message or Effect.Send ? AppLocale.T("Получатель сможет увидеть переданные данные.", "The recipient will be able to see the sent data.")
            : level == Risk.High ? AppLocale.T("Возможна потеря или замена данных.", "Data may be lost or overwritten.")
            : level == Risk.Significant ? AppLocale.T("У действия могут быть внешние последствия.", "This action may have external effects.")
            : AppLocale.T("Обратимый шаг.", "Reversible step."));
    }

    public static bool MayChangeData(string text)
    {
        string normalized = Commands.Normalize(text);
        return IsDestructive(normalized) || external.IsMatch(normalized);
    }

    static Risk Max(Risk a, Risk b) => a > b ? a : b;
}

public sealed record ConsentOptions(bool ByRisk = true, string Standard = "Подтверждаю", string Strict = "Разрешаю выполнить", bool NameForHigh = true)
{
    const string refusalRu = "отказываюсь";
    const string refusalEn = "decline";

    public static ConsentOptions Defaults(string language) =>
        language == AppLocale.English
            ? new(ByRisk: true, Standard: "Confirm", Strict: "Approve action", NameForHigh: true)
            : new();

    public bool IsDefaultPair =>
        (Standard == "Подтверждаю" && Strict == "Разрешаю выполнить") ||
        (Standard == "Confirm" && Strict == "Approve action");

    public static bool Declined(string body) => Commands.Normalize(body) is
        "нет" or "не надо" or "отказ" or refusalRu or "отклоняю" or "запрещаю" or "отмена" or "отмени" or "отменить"
        or "no" or "nope" or "cancel" or refusalEn or "reject" or "deny" or "abort" or "don t";

    public string VoiceHint(Risk level, string name, IReadOnlyDictionary<LocalCommand, string> commands)
    {
        bool Available(string text) => SpeechPolicy.Route(text, verified: true, final: true, active: true,
            muted: false, pending: true, name, commands).Intent == SpeechIntent.Consent;
        string yes = Phrase(level, name);
        string no = $"{name}, {(AppLocale.IsRussian ? refusalRu : refusalEn)}";
        string accept = Available(yes)
            ? AppLocale.T($"Согласие — «{yes}».", $"Approve — \"{yes}\".")
            : AppLocale.T("Для согласия нажмите «Подтвердить».", "Click \"Approve\" to confirm.");
        string decline = Available(no) && Commands.Addressed(name, no, out var body) && Declined(body)
            ? AppLocale.T($"Отказ — «{no}».", $"Decline — \"{no}\".")
            : AppLocale.T("Для отказа нажмите «Отказаться».", "Click \"Decline\" to cancel.");
        return accept + "\n" + decline;
    }

    public string Phrase(Risk level, string name) =>
        ByRisk && level == Risk.High ? (NameForHigh ? name + ", " : "") + Strict : Standard;

    public bool Matches(string line, bool enrolled, bool final, Risk level, string name)
    {
        var normalized = Commands.Normalize(line);
        return enrolled && final && normalized.Length > 0 &&
            !Regex.IsMatch(normalized, @"\b(не|нет|отказ|отмена|отменить|отмени|отказываюсь|отклоняю|запрещаю|no|nope|not|cancel|decline|reject|deny|abort|don)\b")
            && normalized == Commands.Normalize(Phrase(level, name));
    }
}

// A ticket is scoped to the current job and the exact operation snapshots shown to the person.
// Changed recipients, payloads, revisions or risk assessments must come back for review.
public sealed class Review
{
    readonly HashSet<Operation> remaining;
    readonly Lock sync = new();
    readonly Job owner;
    bool accepted;
    public Guid Id { get; private set; } = Guid.NewGuid();
    public IReadOnlyList<Operation> Items { get; }
    public IReadOnlyList<Operation> Exceptions { get; }
    public Risk Risk { get; }
    public bool Pending { get { lock (sync) return !accepted && !owner.Cancellation.IsCancellationRequested && remaining.Count > 0; } }

    Review(Job job, IEnumerable<Operation> items, Operation[] exceptions)
    {
        owner = job;
        var unique = items.Distinct().ToArray();
        remaining = new(unique);
        Items = Array.AsReadOnly(unique);
        Exceptions = Array.AsReadOnly(exceptions);
        Risk = unique.Max(item => RiskPolicy.Review(item).Level);
    }

    public static Review[] Groups(Job job, IEnumerable<Operation> operations)
    {
        var all = operations.Distinct().ToArray();
        var ambiguous = all.GroupBy(x => (x.Surface, x.Identity)).Where(g => g.Count() > 1)
            .SelectMany(g => g).ToHashSet();
        var exceptions = all.Where(item => RiskPolicy.Review(item).Clarify || ambiguous.Contains(item)).ToArray();
        return all.Except(exceptions)
            .GroupBy(step => (step.Surface, step.Effect, RiskPolicy.Review(step).Level, step.Model?.OthersAffected, step.Model?.Reversible,
                Individual: step.Effect is Effect.Post or Effect.Remove or Effect.Replace or Effect.Write ? "" : step.Identity))
            .Select(group => new Review(job, group, exceptions)).ToArray();
    }

    public bool Redisplay(Job job)
    {
        lock (sync)
        {
            if (owner != job || !Pending) return false;
            Id = Guid.NewGuid();
            return true;
        }
    }

    public bool Accept(Guid shownId, Job job)
    {
        lock (sync)
        {
            if (shownId != Id || job != owner || !Pending) return false;
            job.Reviewed = true;
            accepted = true;
            return true;
        }
    }

    public bool Consume(Job job, Operation live)
    {
        lock (sync) return accepted && job == owner && !job.Cancellation.IsCancellationRequested && remaining.Remove(live);
    }
}

public enum Outcome { Applied, AlreadyDone, Changed, Blocked, Unexpected, Unknown }
public sealed record StepResult(Operation Step, Outcome Outcome);

// Probe each object afresh, including after a handoff. Never run a second mutation to test whether the first succeeded.
public sealed class Batch(Control control, Boundaries boundaries)
{
    public async Task<IReadOnlyList<StepResult>> RunAsync(Job job, Review group,
        Func<Operation, CancellationToken, Task<(Operation Live, bool Done)>> read,
        Func<Operation, Permit, Task<Outcome>> perform, Action<Availability>? waiting = null,
        Func<Operation, bool>? relatedChanges = null, Action<Operation>? verified = null)
    {
        var results = new List<StepResult>();
        foreach (var original in group.Items)
        {
            if (job.Cancellation.IsCancellationRequested) break;
            try
            {
                while (true)
                {
                    var pass = await control.WaitAsync(job, waiting: waiting);
                    if (!boundaries.Allows(original.Surface))
                    {
                        results.Add(new(original, Outcome.Blocked));
                        break;
                    }
                    var before = await read(original, job.Cancellation);
                    if (!control.Valid(pass)) continue;
                    if (before.Live != original) { results.Add(new(original, Outcome.Changed)); break; }
                    if (before.Done) { results.Add(new(original, Outcome.AlreadyDone)); break; }
                    if (!boundaries.Allows(original.Surface) || !group.Consume(job, before.Live))
                    {
                        results.Add(new(original, Outcome.Blocked));
                        break;
                    }
                    var outcome = await perform(original, pass);
                    if (outcome is Outcome.Applied or Outcome.Unknown && !job.Cancellation.IsCancellationRequested
                        && boundaries.Allows(original.Surface))
                    {
                        outcome = Outcome.Unknown;
                        for (var poll = 0; ; poll++)
                        {
                            await control.WaitAsync(job, waiting: waiting);
                            if (!boundaries.Allows(original.Surface)) break;
                            var after = await read(original, job.Cancellation);
                            if (after.Done && after.Live.Identity == original.Identity && after.Live.Surface == original.Surface)
                            {
                                outcome = relatedChanges?.Invoke(original) == true ? Outcome.Unexpected : Outcome.Applied;
                                verified?.Invoke(original);
                                break;
                            }
                            // A UI provider can post the change to its message queue and return early.
                            if (poll >= 5 || after.Live != original || relatedChanges?.Invoke(original) == true) break;
                            await Task.Delay(20 << poll, job.Cancellation);
                        }
                    }
                    results.Add(new(original, outcome));
                    if (outcome is Outcome.Unexpected or Outcome.Unknown)
                    {
                        if (control.Valid(pass)) control.Pause();
                        return results;
                    }
                    break;
                }
            }
            catch (OperationCanceledException) when (job.Cancellation.IsCancellationRequested) { break; }
        }
        return results;
    }
}
