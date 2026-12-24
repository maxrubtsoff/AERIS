using System.Text.Json;
using Aeris.Core;

namespace Aeris.Tests;

public sealed class StrokePlanTests
{
    [Fact]
    public void CompactSchemaGivesStrokeItsOwnLeanBranchWithEnumMotionAndCoordinates()
    {
        List<PlanTool> tools =
        [
            ActionKind.Ask, ActionKind.Check, ActionKind.Look, ActionKind.Answer, ActionKind.Note,
            ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select, ActionKind.Write,
            ActionKind.Scroll, ActionKind.Find, ActionKind.Control, ActionKind.Type, ActionKind.Key,
            ActionKind.Tap, ActionKind.Stroke, ActionKind.Drag, ActionKind.Wheel, ActionKind.Mouse
        ];
        var schema = Plan.ResponseSchema(tools, compact: true);
        var branches = schema.GetProperty("properties").GetProperty("steps").GetProperty("items")
            .GetProperty("anyOf").EnumerateArray().ToArray();
        var strokeBranch = branches.Single(b =>
            b.GetProperty("properties").GetProperty("action").GetProperty("enum")
                .EnumerateArray().Any(v => v.GetString() == "stroke"));
        var props = strokeBranch.GetProperty("properties");
        Assert.Equal(["trace", "stretch"], props.GetProperty("motion").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["screen", "uniform"], props.GetProperty("coordinates").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.False(props.TryGetProperty("fileName", out _));
        Assert.False(props.TryGetProperty("reference", out _));
        Assert.False(props.TryGetProperty("amount", out _));

        var prompt = Plan.Agent("Нарисуй жирафа", "", "", "", "", tools, default, 1280, 720, null, "", compact: true);
        int total = System.Text.Encoding.UTF8.GetByteCount(prompt.Instructions ?? "") +
            System.Text.Encoding.UTF8.GetByteCount(schema.GetRawText());
        Assert.True(total <= 8192, $"Compact prompt + schema exceeded 8KB: {total}");
    }

    [Fact]
    public void CompactStrokeAcceptsVisualExpectDescriptiveTargetAndDuplicateAdjacentVertices()
    {
        const string strokeWithVisualAndLabel = """
            {"steps":[
              {"action":"stroke","target":"тело жирафа","value":"400,500 400,500 500,500 500,600 400,600 400,500","motion":"trace","coordinates":"screen","expect":"visual","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"stroke","target":"#B97A57","value":"500,500 540,360 560,340","motion":"trace","coordinates":"screen","expect":"visual","complete":false,"risk":"low","effect":"local","reason":""}
            ]}
            """;
        var parsed = Plan.Parse(strokeWithVisualAndLabel, out var error, constrained: true, compact: true);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(2, parsed!.Steps.Count);
        Assert.Null(parsed.Steps[0].Path!.Color);
        Assert.Equal(0xB97A57, parsed.Steps[1].Path!.Color);

        // Degenerate two-point identical stroke is still rejected.
        const string degenerate = """
            {"steps":[{"action":"stroke","target":"auto","value":"200,200 200,200","motion":"trace","coordinates":"screen","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        Assert.Null(Plan.Parse(degenerate, out var degError, constrained: true, compact: true));
        Assert.Equal("invalid-path:Stroke", degError);
    }

    [Fact]
    public void CompactFlatExtraAcceptsEmptyStringForUnusedFields()
    {
        const string scrollWithEmptyExtras = """
            {"steps":[{"action":"scroll","target":"down","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":"","reference":"","amount":null,"pixels":null,"percent":null,"fileName":"","extension":"","destination":""}]}
            """;
        var parsed = Plan.Parse(scrollWithEmptyExtras, out var error, constrained: true, compact: true);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(ActionKind.Scroll, Assert.Single(parsed!.Steps).Action);
    }

    [Fact]
    public void SearchAllowsExternalEffectWhenLowOrSignificantAndReversible()
    {
        const string searchJson = """
            {"steps":[{"action":"search","target":"https://www.google.com/search?q={query}","value":"горы картинка","complete":false,"risk":"low","effect":"external","reason":"Запрос в поисковую службу."}]}
            """;
        var parsed = Plan.Parse(searchJson, out var error, constrained: true, compact: true);
        Assert.Null(error);
        var step = Assert.Single(parsed!.Steps);
        Assert.True(step.Impact.OthersAffected);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), step with { Impact = step.Impact with { Risk = Risk.High } }));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), step with { Impact = step.Impact with { Reversible = false } }));
        Assert.False(Privacy.SensitiveField("Адресная строка и строка поиска"));
    }

    [Fact]
    public void UnrestrictedModeAllowsAllStandardKeysPathsMultilineTypeAndHighRiskActions()
    {
        foreach (var chord in new[] { "win", "win+d", "win+r", "win+e", "alt+tab", "alt+f4", "ctrl+tab", "ctrl+shift+escape", "f1", "f12", "a", "0", "insert" })
            Assert.NotNull(KeyChord.Parse(chord, unrestricted: true));
        Assert.Null(KeyChord.Parse("ctrl+alt+delete", unrestricted: true));

        const string multiJson = """
            {"steps":[
              {"action":"key","target":"alt+f4","value":"","expect":"","complete":false,"risk":"high","effect":"permanent","reason":""},
              {"action":"type","target":"caret","value":"Первая строка\nC:\\Users\\test\\report.txt","expect":"","complete":false,"risk":"significant","effect":"external","reason":""},
              {"action":"visit","target":"https://example.org/docs","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""},
              {"action":"click","target":"#1","value":"","expect":"","complete":true,"risk":"high","effect":"permanentExternal","reason":""}
            ]}
            """;
        var parsed = Plan.Parse(multiJson, out var error, constrained: true, compact: true, unrestricted: true);
        Assert.Null(error);
        Assert.NotNull(parsed);
        Assert.Equal(4, parsed!.Steps.Count);
        Assert.All(parsed.Steps, s => Assert.True(AccessPlan.Permits(TaskAccess.None, s, unrestricted: true)));

        List<PlanTool> tools =
        [
            ActionKind.Ask, ActionKind.Check, ActionKind.Look, ActionKind.Answer, ActionKind.Note,
            ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select, ActionKind.Write,
            ActionKind.Scroll, ActionKind.Find, ActionKind.Control, ActionKind.Type, ActionKind.Key,
            ActionKind.Tap, ActionKind.Stroke, ActionKind.Drag, ActionKind.Wheel, ActionKind.Mouse,
            ActionKind.Open, ActionKind.Switch, ActionKind.Search, ActionKind.Visit
        ];
        var schema = Plan.ResponseSchema(tools, compact: true);
        var prompt = Plan.Agent("Тест", "", "", "", "", tools, default, 1280, 720, null, "", compact: true, unrestricted: true);
        int total = System.Text.Encoding.UTF8.GetByteCount(prompt.Instructions ?? "") +
            System.Text.Encoding.UTF8.GetByteCount(schema.GetRawText());
        Assert.True(total <= 8192, $"Unrestricted compact prompt + schema exceeded 8KB: {total}");
    }

    [Fact]
    public void PrivacyPreservesLongDownloadedFilenamesAndPathsWhileMaskingRealTokens()
    {
        Assert.Equal("photo-1506744038136-46273834b3fb.jpg", Privacy.Clean("photo-1506744038136-46273834b3fb.jpg"));
        Assert.Equal("1734958234_a8f9c2e1b4d7e8a9c1f2b3d4e5f6a7b8.png", Privacy.Clean("1734958234_a8f9c2e1b4d7e8a9c1f2b3d4e5f6a7b8.png"));
        Assert.Equal("C:/Projects/AERIS/artifacts/night/windows/report.docx",
            Privacy.Clean("C:/Projects/AERIS/artifacts/night/windows/report.docx"));
        // Real secrets remain masked.
        Assert.Equal(Privacy.Hidden, Privacy.Clean("a8f9c2e1b4d7e8a9c1f2b3d4e5f6a7b8c9d0e1f2"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("sk-1234567890abcdef1234567890abcdef.txt"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.jpg"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("GB82 WEST 1234 5698 7654 32"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("4242 4242 4242 4242"));
    }
}
