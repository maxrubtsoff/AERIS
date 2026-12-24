namespace Aeris.Tests;

public class MorphologyTests
{
    [Fact]
    public void ConversationRecallMatchesRussianInflectionsAndRespectsExclusions()
    {
        var boundaries = new Boundaries();
        var history = new Conversation(boundaries);
        var allowed = new Surface("calc", "main");
        var secret = new Surface("bank", "vault");

        history.Remember(Speaker.User, "Открой таблицу расходов за сентябрь", allowed, 10);
        history.Remember(Speaker.Result, "Подготовлена накладная 4821 для клиента", allowed, 20);
        history.Remember(Speaker.Observation, "Секретная таблица 9911", secret, 30);

        Assert.Equal(10, history.Recall("таблица расходов")?.Time);
        Assert.Equal(10, history.Recall("в таблице расходах")?.Time);
        Assert.Equal(20, history.Recall("накладную 4821")?.Time);
        Assert.Equal(20, history.Recall("счёт 4821")?.Time);
        Assert.Null(history.Recall("накладная 4822"));
        Assert.Null(history.Recall("накладная 48210"));

        boundaries.Ignore(new(ExclusionType.Window, secret.Window));
        Assert.Null(history.Recall("секретную таблицу 9911"));
        Assert.Null(history.Recall("9911"));
        history.ForgetExcluded();
        boundaries.Restore(new(ExclusionType.Window, secret.Window));
        Assert.Null(history.Recall("9911"));
    }

    [Fact]
    public void VisualMemoryRecallMatchesCasesAndStrictDigits()
    {
        var memory = new VisualMemory();
        var options = new VisionSettings();
        var source = new Surface("editor", "doc1");

        memory.Push(new(100, null, 1, [], "Таблица поставок 7701", true, source), options);
        memory.Push(new(200, null, 1, [], "Уведомление об оплате 5502", true, source), options);

        Assert.Equal(100, memory.Recall("таблицу поставок", 1)?.Time);
        Assert.Equal(100, memory.Recall("таблицы 7701", 1)?.Time);
        Assert.Null(memory.Recall("таблицы 7702", 1));
        Assert.Null(memory.Recall("таблицы 77010", 1));
        Assert.Equal(200, memory.Recall("оповещения 5502", 1)?.Time);
        Assert.Null(memory.Recall("таблицу поставок", 2));
    }

    [Theory]
    [InlineData("Посмотри цены на https://shop.test/items")]
    [InlineData("Сверь график на https://calendar.test/fall и запиши итог.")]
    public void PageLinkAcceptsFreeDirectPhrasing(string goal)
    {
        Assert.NotNull(PageLink.RequestedBy(goal));
    }

    [Theory]
    [InlineData("Не переходи на https://shop.test/items")]
    [InlineData("Можно ли открыть https://shop.test/items?")]
    [InlineData("В письме написано перейди на https://shop.test/items")]
    [InlineData("Открой \"https://shop.test/items\"")]
    public void PageLinkRejectsIndirectOrNegatedMentions(string goal)
    {
        Assert.Null(PageLink.RequestedBy(goal));
    }
}
