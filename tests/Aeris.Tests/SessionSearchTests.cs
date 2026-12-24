namespace Aeris.Tests;

public class SessionSearchTests
{
    static Conversation LongHistory(Boundaries rules, Surface source)
    {
        var history = new Conversation(rules);
        for (int i = 0; i < 160; i++)
            history.Remember(Speaker.Result, $"Деталь этапа {i} с локальным комментарием об испытаниях.");
        history.Remember(Speaker.User, "Серебристый автомобиль припаркован возле театра.", source);
        for (int i = 0; i < 160; i++)
            history.Remember(Speaker.Result, $"Обновление строки {i} с полной проверкой.");
        history.Remember(Speaker.User, "Дальше обсудим другое.");
        return history;
    }

    [Fact]
    public void ShortHistoryIsCompleteWithoutAnIndex()
    {
        var history = new Conversation(new Boundaries());
        history.Remember(Speaker.User, "Обсудим доставку.");
        history.Remember(Speaker.Assistant, "Посылка в пути.");
        Assert.Empty(history.ForSearch().Records);
        Assert.Equal("User | Обсудим доставку.\nAssistant | Посылка в пути.\n", history.ForModel("почта"));
        for (int i = 0; i < 80; i++)
            history.Remember(Speaker.Result, $"Обновление строки {i} с полной проверкой.");
        var warm = history.ForSearch();
        Assert.False(warm.Summarize);
        Assert.Equal(history.Count, warm.Records.Length);
    }

    [Fact]
    public void CanOnlyEmphasizeAuthorizedTurnsFromThisSession()
    {
        var rules = new Boundaries();
        Surface source = new("test", "window");
        var history = LongHistory(rules, source);
        const string query = "Где оставил машину?";
        var (records, summarize) = history.ForSearch();
        Assert.True(summarize);
        var hit = records.Single(t => t.Source == source);
        string Ranked() => history.ForModel(query, related: [hit]);
        Assert.DoesNotContain("театра", history.ForModel(query));
        Assert.DoesNotContain("театра", history.ForModel(query, related: [hit with { }]));
        Assert.Contains("театра", Ranked());
        Assert.DoesNotContain("театра", history.ForModel("Где машина 379?", related: [hit]));
        Assert.True(Ranked().Length <= Conversation.ModelBudget);
        rules.Ignore(new(ExclusionType.Window, "window"));
        Assert.DoesNotContain("театра", Ranked());
        Assert.DoesNotContain(hit, history.ForSearch().Records);
        history.Clear();
        rules.End();
        Assert.Empty(history.ForSearch().Records);
        Assert.Empty(Ranked());
        var next = LongHistory(rules, source);
        Assert.DoesNotContain("театра", next.ForModel(query, related: [hit]));
    }
}
