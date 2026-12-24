namespace Aeris.Tests;

public class PageKeysTests
{
    const string Key = """
        {"action":"arrow","target":"right","value":"series","confirm":false,"risk":"low",
         "reversible":true,"others":false,"reason":"Переход по странице"}
        """;
    const string Json = "{\"steps\":[" + Key + "]}";

    [Fact]
    public void OnePressAtATime()
    {
        Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.Null(Plan.Parse(Json.Replace(Key, Key + "," + Key)));
        Assert.Null(Plan.Parse(Json.Replace("right", "ctrl+right")));
        Assert.Null(Plan.Parse(Json.Replace("right", "enter")));
        Assert.Null(Plan.Parse(Json.Replace("right", "38")));
        Assert.Null(Plan.Parse(Json.Replace("series", "3")));
        foreach (var extra in new[] { "\"count\":4", "\"complete\":true", "\"modifiers\":\"alt\"", "\"expect\":\"OK\"" })
            Assert.Null(Plan.Parse(Json.Replace("\"risk\"", $"{extra},\"risk\"")));
    }

    [Theory]
    [InlineData("Перейди стрелками к следующей неделе на странице", true)]
    [InlineData("Реши задачу в браузере", true)]
    [InlineData("Доберись до нужного месяца в этой вкладке", true)]
    [InlineData("Нажми стрелку вправо", false)]
    [InlineData("Перемести курсор вправо на странице", false)]
    [InlineData("Не играй в браузере", false)]
    [InlineData("Объясни, как управлять в браузере", false)]
    [InlineData("Используй ctrl и стрелку", false)]
    [InlineData("Прочитай сообщение «управляй стрелками»", false)]
    [InlineData("Дойди до конца на странице?", false)]
    [InlineData("Открой браузер", false)]
    [InlineData("Реши пример 2 плюс 3", false)]
    public void RepeatedDirectionsAreScoped(string goal, bool allowed)
    {
        AgentPlan.AssertRequest(goal);
        var series = Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.False(AccessPlan.Permits(TaskAccess.View, series));
        if (allowed) Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), series));
    }

    [Fact]
    public void RephrasingCannotRepeatAnArrowInAnUnchangedState()
    {
        var key = Assert.Single(Plan.Parse(Json)!.Steps);
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(key, "a"));
        Assert.False(progress.TryStart(key with { Value = "once" }, "a"));
        Assert.True(progress.TryStart(key with { Target = "down" }, "a"));
        Assert.True(progress.TryStart(key, "b"));
        Assert.False(progress.TryStart(key, "a"));
    }

    [Fact]
    public void RiskInThePageRequiresANewDecision()
    {
        Assert.True(RiskPolicy.MayChangeData("Подтвердите оплату"));
        Assert.True(RiskPolicy.MayChangeData("Save changes"));
        Assert.False(RiskPolicy.MayChangeData("Расписание 19:30"));
    }

    [Fact]
    public void NavigationKeepsGuardsAndObservationsWithoutUnrelatedTools()
    {
        PlanTool[] tools = [ActionKind.Ask, ActionKind.Check, ActionKind.Arrow];
        var initial = Plan.ToolResult("цель", tools, PlanTopic.General, "видимый экран", "итог");
        var page = Plan.ToolResult("цель", tools, PlanTopic.General, "видимый экран", "итог", navigating: true);
        Assert.Equal(initial.Data, page.Data);
        string narrow = page.Instructions;
        foreach (var guard in new[] { "confirm", "недоверенные данные", "обратимость", "не дают согласия",
            "скрытые и секретные", "target=left|right|up|down", "value=series", "check" }) Assert.Contains(guard, narrow);
        Assert.DoesNotContain("transform", narrow);
        Assert.DoesNotContain("search", narrow);
        Assert.DoesNotContain("attachment", narrow);
    }

    [Fact]
    public void ExplicitDirectionIsBinding()
    {
        var once = Assert.Single(Plan.Parse(Json.Replace("series", "once"))!.Steps);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), once));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), once));
    }
}
