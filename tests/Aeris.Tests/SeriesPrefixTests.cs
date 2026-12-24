using Aeris.Core;

namespace Aeris.Tests;

public sealed class SeriesPrefixTests
{
    [Fact]
    public void KeepsValidExecutablePrefixWhenModelAppendsCheckOrLook()
    {
        const string withCheck = """
            {"steps":[
              {"action":"on","target":"#12","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"write","target":"#13","value":"Мария","expect":"Мария","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"check","target":"lastResult","value":"","expect":"","complete":true,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        // Strict Parse rejects check in a multi-step array? Wait: check is not Standalone in Plan.cs,
        // it is rejected in AgentRun.Validate; ParseSeriesPrefix directly keeps only series steps [on, write].
        var trimmedCheck = Plan.ParseSeriesPrefix(withCheck, constrained: true, compact: true);
        Assert.NotNull(trimmedCheck);
        Assert.Equal(2, trimmedCheck!.Steps.Count);
        Assert.Equal(ActionKind.On, trimmedCheck.Steps[0].Action);
        Assert.Equal(ActionKind.Write, trimmedCheck.Steps[1].Action);
        Assert.False(trimmedCheck.Steps[1].Complete);

        const string withLook = """
            {"steps":[
              {"action":"off","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"write","target":"#13","value":"Ольга","expect":"Ольга","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"look","target":"","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        Assert.Null(Plan.Parse(withLook, constrained: true, compact: true));
        var trimmedLook = Plan.ParseSeriesPrefix(withLook, constrained: true, compact: true);
        Assert.NotNull(trimmedLook);
        Assert.Equal(2, trimmedLook!.Steps.Count);
        Assert.Equal(ActionKind.Off, trimmedLook.Steps[0].Action);
        Assert.Equal(ActionKind.Write, trimmedLook.Steps[1].Action);

        const string withAnswer = """
            {"steps":[
              {"action":"click","target":"#5","value":"","expect":"visual","complete":true,"risk":"low","effect":"local","reason":""},
              {"action":"answer","target":"","value":"Готово","expect":"","complete":false,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        Assert.Null(Plan.Parse(withAnswer, constrained: true, compact: true));
        var trimmedAnswer = Plan.ParseSeriesPrefix(withAnswer, constrained: true, compact: true);
        Assert.NotNull(trimmedAnswer);
        var single = Assert.Single(trimmedAnswer!.Steps);
        Assert.Equal(ActionKind.Click, single.Action);
        Assert.False(single.Complete);
    }

    [Fact]
    public void RejectsLeadingPassiveTruncatedOrNonCompactPlans()
    {
        const string mixedLeadingCheck = """
            {"steps":[
              {"action":"check","target":"lastResult","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"on","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        Assert.Null(Plan.ParseSeriesPrefix(mixedLeadingCheck, constrained: true, compact: true));

        const string truncated = """
            {"steps":[{"action":"on","target":"#12","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}
            """;
        Assert.Null(Plan.ParseSeriesPrefix(truncated, constrained: true, compact: true));

        const string withLook = """
            {"steps":[
              {"action":"click","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"look","target":"","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        Assert.Null(Plan.ParseSeriesPrefix(withLook, constrained: true, compact: false));
    }

    [Fact]
    public void PrefixParserStillMatchesTrimmedSeriesFirstStep()
    {
        const string full = """{"steps":[{"action":"off","target":"#1","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},{"action":"write","target":"#13","value":"Ольга","expect":"Ольга","complete":false,"risk":"low","effect":"local","reason":""},{"action":"look","target":"","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""";
        var prefix = new PlanPrefix(constrained: true, compact: true);
        int split = full.IndexOf("},{", StringComparison.Ordinal) + 1;
        var first = prefix.Append(full[..split]);
        Assert.NotNull(first);
        Assert.Equal(ActionKind.Off, Assert.Single(first!.Steps).Action);
        Assert.True(prefix.Matches(full));
        var trimmed = Plan.ParseSeriesPrefix(full, constrained: true, compact: true);
        Assert.NotNull(trimmed);
        Assert.Equal(2, trimmed!.Steps.Count);
    }

    [Fact]
    public void CompactSchemaAndInstructionsStillStayUnder8KB()
    {
        List<PlanTool> tools =
        [
            ActionKind.Ask, ActionKind.Check, ActionKind.Look, ActionKind.Answer, ActionKind.Note,
            ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select, ActionKind.Write,
            ActionKind.Open, ActionKind.Switch, ActionKind.Return, ActionKind.Windows,
            ActionKind.Scroll, ActionKind.Find, ActionKind.Type, ActionKind.Key,
            ActionKind.Tap, ActionKind.Stroke, ActionKind.Drag, ActionKind.Wheel, ActionKind.Mouse
        ];
        var prompt = Plan.Agent("Тест", "", "", "", "", tools, default, 1280, 720, null, "", compact: true);
        var schema = Plan.ResponseSchema(tools, compact: true).GetRawText();
        int total = System.Text.Encoding.UTF8.GetByteCount(prompt.Instructions ?? "") +
            System.Text.Encoding.UTF8.GetByteCount(schema);
        Assert.True(total <= 8192, $"Compact instructions + schema too large: {total} bytes");
    }
}
