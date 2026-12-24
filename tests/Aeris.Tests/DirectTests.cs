namespace Aeris.Tests;

public class DirectTests
{
    [Theory]
    [InlineData("Воспроизвести", Effect.Media)]
    [InlineData("Preview canvas", Effect.Open)]
    [InlineData("Открыть диаграмму", Effect.Open)]
    [InlineData("Списать", Effect.Press)]
    [InlineData("Скрыть резервную копию", Effect.Press)]
    public void PresentationOnlyClassifiesRisk(string title, Effect effect)
    {
        Assert.Equal(effect, RiskPolicy.Presentation(title));
        var op = new Operation(new("work", "1"), effect, "id", "rev", title, "", "предоставить доступ");
        Assert.True(RiskPolicy.Review(op).RequiresConsent);
    }

    [Theory]
    [InlineData(Effect.Select)]
    [InlineData(Effect.Open)]
    [InlineData(Effect.Media)]
    public void SideEffectsNeedConsent(Effect effect)
    {
        var safe = new Operation(new("work", "1"), effect, "id", "rev", "Трек", "", "Просмотр");
        Assert.False(RiskPolicy.Review(safe).RequiresConsent);
        Assert.True(RiskPolicy.Review(safe with { Evidence = "Оплатить" }).RequiresConsent);
        Assert.True(RiskPolicy.Review(safe with { Model = new(Risk.Low, false, false, true, "Общая очередь") }).RequiresConsent);
    }
}
