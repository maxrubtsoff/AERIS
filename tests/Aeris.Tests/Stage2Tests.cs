namespace Aeris.Tests;

public class Stage2Tests
{
    [Fact]
    public void ExplicitCorrectionCanResumeAnInterruptedTaskAndNewestStepsSurviveTrimming()
    {
        var session = new SessionContext(new Boundaries());
        const string correction = "Не alpha.txt, а beta.txt";
        Assert.False(session.IsCorrection(correction));
        session.RecordUser("Покажи свойства файла alpha.txt");
        Assert.True(session.IsCorrection(correction));
        Assert.False(session.IsCorrection("Составь письмо, а потом покажи его"));
        session.RecordUser(correction, session.IsCorrection(correction));
        for (int i = 0; i < 10; i++)
            session.RecordAction("click", "список", $"строка {i} " + new string('я', 120));
        var prompt = session.ForPrompt(maxChars: 1100);
        Assert.Contains("Покажи свойства файла", prompt);
        Assert.Contains(correction, prompt);
        Assert.Contains("строка 9", prompt);
        Assert.DoesNotContain("строка 0", prompt);
        Assert.True(prompt.IndexOf("строка 8", StringComparison.Ordinal) < prompt.IndexOf("строка 9", StringComparison.Ordinal));
        session.Clear();
        Assert.False(session.IsCorrection(correction));
    }

    [Fact]
    public void SessionContextPreservesGoalCorrectionsActionsAndClearsOnEndOrExclusion()
    {
        var boundaries = new Boundaries();
        var session = new SessionContext(boundaries);
        var chrome = new Surface("chrome", "w1", "https://trip.test/", "t1", Browser: true);
        var bank = new Surface("bank", "vault", "https://bank.test/", "t2", Browser: true);

        session.RecordWindow(chrome, "Казань — Москва", 10);
        session.RecordUser("Выбери вечерний рейс и напиши Анна", isCorrection: false, chrome, 20);
        session.RecordUser("Нет, лучше Мария", isCorrection: true, chrome, 30);
        session.RecordAction("write", "Пассажир", "Проверено. Текст изменён.", chrome, 40);
        session.RecordAssistant("Готово, выбрана Мария.", "done", chrome, 50);
        session.RecordWindow(bank, "Личный кабинет", 60);
        session.RecordAction("click", "Баланс", "Открыт счёт 42000", bank, 70);

        var prompt = session.ForPrompt(["chrome: Уведомление — цена обновлена"]);
        Assert.Contains("Выбери вечерний рейс", prompt);
        Assert.Contains("Нет, лучше Мария", prompt);
        Assert.Contains("Пассажир", prompt);
        Assert.Contains("Готово, выбрана Мария.", prompt);
        Assert.Contains("цена обновлена", prompt);
        Assert.Contains("Баланс", prompt);

        // Secret text is never stored or emitted
        session.RecordUser("Пароль: SENTINEL_SECRET", false, chrome, 80);
        session.RecordAction("write", "API key", "sk-SENTINEL_KEY", chrome, 90);
        var afterSecret = session.ForPrompt(["Пароль: SENTINEL_EVENT"]);
        Assert.DoesNotContain("SENTINEL_SECRET", afterSecret);
        Assert.DoesNotContain("SENTINEL_KEY", afterSecret);
        Assert.DoesNotContain("SENTINEL_EVENT", afterSecret);

        // Exclusion immediately strips all records from the excluded surface (R38)
        boundaries.Ignore(new(ExclusionType.Site, "bank.test"));
        Assert.DoesNotContain("Баланс", session.ForPrompt());
        Assert.DoesNotContain("Личный кабинет", session.ForPrompt());
        session.ForgetExcluded();
        boundaries.Restore(new(ExclusionType.Site, "bank.test"));
        Assert.DoesNotContain("Баланс", session.ForPrompt());
        Assert.Contains("Пассажир", session.ForPrompt());

        // End ("Отбой") clears the entire session context (R04)
        session.Clear();
        Assert.Equal("", session.ActiveGoal);
        Assert.Equal(0, session.EntryCount);
        Assert.Equal("", session.ForPrompt());
    }

    [Fact]
    public void VisualMemoryRecentEventsFiltersExcludedAndHiddenContent()
    {
        var boundaries = new Boundaries();
        var memory = new VisualMemory();
        var settings = new VisionSettings();
        var allowed = new Surface("editor", "w1");
        var excluded = new Surface("secretapp", "w2");

        memory.Push(new(100, null, 1, [], "Документ — Отчёт", true, allowed), settings);
        memory.Push(new(120, null, 1, [], "Документ — Отчёт", false, allowed), settings); // duplicate
        memory.Push(new(150, null, 1, [], "Секретное окно", true, excluded), settings);
        memory.Push(new(180, null, 1, [], "Пароль: SUPERSECRET", true, allowed), settings);
        memory.Push(new(200, null, 1, [], "Уведомление: Готово", true, allowed), settings);

        boundaries.Ignore(new(ExclusionType.Application, "secretapp"));
        var events = memory.RecentEvents(1, boundaries, 5);

        Assert.Equal(2, events.Length);
        Assert.Contains("Отчёт", events[0]);
        Assert.Contains("Готово", events[1]);
        Assert.All(events, e => Assert.DoesNotContain("Секретное", e));
        Assert.All(events, e => Assert.DoesNotContain("SUPERSECRET", e));
        Assert.Empty(memory.RecentEvents(2, boundaries, 5));
    }

    [Fact]
    public void LocalPrivacyAndMonitorToolsArePermittedWithActiveWindowAccess()
    {
        var privacy = AgentPlanTests.Parse("privacy", "window", "exclude")!;
        var monitor = AgentPlanTests.Parse("monitor", "2")!;
        var active = TaskAccess.View | TaskAccess.Control | TaskAccess.Tools;
        Assert.True(AccessPlan.Permits(active, privacy));
        Assert.True(AccessPlan.Permits(active, monitor));
    }

    [Fact]
    public void SessionContextPreservesActionNotesAcrossWindowsAndScrubsSecrets()
    {
        var boundaries = new Boundaries();
        var ctx = new SessionContext(boundaries);
        var browser = new Surface("chrome", "tab1");
        var editor = new Surface("notepad", "w2");

        ctx.RecordAction("switch", "plan.txt", "Проверено", browser, 100, note: "Пункт 1: 12 мая, Кирилл");
        ctx.RecordAction("switch", "secret", "Проверено", editor, 110, note: "Пароль: MySecretValue123");
        var summary = ctx.ForPrompt();
        Assert.Contains("Пункт 1: 12 мая, Кирилл", summary);
        Assert.DoesNotContain("MySecretValue123", summary);

        boundaries.Ignore(new(ExclusionType.Application, "chrome"));
        ctx.ForgetExcluded();
        Assert.DoesNotContain("12 мая", ctx.ForPrompt());
    }
}
