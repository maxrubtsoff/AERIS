namespace Aeris.Tests;

public class PrivacyTests
{
    [Theory]
    [InlineData("Кухня 🧑‍🍳 и поле 🏳️‍🌈")]
    [InlineData("Семья 👨‍👩‍👦")]
    [InlineData("Доклад 👩🏾‍🔬")]
    public void PreserveVisibleCompoundSymbolsOnlyAfterSanitization(string line)
    {
        Assert.Equal(line, Privacy.Clean(line));
        Assert.DoesNotContain("SENTINEL", Privacy.Clean(line + "\nПа\u200dроль: SENTINEL"));
        Assert.DoesNotContain("SENTINEL", Privacy.Clean(line + "\nAPI\u200b key: SENTINEL"));
        Assert.DoesNotContain('\u200b', Privacy.Clean(line + "\u200b"));
        Assert.Equal("abc", Privacy.Clean("a\u200dbc"));
        Assert.Equal("x🌕", Privacy.Clean("x\u200d🌕"));
        Assert.Equal("🌕", Privacy.Clean("\u200d🌕\u200d"));
    }

    [Fact]
    public void RecheckingMaskedContextPreservesPunctuationAndFindsHiddenMarkers()
    {
        const string displayed = "№ 17…\n[скрыто]\nГотово…";
        Assert.Equal(displayed, Privacy.Clean(displayed));
        Assert.Equal("[скрыто] [скрыто]", Privacy.Clean("[скрыто] ［скрыто］"));
        Assert.DoesNotContain("SENTINEL", Privacy.Clean(displayed + "\nСекретный ключ: SENTINEL"));
    }

    [Fact]
    public void MaskingAndExcerptsShareOneBudget()
    {
        var history = new Conversation(new Boundaries());
        var line = string.Concat(Enumerable.Repeat("🟢 № 21…", 70));
        history.Remember(Speaker.User, line + " срок продления 7155 " + line);
        history.Remember(Speaker.Assistant, "Срок 7155.\nПароль: SENTINEL");
        history.Remember(Speaker.Correction, "Поправка 7155 " + line);
        history.Remember(Speaker.Result, "Итог 7155 " + line);
        int full = history.ForModel("Срок продления 7155", 10000).Length;
        foreach (int limit in Enumerable.Range(0, 170).Select(i => 256 + i * 11).Append(full))
        {
            string prompt = Privacy.Clean(history.ForModel("Срок продления 7155", limit));
            Assert.InRange(prompt.Length, 28, limit);
            Assert.DoesNotContain("SENTINEL", prompt);
            Assert.Contains("7155", prompt);
        }
    }

    [Fact]
    public void SearchKeepsTheMiddleOfALongTurnAndTheEndOfACorrection()
    {
        var history = new Conversation(new Boundaries());
        var filler = string.Concat(Enumerable.Repeat("Обычная строка раздела. ", 210));
        history.Remember(Speaker.User, $"Первый договор 7228. {filler}Срок продления 19 августа. {filler}Конец.");
        history.Remember(Speaker.Assistant, "Первый договор 7228. Срок продления уточните.");
        history.Remember(Speaker.Correction, $"Вместо первого выбери второй договор. {filler}Текущий — Парус.");
        for (int i = 0; i < 80; i++) history.Remember(Speaker.Result, $"Выполнено действие {i}.");
        var prompt = history.ForModel("Срок продления первого контракта 7228", 2400);
        Assert.Contains("19 августа", prompt);
        Assert.Contains("Текущий — Парус", prompt);
        Assert.Contains("действие 79", prompt);
        Assert.True(prompt.Length <= 2400);
        var quote = history.UserReference("первый контракт 7228 срок продления");
        Assert.Contains("19 августа", quote);
        Assert.DoesNotContain("уточните", quote);
        Assert.Null(history.UserReference("первый договор 7229"));
        Assert.Null(history.UserReference("действие 79"));
        history.Clear();
        Assert.Null(history.UserReference("7228"));
    }

    [Fact]
    public void AnyContextBudgetProducesValidUtf16()
    {
        var history = new Conversation(new Boundaries());
        var row = string.Concat(Enumerable.Repeat("🟢", 300));
        history.Remember(Speaker.User, row + " договор " + row + " срок продления " + row);
        history.Remember(Speaker.Correction, row);
        var utf8 = new System.Text.UTF8Encoding(false, true);
        foreach (int limit in Enumerable.Range(256, 200))
        {
            var prompt = history.ForModel("Срок договора", limit);
            Assert.InRange(prompt.Length, 28, limit);
            Assert.Equal(prompt, utf8.GetString(utf8.GetBytes(prompt)));
        }
    }

    [Fact]
    public void ExclusionsRebuildTheTermIndexAndClearDropsEveryAssociation()
    {
        var boundaries = new Boundaries();
        var history = new Conversation(boundaries);
        var denied = new Surface("shop", "left");
        var rule = new Exclusion(ExclusionType.Window, denied.Window);
        history.Remember(Speaker.User, "Договор 54 Север", time: 12);
        history.Remember(Speaker.Observation, "Лист 785 закрыт", denied, 50);
        history.Remember(Speaker.Result, "Порт 8767", time: 51);
        history.Remember(Speaker.Assistant, "Договор 88 Юг", time: 53);
        Assert.Equal(12, history.Recall("договор", onlyUser: true)?.Time);
        Assert.Equal(53, history.Recall("договор")?.Time);
        boundaries.Ignore(rule);
        Assert.Null(history.Recall("785"));
        history.ForgetExcluded();
        boundaries.Restore(rule);
        Assert.Null(history.Recall("785"));
        Assert.Equal(51, history.Recall("8767")?.Time);
        Assert.DoesNotContain("закрыт", history.ForModel("лист"));
        history.Clear();
        history.Remember(Speaker.Correction, "Новый адрес");
        Assert.Null(history.Recall("порт"));
        Assert.Null(history.Recall("договор"));
        Assert.Equal("Новый адрес", history.Recall("адрес", onlyUser: true)!.Text);
    }

    [Theory]
    [InlineData("Пароль: SENTINEL")]
    [InlineData("Secret key = SENTINEL")]
    [InlineData("Секретный ключ SENTINEL")]
    [InlineData("Токен SENTINEL")]
    [InlineData("Р/с SENTINEL")]
    [InlineData("БИК: SENTINEL")]
    [InlineData("Авторизация Bearer SENTINEL")]
    [InlineData("sk-SENTINEL")]
    [InlineData("https://example.test/a?token=SENTINEL")]
    [InlineData("Па\u200bроль: SENTINEL")]
    [InlineData("Банковские реквизиты SENTINEL")]
    [InlineData("Реквизиты: SENTINEL")]
    [InlineData("Реквизиты:\r\n SENTINEL")]
    [InlineData("Пароль:\n\nSENTINEL")]
    [InlineData("access_key: SENTINEL")]
    [InlineData("bank account = SENTINEL")]
    [InlineData("Па\u0000роль: SENTINEL")]
    [InlineData("API‐key: SENTINEL")]
    [InlineData("API‑key: SENTINEL")]
    [InlineData("Private\u000b key: SENTINEL")]
    [InlineData("Карточный счёт: SENTINEL")]
    [InlineData("Пароль:\u2028SENTINEL")]
    [InlineData("Код из СМС: SENTINEL")]
    [InlineData("Код безопасности карты: SENTINEL")]
    [InlineData("Cекретный ключ: SENTINEL")]
    [InlineData("Раssword: SENTINEL")]
    [InlineData("Пapоль: SENTINEL")]
    [InlineData("Код подтверждения карты — SENTINEL")]
    [InlineData("Key: SENTINEL")]
    [InlineData("CVC-код: SENTINEL")]
    [InlineData("Ключ: \rSENTINEL")]
    [InlineData("Секретный ключ:\n\nSENTINEL")]
    [InlineData("Account number = SENTINEL")]
    [InlineData("Security code = SENTINEL")]
    [InlineData("IBAN: SENTINEL")]
    [InlineData("Карточные реквизиты: SENTINEL")]
    public void ProtectAllTextSources(string example)
    {
        Assert.DoesNotContain("SENTINEL", Privacy.Clean(example));
        Assert.DoesNotContain("SENTINEL", Privacy.Field(example, "SENTINEL", true));
    }

    [Fact]
    public void WorkingFieldsRemainAndCredentialFieldsDoNot()
    {
        Assert.Equal("ООО Маяк • 42 000 ₽", Privacy.Clean("ООО Маяк • 42 000 ₽"));
        Assert.Equal("Битрикс24 — WinЭкспорт", Privacy.Clean("Битрикс24 — WinЭкспорт"));
        Assert.Equal("Excel\r\nСчёт 27", Privacy.Clean("Excel\r\nСчёт 27"));
        Assert.True(Privacy.SensitiveField("Раssword"));
        Assert.True(Privacy.SensitiveField("Пapоль"));
        Assert.True(Privacy.SensitiveField("API‑key"));
        Assert.Equal("Счёт №72 · 42\u00a0000 ₽", Privacy.Clean("Счёт №72 · 42\u00a0000 ₽"));
        Assert.True(Privacy.SensitiveField("ＰＡＳＳ\u200bＷＯＲＤ"));
        Assert.Equal(Privacy.Hidden, Privacy.Field("То\u00adкен", "SENTINEL"));
        Assert.DoesNotContain("SENTINEL", Privacy.Clean("ｐａｓｓｗｏｒｄ＝SENTINEL"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("4242 4242 4242 4242"));
        Assert.Equal(Privacy.Hidden, Privacy.Field("Пароль", "SENTINEL"));
        Assert.Equal(Privacy.Hidden, Privacy.Field("Банковские реквизиты", "SENTINEL"));
        Assert.Equal(Privacy.Hidden, Privacy.Clean("GB82 WEST 1234 5698 7654 32"));
        Assert.Equal("Открой 1С:Конфигуратор, создай справочник Аптеки и добавь туда реквизит Адрес.",
            Privacy.Clean("Открой 1С:Конфигуратор, создай справочник Аптеки и добавь туда реквизит Адрес."));
        Assert.Equal("Реквизиты", Privacy.Clean("Реквизиты"));
        Assert.False(Privacy.SensitiveField("Реквизиты"));
    }

    [Fact]
    public void ProcessNamesWithPeriodsMatchExactlyWithOrWithoutExe()
    {
        var ban = new Exclusion(ExclusionType.Application, "Notes.Suite.Editor.exe");
        var editor = new Surface("notes.suite.editor", "25.1");
        Assert.True(ban.Matches(editor));
        Assert.True(ban.Matches(editor with { App = "Notes.Suite.Editor.EXE" }));
        Assert.True(new Exclusion(ExclusionType.Application, "notes.suite.editor").Matches(editor));
        Assert.False(new Exclusion(ExclusionType.Application, "notes.suite.viewer").Matches(editor));
        Assert.False(new Exclusion(ExclusionType.Application, "notes.suite").Matches(editor));
    }

    [Fact]
    public void TabMovesAndTemporaryRulesDoNotCancelPermanentOnes()
    {
        var b = new Boundaries();
        Surface a = new("chrome.exe", "80", "https://a.test/", "tab1", true);
        var other = a with { Tab = "tab2" };
        b.Ignore(new(ExclusionType.Tab, "tab1"));
        Assert.False(b.Allows(a with { Window = "99" }));
        Assert.True(b.Allows(other));
        Assert.False(b.Allows(a with { Tab = null }));
        b.SetPersistent([new(ExclusionType.Site, "a.test")]);
        b.Restore(new(ExclusionType.Tab, "tab1"));
        b.End();
        Assert.False(b.Allows(a));
        Assert.False(b.Allows(other with { Site = "sub.a.test" }));
        Assert.True(b.Allows(other with { Site = "ba.test" }));
        Assert.False(b.Allows(other with { Site = null }));
        b.Ignore(new(ExclusionType.Application, "Chrome"));
        Assert.False(b.Allows(other with { Site = "ba.test" }));
        b.End();
        Assert.True(b.Allows(other with { Site = "ba.test" }));
    }

    [Fact]
    public void RecallAndSummariesRespectChangedPermissions()
    {
        var b = new Boundaries();
        var c = new Conversation(b);
        Surface excluded = new("editor", "s1");
        c.Remember(Speaker.User, "Первый договор, срок до августа");
        c.Remember(Speaker.Result, "Маяк, сумма 42000. Ключ API SENTINEL", excluded);
        Assert.Contains("Маяк, сумма 42000", c.ForModel("отчёт"));
        Assert.DoesNotContain("SENTINEL", c.ForModel("отчёт"));
        b.Ignore(new(ExclusionType.Window, "s1"));
        c.ForgetExcluded();
        for (int i = 0; i < 80; i++) c.Remember(Speaker.Observation, $"Событие {i} непустая строка наблюдения");
        c.Remember(Speaker.Correction, "Вместо первого выбери второй договор • Сосна");
        for (int i = 80; i < 180; i++) c.Remember(Speaker.Result, $"Итог короткого шага {i}");
        var summary = c.ForModel("срок первого контракта", 950);
        Assert.InRange(summary.Length, 200, 950);
        Assert.Contains("августа", summary);
        Assert.Contains("Сосна", summary);
        Assert.DoesNotContain("Маяк", summary);
        Assert.DoesNotContain("SENTINEL", summary);
        Assert.Contains("августа", c.Recall("срок первого контракта")!.Text);
        c.Clear();
        Assert.Null(c.Recall("договор"));
        Assert.Empty(c.ForModel("срок первого контракта"));
    }
}
