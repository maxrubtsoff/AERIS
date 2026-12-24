using System.Text;

namespace Aeris.Tests;

public class Stage3Tests
{
    static readonly PlanTool[] TypicalTools =
    [
        ActionKind.Ask, ActionKind.Check, ActionKind.Look, ActionKind.Answer,
        ActionKind.Clock, ActionKind.Cost, ActionKind.Privacy, ActionKind.Monitor,
        ActionKind.Annotate, ActionKind.Recall, ActionKind.Status, ActionKind.Windows,
        ActionKind.Open, ActionKind.Switch, ActionKind.Return, PlanTool.Window(),
        ActionKind.Click, ActionKind.On, ActionKind.Off, ActionKind.Select,
        ActionKind.Write, ActionKind.Scroll, ActionKind.Find, ActionKind.Control,
        ActionKind.Mouse, ActionKind.Type, ActionKind.Key, ActionKind.Tap,
        ActionKind.Stroke, ActionKind.Drag, ActionKind.Wheel
    ];

    [Fact]
    public void CompactSchemaAndInstructionsStayUnder8KBAndHaveStablePrefix()
    {
        var schema = Plan.ResponseSchema(TypicalTools, bounded: true, compact: true);
        var prompt1 = Plan.Agent("Выбери вечерний рейс", "Окно: chrome", "Button @BCDFGHJLMN | Выбрать вечерний",
            "", "", TypicalTools, new WorkSummary(1, 0, 0), 1280, 920, null, "", compact: true);
        var smallerTools = TypicalTools.Where(t => t.Action is not (ActionKind.Tap or ActionKind.Stroke or ActionKind.Drag)).ToArray();
        var prompt2 = Plan.Agent("Замени пассажира на Ольга", "Окно: chrome", "Edit @BCDFGHJLMN filled | Пассажир | Мария",
            "click — ok", "", smallerTools, new WorkSummary(1, 1, 0), 1280, 920, null, "", compact: true);

        int schemaBytes = Encoding.UTF8.GetByteCount(schema.GetRawText());
        int instructionsBytes = Encoding.UTF8.GetByteCount(prompt1.Instructions);
        Assert.True(schemaBytes + instructionsBytes <= 8192,
            $"Compact schema ({schemaBytes} B) + instructions ({instructionsBytes} B) exceeded 8 KB");

        // Prompt cache stability: instructions are byte-for-byte identical across turns even when available tools differ
        Assert.Equal(prompt1.Instructions, prompt2.Instructions);

        // Lean 8-field primary branch: core actions do not force emitting annotate/window null fields
        var coreBranch = schema.GetProperty("properties").GetProperty("steps").GetProperty("items")
            .GetProperty("anyOf").EnumerateArray().First();
        var coreProps = coreBranch.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(8, coreProps.Length);
        Assert.DoesNotContain("caption", coreProps);
        Assert.DoesNotContain("pixels", coreProps);
    }

    [Fact]
    public void FlatCompactSchemaParsesStepsAndStreamingPrefixAndAnswerWithCompleteTrue()
    {
        const string json = """
            {"steps":[
              {"action":"click","target":"@BCDFGHJLMN","value":"","expect":"Готово","complete":false,"risk":"low","effect":"local","reason":"Выбор"},
              {"action":"drag","target":"звезда","value":"330,510 330,560","expect":"visual","complete":true,"risk":"low","effect":"local","reason":"Перенос"}
            ]}
            """;

        var plan = Plan.Parse(json, constrained: true, compact: true);
        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Steps.Count);
        Assert.Equal(ActionKind.Click, plan.Steps[0].Action);
        Assert.Equal(ActionKind.Drag, plan.Steps[1].Action);
        Assert.True(plan.Steps[1].Complete);

        // Compact mode accepts complete:true on answer/ask instead of rejecting the reply
        const string answerJson = """
            {"steps":[{"action":"answer","target":"","value":"Готово","expect":"","complete":true,"risk":"low","effect":"local","reason":"Итог"}]}
            """;
        var ans = Plan.Parse(answerJson, constrained: true, compact: true);
        Assert.NotNull(ans);
        Assert.Equal(ActionKind.Answer, Assert.Single(ans!.Steps).Action);
        Assert.False(ans.Steps[0].Complete);

        // Streaming prefix parser extracts steps[0] before steps[1] finishes
        var prefix = new PlanPrefix(constrained: true, compact: true);
        int cut = json.IndexOf("{\"action\":\"drag\"", StringComparison.Ordinal);
        var early = prefix.Append(json[..cut]);
        Assert.NotNull(early);
        Assert.Equal(ActionKind.Click, Assert.Single(early!.Steps).Action);
        Assert.True(prefix.Matches(json));

        // Non-null field that does not belong to the chosen action is still rejected
        const string invalid = """
            {"steps":[{"action":"click","target":"@BCDFGHJLMN","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":"Выбор","pixels":50}]}
            """;
        Assert.Null(Plan.Parse(invalid, constrained: true, compact: true));
    }

    [Fact]
    public void PreviewEquivalenceIgnoresPunctuationAndCaseButRejectsWordChanges()
    {
        PlanTool[] tools = [ActionKind.Ask, ActionKind.Answer, ActionKind.Click];
        var a = Plan.Agent("убери багаж", "hist", "scr", "", "", tools, default, 1280, 920, null, "", compact: true);
        var b = Plan.Agent("  Убери   багаж. ", "hist", "scr", "", "", tools, default, 1280, 920, null, "", compact: true);
        var c = Plan.Agent("убери багаж и напиши Мария", "hist", "scr", "", "", tools, default, 1280, 920, null, "", compact: true);
        var d = Plan.Agent("убери багаж", "hist", "other-scr", "", "", tools, default, 1280, 920, null, "", compact: true);

        Assert.True(PlanInput.EquivalentForPreview(a, b));
        Assert.False(PlanInput.EquivalentForPreview(a, c));
        Assert.False(PlanInput.EquivalentForPreview(a, d));
    }
}
