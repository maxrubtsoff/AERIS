using Aeris.Core;

namespace Aeris;

internal enum StepStatus
{
    Blocked, Applied, AlreadySatisfied, NeedsVerification, NoEffect, Cancelled, Unknown, MissingTarget, NotStarted, Answer, Question, Calculated
}

// The executor decides whether work may continue. Changing a user-facing
// message or quoting an application's text must have no effect on that decision.
internal sealed record Report(string Text, bool Speak = false)
{
    public StepStatus Status { get; private init; }
    public string? Observed { get; private init; }
    internal nint Anchor { get; init; }
    internal Windows.AppWindow? Destination { get; init; }
    internal string? SelectionGroup { get; init; }
    // A one-turn readback of an observed state. Kept in the current job only.
    internal Func<CancellationToken, Task<bool>>? Recheck { get; init; }
    public bool Verified => Status is StepStatus.Applied or StepStatus.AlreadySatisfied;
    public bool CanReplan => Status is StepStatus.MissingTarget or StepStatus.NotStarted;
    internal bool EditedOverlay { get; init; }
    internal bool Highlighted { get; init; }
    internal bool LocalOnly { get; init; }
    internal bool FromModel => Status is StepStatus.Answer or StepStatus.Question;
    internal int CheckedSteps { get; init; }
    internal bool ChangePossible { get; init; }
    internal string? ReadingScope { get; init; }
    // Local reference details stay out of speech and conversation history.
    internal string? Legend { get; init; }
    internal string DisplayText => Legend == null ? Text : Text + "\n\n" + Legend;

    string AnswerHeading => ReadingScope == null
        ? AppLocale.T("Ответ модели", "Model reply")
        : AppLocale.T($"Ответ модели · {ReadingScope}", $"Model reply · {ReadingScope}");

    // The local heading cannot be set by a provider or by a label in a window.
    internal string Heading => Status switch
    {
        StepStatus.Question => AppLocale.T("Уточнение модели", "Clarification"),
        StepStatus.Calculated => AppLocale.T($"Расчёт AERIS · {ReadingScope}", $"AERIS calculation · {ReadingScope}"),
        StepStatus.Answer when CheckedSteps > 0 => AppLocale.T(
            $"{AnswerHeading} · проверено шагов — {CheckedSteps}",
            $"{AnswerHeading} · verified steps: {CheckedSteps}"),
        StepStatus.Answer when ChangePossible => AnswerHeading + AppLocale.T(" · нет подтверждённых действий", " · no confirmed actions"),
        StepStatus.Answer => AnswerHeading,
        _ => ""
    };

    internal string Spoken => Status switch
    {
        StepStatus.Answer when ChangePossible && CheckedSteps == 0 =>
            AppLocale.T("Выполнение не подтверждено. ", "Execution not confirmed. ") + AnswerHeading + ". " + Text,
        StepStatus.Answer => AnswerHeading + ". " + Text,
        StepStatus.Question when Text.IndexOf('?') is var end && end > 0 &&
            Text.LastIndexOf('?') == end => Text[..(end + 1)],
        _ => Text
    };

    internal static Report Calculated(string text) => new(text, true) { Status = StepStatus.Calculated };

    public static Report Narrate(Step step) => new(step.Value, true)
    {
        Status = step.Action switch
        {
            ActionKind.Answer => StepStatus.Answer,
            ActionKind.Ask => StepStatus.Question,
            _ => throw new ArgumentOutOfRangeException(nameof(step))
        }
    };

    // Use these only when the executor knows that it has not sent any input.
    public static Report Missing(string label) => new(AppLocale.T($"Не вижу цели «{label}».", $"Target \"{label}\" not found."))
        { Status = StepStatus.MissingTarget };
    public static Report NotStarted(string reason) => new(reason) { Status = StepStatus.NotStarted };

    public static Report Confirmed(string text, string? observed = null) =>
        new(text) { Status = StepStatus.Applied, Observed = observed };

    public static Report Already(string text) => new(text) { Status = StepStatus.AlreadySatisfied };
    public static Report Changed(string text) => new(text) { Status = StepStatus.NeedsVerification };
    public static Report NoEffect(string text) => new(text) { Status = StepStatus.NoEffect };

    public static Report Cancelled => new(AppLocale.T("Действие отменено.", "Action cancelled.")) { Status = StepStatus.Cancelled };
    public static Report Unknown => new(AppLocale.T(
        "Не удалось проверить результат. Повторять действие не буду.",
        "Could not verify the result. Will not retry."), true) { Status = StepStatus.Unknown };
}
