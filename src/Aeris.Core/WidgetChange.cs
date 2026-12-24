namespace Aeris.Core;

// Values use the units exposed by a Windows RangeValue provider. Percent is
// the only operation relative to the whole track. Increase and decrease are in units.
public enum WidgetAction { Focus, Expand, Collapse, Set, Percent, Increase, Decrease }

public readonly record struct Slider(double Minimum, double Maximum, double Current, double? Tick)
{
    public bool Valid => double.IsFinite(Minimum) && double.IsFinite(Maximum) && Maximum > Minimum &&
        Current >= Minimum && Current <= Maximum;
}

public sealed record WidgetChange(WidgetAction Action, double? Amount = null)
{
    public bool Numeric => Action is WidgetAction.Set or WidgetAction.Percent or WidgetAction.Increase or WidgetAction.Decrease;

    public bool Valid => (Amount == null || double.IsFinite(Amount.Value)) && Action switch
    {
        WidgetAction.Expand or WidgetAction.Collapse or WidgetAction.Focus => Amount == null,
        WidgetAction.Percent => Amount is >= 0 and <= 100,
        WidgetAction.Set => Amount != null,
        WidgetAction.Increase or WidgetAction.Decrease => Amount is null or > 0,
        _ => false
    };

    // Never clamp or round an invalid value to an endpoint. After a step
    // we check what the control reports, including any snapping to ticks.
    public double? Resolve(Slider scale)
    {
        if (!Valid || !Numeric || !scale.Valid) return null;
        double? delta = Amount ?? (scale.Tick is > 0 ? scale.Tick : null);
        var target = Action switch
        {
            WidgetAction.Set => Amount,
            WidgetAction.Percent when Amount == 100 => scale.Maximum,
            WidgetAction.Percent when Amount == 0 => scale.Minimum,
            WidgetAction.Percent => scale.Minimum + (scale.Maximum - scale.Minimum) * (Amount / 100),
            WidgetAction.Increase => scale.Current + delta,
            WidgetAction.Decrease => scale.Current - delta,
            _ => null
        };
        return target >= scale.Minimum && target <= scale.Maximum ? target : null;
    }
}
