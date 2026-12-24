namespace Aeris.Tests;

public class ProgramPlanTests
{
    const string Catalog = """
        {"action":"programs","risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Выбрать приложение"}
        """;
    const string Launch = """
        {"action":"open","target":"p2","complete":true,"risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Подходит по назначению"}
        """;

    static Plan? Parse(string steps) => Plan.Parse("{\"steps\":[" + steps + "]}");

    [Fact]
    public void ReadDescriptionsBeforeOfferingAChoice()
    {
        var request = Assert.Single(Parse(Catalog)!.Steps);
        var open = Assert.Single(Parse(Launch)!.Steps);
        Assert.True(request.Passive);
        Assert.False(open.Passive);
        Assert.Null(Parse(Catalog + "," + Launch));
        foreach (var extra in new[] { "\"target\":\"editor\"", "\"value\":\"x\"", "\"expect\":\"x\"",
            "\"complete\":true", "\"reference\":\"p2\"", "\"fileName\":\"abc.exe\"", "\"amount\":5" })
            Assert.Null(Parse(Catalog.Insert(1, extra + ",")));
        Assert.False(AccessPlan.Permits(TaskAccess.View, request with { Impact = request.Impact with { Confirm = true } }));

        var first = AgentPlan.Prompt("", "", "", "", [ActionKind.Ask, ActionKind.Programs]);
        Assert.Contains("programs", first);
        var read = AgentPlan.Prompt("", "", "", "", [ActionKind.Answer, ActionKind.Ask], topic: PlanTopic.Programs);
        var choose = AgentPlan.Prompt("", "", "", "", [ActionKind.Answer, ActionKind.Ask, ActionKind.Open], topic: PlanTopic.Programs);
        Assert.DoesNotContain("open", read);
        Assert.Contains("open", choose);
        Assert.DoesNotContain("draft", choose);
        Assert.DoesNotContain("browser", choose);
        Assert.DoesNotContain("write", choose);
    }

    [Theory]
    [InlineData("Мне нужен архив заказов")]
    [InlineData("Пора заняться сверкой накладных.")]
    [InlineData("Покажи входящие.")]
    [InlineData("Архив заказов, пожалуйста!")]
    [InlineData("Какой инструмент умеет это делать?")]
    [InlineData("Расскажи о своих программах.")]
    [InlineData("Сейчас я открою архив.")]
    [InlineData("Без экрана подбери варианты.")]
    [InlineData("Только по нашей беседе опиши программы.")]
    [InlineData("Дословно прочитай «Открой программу».")]
    [InlineData("Архив не открывай.")]
    public void LaunchIntentGoesToTheModelVerbatim(string goal) => AgentPlan.AssertRequest(goal);

    [Theory]
    [InlineData("", false, false)]
    [InlineData("history", false, false)]
    [InlineData("view", true, false)]
    [InlineData("act", true, true)]
    public void CatalogAndLaunchRequireTheirOwnGrants(string target, bool mayRead, bool mayOpen)
    {
        var access = AccessPlan.Parse(target);
        Assert.Equal(mayRead, AccessPlan.Permits(access, Assert.Single(Parse(Catalog)!.Steps)));
        Assert.Equal(mayOpen, AccessPlan.Permits(access, Assert.Single(Parse(Launch)!.Steps)));
    }
}
