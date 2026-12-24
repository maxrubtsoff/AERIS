namespace Aeris.Core;

public enum ChoiceOrder { Direct, Minimum, Maximum }

// Compare a single, explicit quantity at the end of each label. Labels,
// units and signs come from the controls, never from a model calculation.
public sealed record ChoiceBounds
{
    readonly string? minimum, maximum;
    ChoiceBounds(string? minimum, string? maximum) => (this.minimum, this.maximum) = (minimum, maximum);

    public static ChoiceBounds? From(IEnumerable<string> labels)
    {
        string? unit = null;
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var label in labels)
        {
            if (MeasuredLabel.Parse(label) is not { Unit.Length: > 0 } measure) return null;
            unit ??= measure.Unit;
            if (unit != measure.Unit || !values.TryAdd(label, measure.Amount)) return null;
        }
        if (values.Count < 2) return null;
        string? Unique(decimal extreme) =>
            values.Where(pair => pair.Value == extreme).Take(2).ToArray() is [var pair] ? pair.Key : null;
        return new(Unique(values.Values.Min()), Unique(values.Values.Max()));
    }

    public string? Target(ChoiceOrder order) => order switch
    {
        ChoiceOrder.Minimum => minimum,
        ChoiceOrder.Maximum => maximum,
        _ => null
    };

    public string? Mark(string label) => label == minimum ? "minimum" : label == maximum ? "maximum" : null;
}
