using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public class PlanSchemaTests
{
    static string[] Names(JsonElement item) => item.EnumerateArray().Select(p => p.GetString()!).ToArray();

    static JsonElement Properties(JsonElement item)
    {
        Assert.Equal("object", item.GetProperty("type").GetString());
        Assert.False(item.GetProperty("additionalProperties").GetBoolean());
        var properties = item.GetProperty("properties");
        Assert.Equal(properties.EnumerateObject().Select(p => p.Name), Names(item.GetProperty("required")));
        return properties;
    }

    static JsonElement Items(JsonElement schema)
    {
        var steps = Properties(schema).GetProperty("steps");
        Assert.Equal("array", steps.GetProperty("type").GetString());
        Assert.Equal(1, steps.GetProperty("minItems").GetInt32());
        Assert.False(steps.TryGetProperty("maxItems", out _));
        return steps.GetProperty("items");
    }

    [Fact]
    public void AllOperationsHaveDisjointNamesAndRequireConsequences()
    {
        var actions = Enum.GetValues<ActionKind>();
        var schema = Plan.ResponseSchema([.. actions.Select(a => new PlanTool(a, "not part of schema"))]);
        Assert.DoesNotContain("not part of schema", schema.GetRawText());
        var names = new List<string>();
        foreach (var group in Items(schema).GetProperty("anyOf").EnumerateArray())
        {
            var fields = Properties(group);
            names.AddRange(Names(fields.GetProperty("action").GetProperty("enum")));
            Assert.Equal(["low", "significant", "high"], Names(fields.GetProperty("risk").GetProperty("enum")));
            foreach (var flag in new[] { "confirm", "others", "reversible" })
                Assert.Equal("boolean", fields.GetProperty(flag).GetProperty("type").GetString());
            Assert.Equal("string", fields.GetProperty("reason").GetProperty("type").GetString());
        }
        Assert.Equal(actions.Select(a => a.ToString().ToLowerInvariant()).Order(), names.Order());
        new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Luna, "test", Structured: true) { ResponseSchema = schema }.Validate();
    }

    [Fact]
    public void OnlyAvailableToolsAndApplicableArgumentsAreOffered()
    {
        var fields = Properties(Items(Plan.ResponseSchema([ActionKind.Control, ActionKind.Control])));
        Assert.Equal(["control"], Names(fields.GetProperty("action").GetProperty("enum")));
        Assert.Equal(["number", "null"], Names(fields.GetProperty("amount").GetProperty("type")));
        Assert.Contains("expand", Names(fields.GetProperty("value").GetProperty("enum")));
        Assert.False(fields.TryGetProperty("pixels", out _));
        Assert.False(fields.TryGetProperty("expect", out _));
        fields = Properties(Items(Plan.ResponseSchema([ActionKind.Read])));
        Assert.Equal(["read"], Names(fields.GetProperty("action").GetProperty("enum")));
        Assert.Equal("string", fields.GetProperty("target").GetProperty("type").GetString());
        foreach (var name in new[] { "subject", "content", "launch" })
            Assert.Equal(["string", "null"], Names(fields.GetProperty(name).GetProperty("type")));
        Assert.Equal("boolean", fields.GetProperty("complete").GetProperty("type").GetString());
        fields = Properties(Items(Plan.ResponseSchema([ActionKind.Windows])));
        Assert.Equal(["windows"], Names(fields.GetProperty("action").GetProperty("enum")));
        Assert.False(fields.TryGetProperty("complete", out _));
        Assert.False(fields.TryGetProperty("target", out _));
        Assert.Throws<ArgumentException>(() => Plan.ResponseSchema([]));
        Assert.Throws<ArgumentException>(() => Plan.ResponseSchema([(ActionKind)999]));
    }

    [Fact]
    public void WindowReferencesRequireTheLayout()
    {
        foreach (var (tool, layout) in new[] { (PlanTool.Window(), false), (PlanTool.Window(2), true) })
        {
            var fields = Properties(Items(Plan.ResponseSchema([tool])));
            var operations = Names(fields.GetProperty("value").GetProperty("enum"));
            foreach (var kind in Enum.GetValues<Placement>())
            {
                var value = JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());
                Assert.Equal(layout || new WindowChange(kind).Valid, operations.Contains(value));
            }
            Assert.Equal(layout, fields.TryGetProperty("reference", out _));
            Assert.Equal(layout, fields.TryGetProperty("percent", out _));
            Assert.True(fields.TryGetProperty("pixels", out _));
            var input = AgentPlan.Input("", "", "", "", [tool]);
            Assert.Equal(layout, input.Instructions.Contains("sideBySide"));
        }
    }

    [Fact]
    public void LimitTargetsToProtocolIdentifiersWithoutCopyingOtherArguments()
    {
        static JsonElement Target(PlanTool tool) =>
            Properties(Items(Plan.ResponseSchema([tool]))).GetProperty("target");
        var keys = new[] { "input", "output", "radio.Example" };
        var devices = PlanTool.Devices(keys);
        Assert.Equal(keys, Names(Target(devices).GetProperty("enum")));
        keys[1] = "changed";
        Assert.DoesNotContain("changed", Target(devices).GetRawText());
        Assert.Equal(["active"], Names(Target(PlanTool.Window()).GetProperty("enum")));
        Assert.Equal(["active", "w1", "w2"], Names(Target(PlanTool.Window(2)).GetProperty("enum")));
        Assert.False(Target(PlanTool.Window(2000)).TryGetProperty("enum", out _));
        Assert.Equal(["w1", "w2"], Names(Target(PlanTool.SwitchWindow(2)).GetProperty("enum")));
        Assert.Throws<ArgumentOutOfRangeException>(() => PlanTool.SwitchWindow(0));
        Assert.False(Target(ActionKind.Switch).TryGetProperty("enum", out _));
        Assert.False(Target(new(ActionKind.Device, "arbitrary")).TryGetProperty("enum", out _));
        Assert.Throws<ArgumentException>(() => PlanTool.Devices(["radio."]));
        Assert.Throws<ArgumentException>(() => PlanTool.Devices(["radio.private field"]));
        Assert.Throws<ArgumentException>(() => PlanTool.Devices(["radio.Password"]));
        Assert.Throws<ArgumentException>(() => PlanTool.Devices(["output", "program"]));
    }

    [Fact]
    public void ReadbackOnlyOffersTheReservedReferenceForVerification()
    {
        PlanTool[] tools = [PlanTool.Recheck, ActionKind.Select, ActionKind.Ask];
        var groups = Items(Plan.ResponseSchema(tools)).GetProperty("anyOf").EnumerateArray().Select(Properties).ToArray();
        var check = groups.Single(g => Names(g.GetProperty("action").GetProperty("enum")).Contains("check"));
        Assert.Equal(["lastResult"], Names(check.GetProperty("target").GetProperty("enum")));
        Assert.Equal(["check"], Names(check.GetProperty("action").GetProperty("enum")));
        Assert.Contains("target=lastResult", AgentPlan.Input("Goal", "", "", "Done", tools).Instructions);
        Assert.Contains("check(lastResult)", AgentPlan.Input("Goal", "", "", "Done", tools).Data);
    }

    const string Control = """
        {"steps":[{"action":"control","target":"Scale","value":"expand","amount":null,"complete":false,
          "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Показать список"}]}
        """;

    [Fact]
    public void OnlyOptionalFieldsReceiveSchemaPlaceholders()
    {
        Assert.Null(Plan.Parse(Control));
        var step = Assert.Single(Plan.Parse(Control, true)!.Steps);
        Assert.Equal(new WidgetChange(WidgetAction.Expand), step.Widget);
        Assert.Null(Plan.Parse(Control.Replace("expand", "set"), true));
        Assert.Null(Plan.Parse(Control.Replace("amount", "pixels"), true));
        Assert.Null(Plan.Parse(Control.Replace("amount", "execute"), true));
        Assert.Null(Plan.Parse(Control.Replace("\"amount\":null", "\"amount\":1,\"amount\":null"), true));
        Assert.Null(Plan.Parse(Control.Replace("\"amount\":null", "\"expect\":null,\"amount\":null"), true));
    }

    [Fact]
    public void MissingImpactInSecondActionInvalidatesTheEntirePlan()
    {
        const string first = """
            {"action":"click","target":"Group","expect":"","complete":false,"independent":false,
             "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Просмотр"}
            """;
        string Batch(string next) => "{\"steps\":[" + first + "," + next + "]}";
        var second = first.Replace("Group", "Details");
        Assert.Equal(2, Plan.Parse(Batch(second), true)!.Steps.Count);
        Assert.Null(Plan.Parse(Batch(second.Replace("\"others\":false,", "")), true));
        Assert.Null(Plan.Parse(Batch(second.Replace("\"independent\":false", "\"independent\":null")), true));
    }

    [Theory]
    [InlineData("\"others\":false")]
    [InlineData("\"confirm\":false")]
    [InlineData("\"reversible\":true")]
    [InlineData("\"risk\":\"low\"")]
    [InlineData("\"reason\":\"Показать список\"")]
    public void NoDefaultRiskWithOptionalArgument(string property)
    {
        var empty = Control.Replace(property, property[..(property.IndexOf(':') + 1)] + "null");
        Assert.Null(Plan.Parse(empty, true));
        Assert.Null(Plan.Parse(Control.Replace("," + property, "").Replace(property + ",", ""), true));
    }
}
