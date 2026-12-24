using System.Globalization;
using System.Text.RegularExpressions;

namespace Aeris.Core;

// One signed decimal at the end of a label. Callers decide whether
// a named field without an explicit unit is meaningful for their task.
internal readonly record struct MeasuredLabel(string Name, decimal Amount, string Unit)
{
    static readonly Regex quantity = new(
        @"(?:^|[\s|:])([+\-−]?[0-9]{1,14}(?:[.,][0-9]{1,6})?)\s*(\p{L}{1,16}|°\p{L}|[%‰₽$€£])?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex extraNumber = new(@"(?:^|[^\p{L}\d])\d", RegexOptions.NonBacktracking);

    internal static MeasuredLabel? Parse(string label)
    {
        if (string.IsNullOrEmpty(label) || label.Length > 300 || label.Any(char.IsControl) ||
            label.Contains(Privacy.Hidden)) return null;
        var match = quantity.Match(label);
        if (!match.Success) return null;
        var prefix = label[..match.Groups[1].Index].TrimEnd();
        if (extraNumber.IsMatch(prefix) || prefix.Length != 0 && "+-−<>≈≤≥~".Contains(prefix[^1])) return null;
        var number = match.Groups[1].Value.Replace('−', '-').Replace(',', '.');
        // A separator before three digits could also group thousands.
        int dot = number.IndexOf('.');
        if (dot >= 0 && number.Length - dot == 4) return null;
        if (!decimal.TryParse(number, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value)) return null;
        return new(prefix, value, match.Groups[2].Value);
    }
}
