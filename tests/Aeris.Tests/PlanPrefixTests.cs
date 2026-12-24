using Aeris.Core;

namespace Aeris.Tests;

public class PlanPrefixTests
{
    const string first = """{"action":"on","target":"поле } \"","risk":"low","effect":"local","reason":"выбор","complete":false}""";
    const string start = """{"steps":[""";

    [Fact]
    public void OneCompleteStepAcrossEveryBoundary()
    {
        string json = start + first + "," + first.Replace("поле", "другое") + "]}";
        for (int split = 0; split < json.Length; split++)
        {
            var stream = new PlanPrefix(true, true);
            var early = stream.Append(json[..split]);
            if (split < start.Length + first.Length) Assert.Null(early);
            var next = stream.Append(json[split..]);
            Assert.True((early == null) != (next == null));
            Assert.True(Assert.Single((early ?? next)!.Steps).Impact.LowRiskEstimate);
            Assert.True(stream.Matches(json));
            Assert.False(stream.Matches(json.Replace("поле", "цель")));
            Assert.Null(stream.Append(first));
        }
        Assert.Equal(2, Plan.Parse(json, true, true)!.Steps.Count);
    }

    [Theory]
    [InlineData("reviewPermanentExternal", true, false, true)]
    [InlineData("permanent", false, false, false)]
    [InlineData("external", false, true, true)]
    [InlineData("reviewLocal", true, true, false)]
    public void CompactFlagsAreLossless(string effect, bool review, bool reversible, bool others)
    {
        string json = start + first.Replace("local", effect) + "]}";
        var impact = Plan.Parse(json, true, true)!.Steps[0].Impact;
        Assert.Equal(new Consequence(Risk.Low, review, reversible, others, "выбор"), impact);
        Assert.Null(Plan.Parse(json, true));
    }

    [Fact]
    public void RejectsAmbiguityAndUnfinishedSteps()
    {
        foreach (var bad in new[] { first[..^1], first.Replace("local", "safe"),
            first.Replace("\"effect\"", "\"others\":true,\"effect\""),
            first.Replace("\"target\"", "\"target\":\"x\",\"target\"") })
            Assert.Null(new PlanPrefix(true, true).Append(start + bad));
        var schema = Plan.ResponseSchema([ActionKind.Click, ActionKind.On, ActionKind.Off], compact: true);
        Assert.Contains("\"effect\"", schema.GetRawText());
        Assert.DoesNotContain("\"confirm\"", schema.GetRawText());
    }

    [Fact]
    public void UnrestrictedNormalizesCommonCompactVariations()
    {
        // Space after comma + empty target in tap
        var tap = Plan.Parse("""{"steps":[{"action":"tap","target":"","value":"500, 300","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.NotNull(tap);
        Assert.Equal("auto", tap!.Steps[0].Target);
        Assert.NotNull(tap.Steps[0].Path);

        // Empty target in type -> caret; empty target in check -> lastResult
        var type = Plan.Parse("""{"steps":[{"action":"type","target":"","value":"42","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal("caret", type!.Steps[0].Target);

        var check = Plan.Parse("""{"steps":[{"action":"check","target":"","value":"","expect":"","complete":true,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal(PlanTool.PreviousResult, check!.Steps[0].Target);

        // Swapped target/value in clipboard, key, open, wheel
        var clip = Plan.Parse("""{"steps":[{"action":"clipboard","target":"read","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal(ClipboardOperation.Read, clip!.Steps[0].Clipboard);

        var key = Plan.Parse("""{"steps":[{"action":"key","target":"","value":"enter","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal("enter", key!.Steps[0].Target);

        var wheel = Plan.Parse("""{"steps":[{"action":"wheel","target":"down","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.NotNull(wheel!.Steps[0].Path);

        // Long note (> 260 chars) + extra flat field (amount: 0) on scroll
        var longText = new string('а', 400);
        var note = Plan.Parse($$"""{"steps":[{"action":"note","target":"","value":"{{longText}}","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal(400, note!.Steps[0].Value.Length);

        var scroll = Plan.Parse("""{"steps":[{"action":"scroll","target":"down","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":"","reference":null,"amount":0,"pixels":0,"percent":null,"fileName":null,"extension":null,"destination":null}]}""", true, true, unrestricted: true);
        Assert.Equal(ScrollDirection.Down, scroll!.Steps[0].Navigation!.Direction);

        // Mouse context with expect="visual"
        var mouse = Plan.Parse("""{"steps":[{"action":"mouse","target":"#5","value":"context","expect":"visual","complete":false,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.Equal(MouseOperation.Context, mouse!.Steps[0].Mouse);
        Assert.Equal("", mouse.Steps[0].Expect);

        // ParseSeriesPrefix starting with a passive step (note + click) keeps the passive first step cleanly
        var prefix = Plan.ParseSeriesPrefix("""{"steps":[{"action":"note","target":"","value":"5 строк","expect":"","complete":false,"risk":"low","effect":"local","reason":""},{"action":"type","target":"caret","value":"5","expect":"","complete":true,"risk":"low","effect":"local","reason":""}]}""", true, true, unrestricted: true);
        Assert.NotNull(prefix);
        Assert.Equal(ActionKind.Note, Assert.Single(prefix!.Steps).Action);
    }
}
