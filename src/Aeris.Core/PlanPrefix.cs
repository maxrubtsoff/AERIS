using System.Text;
using System.Text.Json;

namespace Aeris.Core;

public sealed partial record Plan
{
    // Never initiate an access grant, review, comparison or consequential
    // operation from a prefix. The executor still checks the live target.
    public static bool CanStartEarly(Step step, IReadOnlyList<PlanTool> tools, bool unrestricted = false) =>
        (unrestricted || step.Impact.LowRiskEstimate && !step.Compared && !step.Independent) &&
        (step.Action is ActionKind.Click or ActionKind.Tap or ActionKind.Stroke or ActionKind.Drag or
            ActionKind.Key or ActionKind.Type or ActionKind.Wheel or
            ActionKind.On or ActionKind.Off or ActionKind.Select ||
            unrestricted && step.Action == ActionKind.Write) &&
        tools.Any(t => t.Action == step.Action && (unrestricted || t.Comparison == null));
}

// One parser per HTTP attempt. Extract only a complete object at steps[0].
// The same parser and policy used for complete plans validate that object.
public sealed class PlanPrefix(bool constrained, bool compact, bool unrestricted = false)
{
    readonly StringBuilder text = new();
    bool finished;
    string? accepted;

    // Called only for a successfully parsed complete plan.
    public bool Matches(string final)
    {
        using var doc = JsonDocument.Parse(final);
        return doc.RootElement.GetProperty("steps")[0].GetRawText() == accepted;
    }

    public Plan? Append(string chunk)
    {
        if (finished) return null;
        if (text.Length + chunk.Length > 96000) { finished = true; return null; }
        text.Append(chunk);
        if (!chunk.Contains('}')) return null;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(text.ToString());
            var reader = new Utf8JsonReader(bytes, false, default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
                !reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("steps") ||
                !reader.Read() || reader.TokenType != JsonTokenType.StartArray ||
                !reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            int start = (int)reader.TokenStartIndex;
            if (!reader.TrySkip()) return null;
            accepted = Encoding.UTF8.GetString(bytes, start, (int)reader.BytesConsumed - start);
            finished = true;
            return Plan.Parse(Encoding.UTF8.GetString(bytes, 0, (int)reader.BytesConsumed) + "]}", constrained, compact, unrestricted);
        }
        catch (JsonException) { finished = true; return null; }
    }
}
