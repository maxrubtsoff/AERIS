namespace Aeris.Tests;

public class NavigationTests
{
    [Theory]
    [InlineData("Задача 4217", "Задача № 4217 Заказ", true)]
    [InlineData("Задача 4217", "Задача 42170 Заказ", false)]
    [InlineData("Task #4217", "Task #4217", true)]
    [InlineData("Art 721", "Art 721-4 draft", false)]
    [InlineData("Архив C-710", "Архив C-710 синий", true)]
    [InlineData("Архив C-710", "Прочитай «Архив C-710»", false)]
    [InlineData("Ветер", "Ветер [скрыто]", false)]
    [InlineData(" ", "Ряд 12", false)]
    public void SearchStartsAtTheFirstWord(string prefix, string row, bool matches)
    {
        Assert.Equal(matches, new Navigation(ScrollDirection.Down, prefix).Matches(row));
        Assert.False(new Navigation(ScrollDirection.Up).Matches(row));
    }

    [Theory]
    [InlineData("up", false, false, false)]
    [InlineData("down", false, true, false)]
    [InlineData("top", false, false, true)]
    [InlineData("bottom", false, true, true)]
    [InlineData("left", true, false, false)]
    [InlineData("right", true, true, false)]
    [InlineData("leftEdge", true, false, true)]
    [InlineData("rightEdge", true, true, true)]
    public void TypedScroll(string target, bool horizontal, bool forward, bool edge)
    {
        var request = Read("scroll", target, "Секции");
        var query = Assert.IsType<Navigation>(request?.Navigation);
        Assert.Equal(horizontal, query.Horizontal);
        Assert.Equal(forward, query.Forward);
        Assert.Equal(edge, query.Edge);
        Assert.Null(query.Prefix);
        Assert.Equal("Секции", query.Reference);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), request!));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), request!));
    }

    [Theory]
    [InlineData("scroll", "0", "")]
    [InlineData("scroll", "up,down", "")]
    [InlineData("scroll", "next", "")]
    [InlineData("scroll", "up", "passWord")]
    [InlineData("scroll", "up", "Блок\nЭлемент")]
    [InlineData("scroll", "down", @"C:\work.txt")]
    [InlineData("scroll", "right", "[скрыто]")]
    [InlineData("find", "Код 12", "Ключ API")]
    [InlineData("find", "пароль", "Список")]
    [InlineData("find", "!!!", "Список")]
    [InlineData("find", "Код 12", "???")]
    public void RejectsUnknownDirectionOrUnsafeText(string action, string target, string reference) =>
        Assert.Null(Read(action, target, reference));

    [Theory]
    [InlineData("Прокрути вниз на одну страницу и расскажи о строках", true)]
    [InlineData("Смести область и опиши результат.", true)]
    [InlineData("Полистай ниже и прочитай, что видишь.", true)]
    [InlineData("Полистай ниже и перескажи содержимое.", true)]
    [InlineData("Прочитай «смести область» и объясни результат.", false)]
    [InlineData("Можно ли сдвинуть таблицу и посмотреть данные?", false)]
    [InlineData("В этом окне покажи нижнюю часть.", true)]
    [InlineData("Здесь покажи начало перечня.", true)]
    [InlineData("В этом окне расскажи, как перейти вниз.", false)]
    [InlineData("В этом окне не смещай область.", false)]
    [InlineData("В этом окне не смещай область, оставь её как есть.", false)]
    [InlineData("В этом окне прочитай «покажи конец списка».", false)]
    [InlineData("В этом окне без действий покажи конец списка.", false)]
    [InlineData("Здесь покажи как прокрутить, ничего не делай.", false)]
    public void BrowsingKeepsTheBoundaryOfTheRequest(string goal, bool allowed)
    {
        AgentPlan.AssertRequest(goal);
        var action = Read("scroll", "bottom", "")!;
        Assert.False(AccessPlan.Permits(TaskAccess.View, action));
        if (allowed) Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), action));
    }

    [Fact]
    public void CanChooseAnotherAreaAfterNoMovement()
    {
        var first = Read("find", "Код 52", "Архив")!;
        var second = Read("find", "Код 52", "Текущие")!;
        Assert.Equal("Код 52", first.Navigation!.Prefix);
        Assert.Equal(ScrollDirection.Down, first.Navigation.Direction);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), first));
        Assert.NotEqual("Подмена", first.Navigation.Prefix);
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(first, "one"));
        Assert.False(progress.TryStart(Read("find", "Код 52", "архив")!, "one"));
        Assert.True(progress.TryStart(second, "one"));
        var unnamed = Read("scroll", "down", null, true);
        Assert.NotNull(unnamed?.Navigation);
        Assert.Null(unnamed.Navigation.Reference);
        Assert.Null(Read("scroll", "down", null, false));
    }

    static Step? Read(string action, string target, string? reference, bool constrained = false)
    {
        var item = new { action, target, reference, risk = "low", confirm = false, reversible = true,
            others = false, reason = "Перемещение области просмотра" };
        var json = System.Text.Json.JsonSerializer.Serialize(new { steps = new[] { item } });
        return Plan.Parse(json, constrained)?.Steps.Single();
    }
}
