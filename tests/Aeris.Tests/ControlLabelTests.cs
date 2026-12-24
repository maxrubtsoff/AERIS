namespace Aeris.Tests;

public class ControlLabelTests
{
    [Theory]
    [InlineData("Яндекс Почту", "Яндекс.Почта")]
    [InlineData("Главную страницу", "Главная страница")]
    [InlineData("Синюю линию", "Синяя линия")]
    [InlineData("Карту 28", "Карта 27")]
    public void GoalAndVisibleLabelRemainIndependent(string spoken, string shown)
    {
        var request = AgentPlan.Input(spoken, "", shown, "", [ActionKind.Point]);
        var data = System.Text.Json.JsonElement.Parse(request.Data);
        Assert.Equal(spoken, data.GetProperty("request").GetString());
        Assert.Equal(shown, data.GetProperty("screen").GetString());
        Assert.DoesNotContain(shown, request.Instructions);
    }
}
