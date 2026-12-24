namespace Aeris.Tests;

public class ObservationScopeTests
{
    [Fact]
    public void NamedElementsAreIndependentOfNeighbouringFieldsAndDuplicateRows()
    {
        var labels = new[] { "Участок 19", "Новый макет", "ФИЛЬТР", "фильтр", "Альфа", "Участок 1", "Макет B",
            "Новый макет · Альфа", "8000 ₽", "   ", Privacy.Hidden };
        const string goal = "Покажи новый макет и фильтр в карточке Участок 19";
        var evidence = labels.Distinct(StringComparer.OrdinalIgnoreCase).Where(label => ScreenQuote.Contains(goal, label));
        Assert.Equal(["Участок 19", "Новый макет", "ФИЛЬТР"], evidence);
        Assert.DoesNotContain(labels, label => ScreenQuote.Contains("Создай побольше места", label));
        Assert.DoesNotContain(labels, label => ScreenQuote.Contains("Переключи состояние", label));
    }

    [Theory]
    [InlineData("На экране найди ошибку", true)]
    [InlineData("Что написано в этом окне?", true)]
    [InlineData("Что здесь видно?", true)]
    [InlineData("Сделай окно блокнота чуть пониже", false)]
    [InlineData("Пожалуйста, отключи связь", false)]
    [InlineData("Прибавь громкость", false)]
    [InlineData("Посмотри здесь, но не смотри на экран", false)]
    public void FirstTurnContainsNoWindowData(string request, bool initial)
    {
        AgentPlan.AssertRequest(request);
        if (initial) Assert.True(AccessPlan.Parse("view").HasFlag(TaskAccess.View));
    }

    [Fact]
    public void ReadingAllowsNoSecondActionOrExtraFields()
    {
        const string step = """
            {"action":"read","target":"view","confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Подписи"}
            """;
        static Plan? Parse(string body) => Plan.Parse("{\"steps\":[" + body + "]}");
        Assert.True(Assert.Single(Parse(step)!.Steps).Passive);
        Assert.Null(Parse(step + "," + step));
        foreach (var invalid in new[] { "\"path\":\"ignored\"", "\"target\":\"other\"", "\"complete\":true" })
            Assert.Null(Parse(step.Replace("\"confirm\":", invalid + ",\"confirm\":")));
    }
}
