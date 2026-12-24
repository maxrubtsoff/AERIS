namespace Aeris.Core;

public enum DeviceAction { Read, Set, Increase, Decrease, Enable, Disable }
public enum DeviceType { Output, Input, Radio }

public sealed record DeviceChange(DeviceAction Action, int? Amount = null)
{
    public bool Valid => Action switch
    {
        DeviceAction.Set => Amount is >= 0 and <= 100,
        DeviceAction.Increase or DeviceAction.Decrease => Amount is null or (> 0 and <= 100),
        DeviceAction.Read or DeviceAction.Enable or DeviceAction.Disable => Amount == null,
        _ => false
    };

    // Integer percentage points. Level and mute are independent controls.
    // A relative request is evaluated exactly once, against a pinned device.
    public DeviceState? Apply(DeviceState before)
    {
        if (!Valid || !before.Valid) return null;
        return Action switch
        {
            DeviceAction.Read => before,
            DeviceAction.Enable => before with { Enabled = true },
            DeviceAction.Disable => before with { Enabled = false },
            _ when before.Level == null => null,
            DeviceAction.Set => before with { Level = Amount },
            DeviceAction.Increase => before with { Level = Math.Min(100, before.Level.Value + (Amount ?? 5)) },
            DeviceAction.Decrease => before with { Level = Math.Max(0, before.Level.Value - (Amount ?? 5)) },
            _ => null
        };
    }
}

// Identity is the local OS identifier. It is never included in the prompt,
// audit text or assistant's response. Key is a stable class of controls.
public sealed record DeviceState(DeviceType Type, string Key, string Identity, bool Enabled, int? Level = null)
{
    public bool Valid => Key.Length != 0 && Identity.Length != 0 && Type switch
    {
        DeviceType.Radio => Level == null,
        DeviceType.Input or DeviceType.Output => Level is >= 0 and <= 100,
        _ => false
    };

    public bool SameDevice(DeviceState other) =>
        Type == other.Type && Key == other.Key && Identity == other.Identity;

    public bool OneChange(DeviceState other) => Valid && other.Valid && SameDevice(other) &&
        (Enabled != other.Enabled ^ Level != other.Level);

    public Risk RiskOf(DeviceState next)
    {
        if (!OneChange(next)) throw new ArgumentException("Expected one change to the original device.");
        if (Type is DeviceType.Radio or DeviceType.Input) return Risk.High;
        bool louder = next.Enabled && (!Enabled || next.Level > Level);
        if (louder && next.Level >= 75) return Risk.High;
        if (next.Level > Level + 10 || next.Level < Level - 25 || louder && !Enabled) return Risk.Significant;
        return Risk.Low;
    }
}
