namespace Aeris.Tests;

public class MouseTests
{
    const string Row = """
        {"action":"mouse","target":"Панель 39","value":"double","risk":"low","confirm":false,
         "reversible":true,"others":false,"reason":"Вызвать действие элемента","complete":true}
        """;

    static Step? Read(string row) => Plan.Parse("{\"steps\":[" + row + "]}")?.Steps.SingleOrDefault();

    [Theory]
    [InlineData("hover")]
    [InlineData("context")]
    [InlineData("double")]
    public void NamedMouseActionHasNoCoordinatesOrRepeatCount(string value)
    {
        string row = Row.Replace("double", value);
        var step = Read(row)!;
        Assert.Equal(value, step.Mouse?.ToString().ToLowerInvariant());
        Assert.False(step.Passive);
        foreach (var extra in new[] { "\"x\":50", "\"y\":50", "\"count\":2", "\"reference\":\"w3\"",
            "\"pixels\":7", "\"amount\":2", "\"button\":\"left\"", "\"path\":\"other\"" })
            Assert.Null(Read(row.Insert(1, extra + ",")));
        Assert.Null(Read(row.Replace("Панель 39", "")));
        Assert.Null(Read(row.Replace("Панель 39", @"Кнопка\nОкно")));
        Assert.Null(Read(row.Replace("Панель 39", "Пароль: маркер")));
        Assert.Null(Read(row.Replace("true}", "false}") + "," + row));
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        foreach (var label in new[] { "Отправить", "Удалить" })
            Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), step with { Target = label }));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), step with { Mouse = null }));
    }

    [Fact]
    public void ExpectedResultIsOnlyForTheDefaultAction()
    {
        string expected = Row.Insert(1, "\"expect\":\"Открыто\",");
        Assert.Equal("Открыто", Read(expected)!.Expect);
        Assert.Null(Read(expected.Replace("double", "hover")));
        Assert.Null(Read(expected.Replace("double", "context")));
        Assert.Null(Read(Row.Replace("double", "drag")));
        Assert.Null(Read(Row.Replace("double", "2")));
        Assert.Null(Read(Row.Replace("double", "click")));
        Assert.Contains("hover|context|double", AgentPlan.Prompt("", "", "", "", [ActionKind.Mouse]));
        Assert.DoesNotContain("hover|context|double", AgentPlan.Prompt("", "", "", "", [ActionKind.Gesture]));
    }
}
