using System.Text.Json;

namespace Aeris.Tests;

public class ChoiceBoundsTests
{
    [Theory]
    [InlineData("Grey | −6,5 °C", "Red | -0.5 °C", "Blue | +7 °C")]
    [InlineData("Малая 10%", "Средняя 12,5 %", "Полная 100 %")]
    [InlineData("Alpha 7 kW", "Beta 10 kW", "Gamma 112 kW")]
    [InlineData("A71 | 2 nm", "B88 | 11 nm", "C19 | 17 nm")]
    [InlineData("20000000000 ₽", "30000000000 ₽", "40000000000 ₽")]
    public void ComparesOnlyMeasurements(string least, string middle, string largest)
    {
        var bounds = ChoiceBounds.From([middle, largest, least])!;
        Assert.Equal(least, bounds.Target(ChoiceOrder.Minimum));
        Assert.Equal(largest, bounds.Target(ChoiceOrder.Maximum));
        Assert.Null(bounds.Target(ChoiceOrder.Direct));
        Assert.Null(bounds.Mark(middle));
        Assert.Equal("minimum", bounds.Mark(least));
        Assert.Equal("maximum", bounds.Mark(largest));
    }

    [Theory]
    [InlineData("Alpha 1 MW", "Beta 2 mW")]
    [InlineData("Восток 18 кг", "Запад 7 г")]
    [InlineData("5 000 г", "500 г")]
    [InlineData("1,234 kg", "1.5 kg")]
    [InlineData("≤ 4 кг", "2 кг")]
    [InlineData("2 – 4 кг", "12 кг")]
    [InlineData("3:12:07 s", "12 s")]
    [InlineData("− 12 °C", "5 °C")]
    [InlineData("10.0", "3.5")]
    [InlineData("1.0e2 kW", "3 kW")]
    [InlineData("A 2 kg", "A 2 kg")]
    [InlineData("A 2 kg", "A 2 kg\n")]
    public void RejectsMixedOrAmbiguousQuantities(string left, string right) =>
        Assert.Null(ChoiceBounds.From([left, right]));

    [Fact]
    public void NoArbitraryTieBreaking()
    {
        Assert.Null(ChoiceBounds.From([]));
        Assert.Null(ChoiceBounds.From(["Alpha 3 ml"]));
        Assert.Null(ChoiceBounds.From(["Alpha 4 ml", Privacy.Hidden + " 2 ml"]));
        var range = ChoiceBounds.From(["Alpha 4 ml", "Beta 4.0 ml", "Gamma 12 ml"])!;
        Assert.Null(range.Target(ChoiceOrder.Minimum));
        Assert.Equal("Gamma 12 ml", range.Target(ChoiceOrder.Maximum));
    }

    [Fact]
    public void ComparisonIsTypedAndRestrictedToAChoice()
    {
        const string row = """
            {"action":"click","order":"minimum","target":"N 4 kW","risk":"low","confirm":false,
             "others":false,"reversible":true,"reason":"Выбрать вариант"}
            """;
        static Plan? Parse(string rows) => Plan.Parse("{\"steps\":[" + rows + "]}");
        Assert.True(Assert.Single(Parse(row)!.Steps).Compared);
        Assert.True(Assert.Single(Parse(row.Replace("click", "select"))!.Steps).Compared);
        Assert.False(Assert.Single(Parse(row.Replace("minimum", "direct"))!.Steps).Compared);
        Assert.Null(Parse(row.Replace("minimum", "guess")));
        Assert.Null(Parse(row.Replace("click", "off")));
        Assert.Null(Parse(row.Replace("\"minimum\"", "null")));
        Assert.Null(Parse(row + "," + row));
    }

    [Fact]
    public void SchemaUsesAnEnumWithoutScreenContents()
    {
        var range = ChoiceBounds.From(["Alpha 4 ml", "Beta 10 ml"])!;
        PlanTool tool = new(ActionKind.Select) { Comparison = range };
        var schema = Plan.ResponseSchema([tool]);
        var properties = schema.GetProperty("properties").GetProperty("steps").GetProperty("items").GetProperty("properties");
        Assert.Equal(["direct", "minimum", "maximum"], properties.GetProperty("order").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("Alpha", schema.GetRawText());
        Assert.DoesNotContain("\"order\"", Plan.ResponseSchema([ActionKind.Select, ActionKind.Click]).GetRawText());

        var prompt = AgentPlan.Input("цель", "", "Alpha 4 ml\nBeta 10 ml", "", [tool]);
        Assert.Contains("minimum", prompt.Instructions);
        Assert.DoesNotContain("Alpha", prompt.Instructions);
        Assert.Equal("Beta 10 ml", range.Target(ChoiceOrder.Maximum));
        Assert.Equal("Alpha 4 ml", range.Target(ChoiceOrder.Minimum));
        Assert.DoesNotContain("Alpha", AgentPlan.Input("цель", "", "", "", [tool]).Data);
    }
}
