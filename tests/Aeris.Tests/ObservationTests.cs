using System.Text.Json;

namespace Aeris.Tests;

public class ObservationTests
{
    static string Request(string target, string value = "visible", bool confirm = false, string expect = "")
    {
        var step = new { action = "watch", target, value, expect, risk = "low", confirm, reversible = true,
            others = false, reason = "Только локальная проверка" };
        return JsonSerializer.Serialize(new { steps = new[] { step } });
    }

    [Theory]
    [InlineData("visible")]
    [InlineData("enabled")]
    [InlineData("selected")]
    [InlineData("checked")]
    [InlineData("unchecked")]
    public void TheUserNamesTheObservation(string state)
    {
        var step = Assert.Single(Plan.Parse(Request("Узел 98", state))!.Steps);
        Assert.True(step.Passive);
        Assert.Equal(state, step.Watch!.Value.ToString().ToLowerInvariant());
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("history"), step));
        Assert.True(ScreenQuote.Contains("Скажи, когда увидишь здесь «узел 98».", step.Target));
        Assert.False(ScreenQuote.Contains("Проверь здесь узел 980.", step.Target));
    }

    [Fact]
    public void SchemaAdvertisesOnlyNamedObservationStates()
    {
        var items = Plan.ResponseSchema([ActionKind.Watch]).GetProperty("properties").GetProperty("steps").GetProperty("items");
        var fields = items.GetProperty("properties");
        var allowed = fields.GetProperty("value").GetProperty("enum").EnumerateArray().Select(e => e.GetString());
        Assert.Equal(["visible", "enabled", "selected", "checked", "unchecked"], allowed);
        Assert.False(fields.TryGetProperty("expect", out _));
        Assert.Contains("watch", AgentPlan.Prompt("цель", "", "подпись", "", [ActionKind.Watch]));
        Assert.DoesNotContain("watch", AgentPlan.Prompt("цель", "", "подпись", "", [ActionKind.Answer]));
    }

    [Fact]
    public void WaitCannotCarryAnotherActionOrOverrideRisk()
    {
        string json = Request("Секция");
        Assert.Null(Plan.Parse(json.Replace("visible", "press")));
        Assert.Null(Plan.Parse(Request("Надпись", expect: "Ввод")));
        Assert.Null(Plan.Parse(Request("Пароль")));
        Assert.Null(Plan.Parse(Request("Раздел\nстрока")));
        using var document = JsonDocument.Parse(json);
        var action = document.RootElement.GetProperty("steps")[0];
        Assert.Null(Plan.Parse(JsonSerializer.Serialize(new { steps = new[] { action, action } })));
        var unsafeStep = Assert.Single(Plan.Parse(Request("Секция", confirm: true))!.Steps);
        Assert.False(AccessPlan.Permits(TaskAccess.View, unsafeStep));
        var exact = Assert.Single(Plan.Parse(Request("Баланс 3,50"))!.Steps);
        Assert.False(ScreenQuote.Contains("Баланс 3,504", exact.Target));
        Assert.True(ScreenQuote.Contains("Баланс 3,50", exact.Target));
    }
}
