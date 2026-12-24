namespace Aeris.Tests;

public class StatusEvidenceTests
{
    [Fact]
    public void ExpectedVisibleStatusMustBeNewAndUnambiguous()
    {
        const string prefix = "Готово";
        string[] old = ["Готово · Север"];
        Assert.Equal("Готово · Юг", StatusEvidence.Confirm(prefix, old, ["Готово · Юг"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, old));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["ГОТОВО — Север"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["Готово · Юг", "Готово · Запад"]));
        Assert.Equal("Готово · Юг", StatusEvidence.Confirm(prefix, old, ["Готово · Юг", "Готово · Юг"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["Готово · 45", "Готово · -45"]));
        Assert.Null(StatusEvidence.Confirm("Разница 45", [], ["Разница -45"]));
        Assert.Null(StatusEvidence.Confirm("Участки 3–4", [], ["Участки 3,4"]));
        Assert.Equal("Разница −45", StatusEvidence.Confirm("Разница −45", [], ["Разница −45"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["Готово не всё"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["Не готово"]));
        Assert.Null(StatusEvidence.Confirm("", old, ["Готово"]));
        Assert.Null(StatusEvidence.Confirm(prefix, old, ["Готово · Пароль: SECRET_VALUE"]));
        Assert.Null(StatusEvidence.Confirm("Путь 34", [], ["Путь 348"]));
        Assert.Equal("Вид обновлён", StatusEvidence.Confirm("Вид обновлен", [], ["Вид обновлён"]));
    }

    [Fact]
    public void NoExpectedOutcomeOnlyReportsActualChanges()
    {
        var changed = StatusEvidence.Changes(["Старт"], ["СТАРТ", "Готово", "готово!", "Пароль: SECRET_VALUE"]);
        Assert.Equal(["Готово"], changed);
        string[] labels = ["СТАРТ", "Готово", "готово!", "Пароль: SECRET_VALUE", "Подготовлен", "и"];
        Assert.Equal(["Подготовлен"], StatusEvidence.Candidates("Жду сообщения «Подготовлен»", ["Старт"], labels));
    }

    [Fact]
    public void IntermediateAndUnrelatedMarkersAreNotSuggestedForCompletion()
    {
        string[] changed = ["Начало", "Позиция 3", "Вид обновлён", "Разница 45", "Документ 27"];
        const string goal = "В начале было «Начало», сделай до отметки «Вид обновлен». Разница 450, документ 275.";
        Assert.Equal(["Вид обновлён"], StatusEvidence.Candidates(goal, ["Начало"], changed));
        Assert.Empty(StatusEvidence.Candidates("Жду статуса «Разница -45»", [], changed));
        Assert.Empty(StatusEvidence.Candidates("Продолжай работу.", [], changed));
        Assert.Contains("Позиция 3", StatusEvidence.Changes([], changed));
    }
}
