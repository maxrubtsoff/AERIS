using Aeris.Core;

namespace Aeris.Tests;

public sealed class FreefallStage3Tests
{
    [Fact]
    public void CompactModeAllowsEmptyReasonForLowRiskLocalOnly()
    {
        const string lowLocal = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        var parsed = Plan.Parse(lowLocal, constrained: true, compact: true);
        Assert.NotNull(parsed);
        Assert.Equal("#1", parsed!.Steps[0].Target);
        Assert.Equal("", parsed.Steps[0].Impact.Explanation);

        // Non-compact still requires a non-empty reason.
        const string nonCompact = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","confirm":false,"reversible":true,"others":false,"reason":""}]}
            """;
        Assert.Null(Plan.Parse(nonCompact, constrained: false, compact: false));

        // High-risk, significant, permanent, external, or confirm steps still strictly require a reason even in compact mode.
        const string permanent = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"permanent","reason":""}]}
            """;
        Assert.Null(Plan.Parse(permanent, constrained: true, compact: true));

        const string significant = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"significant","effect":"local","reason":""}]}
            """;
        Assert.Null(Plan.Parse(significant, constrained: true, compact: true));

        const string external = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"external","reason":""}]}
            """;
        Assert.Null(Plan.Parse(external, constrained: true, compact: true));

        const string review = """
            {"steps":[{"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"reviewLocal","reason":""}]}
            """;
        Assert.Null(Plan.Parse(review, constrained: true, compact: true));
    }
}
