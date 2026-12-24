using System.Globalization;

namespace Aeris.Core;

public enum Calculation { Minimum, Maximum, Sum, Mean, Spread }

// The model selects the operation. Only the observed records can supply
// the operands, the display name and the unit. Do not mix fields or infer
// a missing measurement from nearby text.
public sealed class SourceMeasures
{
    readonly record struct Entry(string Id, string? Title, MeasuredLabel Field);
    readonly Entry[] entries;

    SourceMeasures(Entry[] entries) => this.entries = entries;

    public static SourceMeasures? Read(IEnumerable<SourceNote> sources)
    {
        var items = new List<Entry>();
        var ids = new HashSet<string>();
        foreach (var source in sources)
        {
            if (string.IsNullOrEmpty(source.Id) || !PlanTool.SourceId(source.Id) || !ids.Add(source.Id) ||
                string.IsNullOrWhiteSpace(source.Text) || source.Text.Contains(Privacy.Hidden)) return null;
            var lines = source.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var numeric = lines.Where(s => s.Any(char.IsDigit)).ToArray();
            if (numeric is not [var line] || MeasuredLabel.Parse(line) is not { } field ||
                field.Name.Any(char.IsDigit) || !field.Name.Any(char.IsLetter) && field.Unit.Length == 0) return null;
            if (items.Count > 0 && (field.Unit != items[0].Field.Unit || field.Name != items[0].Field.Name)) return null;
            string? title = lines.Length == 2 ? lines.Single(s => s != line) : null;
            if (title is { Length: > 100 } || title?.Any(char.IsControl) == true) title = null;
            items.Add(new(source.Id, title, field));
        }
        return items.Count < 2 ? null : new([.. items]);
    }

    public string Describe(Calculation operation)
    {
        var amounts = entries.Select(e => e.Field.Amount).ToArray();
        (string description, decimal result) = operation switch
        {
            Calculation.Minimum => ("Минимум", amounts.Min()),
            Calculation.Maximum => ("Максимум", amounts.Max()),
            Calculation.Sum => ("Сумма", amounts.Sum()),
            Calculation.Mean => ("Среднее", amounts.Average()),
            Calculation.Spread => ("Размах", amounts.Max() - amounts.Min()),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var field = entries[0].Field;
        string prefix = field.Name.Length == 0 ? "" : field.Name + " ";
        string unit = field.Unit.Length == 0 ? "" : " " + field.Unit;
        decimal rounded = decimal.Round(result, 6);
        string sign = rounded != result ? "≈ " : "";
        string number = rounded.ToString("0.######", CultureInfo.GetCultureInfo("ru-RU"));
        string text = $"{description} — {prefix}{sign}{number}{unit}";
        if (operation is not (Calculation.Minimum or Calculation.Maximum)) return text;
        var winners = entries.Where(e => e.Field.Amount == result)
            .Select(e => e.Title == null ? e.Id : $"{e.Title} ({e.Id})");
        return text + " · " + string.Join(", ", winners);
    }
}
