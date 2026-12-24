namespace Aeris.Core;

// One action per observed state, with a second guard for a recurring state cycle.
// A verified change or independent new target can extend the task without a step limit.
public sealed class ProgressChecks
{
    readonly HashSet<(string, ActionKind, string, string)> attempts = [];
    readonly HashSet<(ActionKind, string, string)> unverified = [];
    readonly HashSet<string> uncertainControls = [];
    readonly HashSet<ActionKind> failed = [];

    static bool UsesControl(ActionKind action) => action is ActionKind.Click or ActionKind.Select
        or ActionKind.On or ActionKind.Off or ActionKind.Write or ActionKind.Mouse or ActionKind.Control;

    public bool Pending(Step step) => Pending(Key(step));

    bool Pending((ActionKind Action, string Target, string Value) key) => UsesControl(key.Action)
        ? uncertainControls.Contains(key.Target)
        : unverified.Contains(key);

    // Never advertise a control the same guard will reject. A check of a
    // pending result remains available, even when another press is blocked.
    public bool CanOffer(ControlChoice choice, string state)
    {
        if (choice.Action == ActionKind.Check) return true;
        var target = Commands.Normalize(choice.Target);
        var value = choice.Value?.ToString().ToLowerInvariant() ?? "";
        return !uncertainControls.Contains(target) && !attempts.Contains((state, choice.Action, target, value));
    }

    public bool TryStart(Step step, string state)
    {
        var key = Key(step);
        return !Pending(key) && attempts.Add((state, key.Action, key.Target, key.Value));
    }

    // Valid only for an executor result guaranteeing that no packet was sent.
    public void NotStarted(Step step, string state)
    {
        var key = Key(step);
        attempts.Remove((state, key.Action, key.Target, key.Value));
    }

    public void Uncertain(Step step)
    {
        var key = Key(step);
        if (UsesControl(step.Action)) uncertainControls.Add(key.Target);
        else unverified.Add(key);
    }

    // A changing clock or a different guessed name is not progress. The
    // planner can change methods until one fails twice without progress.
    public bool TryRecover(Step step) => failed.Add(step.Action);
    public void Advanced() => failed.Clear();

    static (ActionKind Action, string Target, string Value) Key(Step step)
    {
        // Operation names are case-insensitive in the protocol. Preserve the
        // spelling of actual content such as text to insert or a search query.
        if (step.Navigation is { } navigation)
            return (step.Action, Commands.Normalize(step.Target), Commands.Normalize(navigation.Reference ?? ""));
        if (step.TextMove is { } move)
            return (step.Action, move.Part.ToString(), $"{move.Position}/{move.Number}/{move.Quote?.ToUpperInvariant()}");
        string value = step.Action switch
        {
            ActionKind.Arrow => "",
            ActionKind.Window or ActionKind.Control or ActionKind.Device or ActionKind.Gesture or ActionKind.Mouse
                or ActionKind.Clipboard
                => step.Value.ToLowerInvariant(),
            _ => step.Value
        };
        return (step.Action, Commands.Normalize(step.Target), value);
    }
}
