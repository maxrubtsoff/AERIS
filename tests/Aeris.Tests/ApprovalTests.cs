namespace Aeris.Tests;

public class ApprovalTests
{
    [Theory]
    [InlineData("Раздел", "https://example.org/view?id=4", true)]
    [InlineData("Раздел", "https://example.org/%64elete", false)]
    [InlineData("Раздел", "https://user@example.org", false)]
    [InlineData("Удалить", "https://example.org/", false)]
    [InlineData("Применить", "https://example.org/", false)]
    [InlineData("Перейти", "file:///C:/unknown", false)]
    [InlineData("Перейти", "", false)]
    public void NavigationNeedsLocalEvidence(string caption, string address, bool expected)
    {
        Assert.Equal(expected, RiskPolicy.WebNavigation(caption, "", address));
        Assert.False(RiskPolicy.WebNavigation(caption, "Подтвердить оплату", address));
    }

    static Operation Step(int i) => new(new("Счета", "Учебная база"), Effect.Post, $"ID{i}", "1",
        $"Документ {i}", $"Сумма {100 + i}", "Провести", Exception: i is 23 or 42 ? "Расхождение" : null);

    [Fact]
    public async Task IncomingSpeechBlocksInputBeforeDispatchWithoutDroppingADrag()
    {
        var control = new Control();
        var job = control.Begin();
        var permit = await control.WaitAsync(job);
        Assert.Null(control.QueueSpeech(() => true));
        Assert.True(control.Valid(permit));
        var one = control.QueueSpeech(() => false)!;
        var two = control.QueueSpeech(() => false)!;
        Assert.False(control.Commit(permit, () => Assert.Fail("input ahead of speech")));
        Assert.Equal(WaitReason.Ready, control.State(true).State);
        one.Dispose();
        one.Dispose();
        Assert.Equal(WaitReason.Listening, control.State().State);
        control.Recognizing(true);
        two.Dispose();
        Assert.Equal(WaitReason.Listening, control.State().State);
        control.Recognizing(false);
        Assert.False(control.Valid(permit));
        Assert.Equal(WaitReason.Ready, control.State().State);
    }

    [Fact]
    public async Task SpeechSuspendsForegroundInputAndAllApprovedWork()
    {
        var control = new Control();
        var job = control.Begin();
        var work = await control.WaitAsync(job);
        var read = await control.WaitAsync(job, true);
        control.Recognizing(true);
        Assert.False(control.Valid(work));
        Assert.True(control.Valid(read));
        Assert.Equal(WaitReason.Listening, control.State().State);
        var review = Review.Groups(job, [Step(9)]).Single();
        Assert.False(review.Accept(Guid.NewGuid(), job));
        Assert.False(control.Reviewed);
        Assert.True(review.Accept(review.Id, job));
        Assert.True(control.Reviewed);
        Assert.Equal(WaitReason.Listening, control.State(true).State);
        Assert.False(control.Valid(read));
        control.Recognizing(false);
        var foreground = await control.WaitAsync(job);
        var background = await control.WaitAsync(job, true);
        control.Recognizing(true);
        Assert.False(control.Commit(foreground, () => Assert.Fail("foreground")));
        Assert.False(control.Commit(background, () => Assert.Fail("background")));
        control.Pause();
        control.Recognizing(false);
        Assert.Equal(WaitReason.Paused, control.State().State);
        control.Continue();
        Assert.False(control.Valid(foreground));
        Assert.False(control.Valid(background));
        Assert.True(control.Valid(await control.WaitAsync(job, true)));
        control.Recognizing(true);
        var wait = control.WaitAsync(job, true).AsTask();
        Assert.False(wait.IsCompleted);
        control.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        Assert.False(control.Reviewed);
        Assert.True(control.Valid(await control.WaitAsync(control.Begin())));
    }

    [Fact]
    public async Task HearingOldWorkDoesNotFreezeTheNewRequest()
    {
        var control = new Control();
        var job = control.Begin();
        var permit = await control.WaitAsync(job);
        control.Recognizing(true);
        Assert.False(control.Commit(permit, () => Assert.Fail("input during speech")));
        var waiting = control.WaitAsync(job).AsTask();
        Assert.False(waiting.IsCompleted);
        control.Recognizing(false);
        Assert.False(control.Valid(permit));
        Assert.True(control.Valid(await waiting.WaitAsync(TimeSpan.FromSeconds(1))));
        control.Recognizing(true);
        var replacement = control.Begin();
        Assert.True(control.Valid(await control.WaitAsync(replacement).AsTask().WaitAsync(TimeSpan.FromSeconds(1))));
        control.Recognizing(true);
        Assert.Equal(WaitReason.Listening, control.State().State);
        control.Stop();
        Assert.False(control.Running);
    }

    [Fact]
    public void MovingAnUnconfirmedRequestInvalidatesOnlyItsOldButton()
    {
        var job = new Control().Begin();
        var review = Review.Groups(job, [Step(9)]).Single();
        var stale = review.Id;
        Assert.False(review.Redisplay(new Control().Begin()));
        Assert.True(review.Redisplay(job));
        Assert.NotEqual(stale, review.Id);
        Assert.False(review.Accept(stale, job));
        Assert.True(review.Accept(review.Id, job));
        Assert.False(review.Redisplay(job));
        Assert.True(review.Consume(job, Step(9)));
        Assert.False(review.Consume(job, Step(9)));
    }

    [Fact]
    public void ModelAndLocalPolicyCanOnlyIncreaseRisk()
    {
        var safeModel = new Consequence(Risk.Low, false, true, false, "локальный фильтр");
        var unknown = Step(2) with { Effect = Effect.Unknown, Target = "ОК", Evidence = "", Model = safeModel };
        Assert.True(RiskPolicy.Review(unknown).Clarify);
        Assert.Equal(Risk.Low, RiskPolicy.Review(unknown with { Evidence = "Применяет фильтр" }).Level);
        Assert.Equal(Risk.High, RiskPolicy.Review(unknown with { Evidence = "Заменить существующие данные" }).Level);
        Assert.Equal(Risk.High, RiskPolicy.Review(unknown with { Effect = Effect.Replace }).Level);
        var filter = unknown with { Effect = Effect.Filter, Evidence = "Фильтр" };
        Assert.True(RiskPolicy.Review(filter with { Model = safeModel with { Confirm = true } }).RequiresConsent);
        Assert.True(RiskPolicy.Review(filter with { Model = safeModel with { OthersAffected = true } }).RequiresConsent);
        Assert.True(RiskPolicy.Review(filter with { Model = safeModel with { Risk = Risk.Significant } }).RequiresConsent);
        Assert.True(RiskPolicy.Review(filter with { Effect = Effect.Press, Target = "ОК", Evidence = "Управление фильтрами" }).RequiresConsent);
    }

    [Fact]
    public void AmbiguousButtonNeedsAnEffectNotAnIncidentalWord()
    {
        foreach (var caption in new[] { "OK", "ОК", "Оk", "Да", "Применить", "Готово", "Далее", "Continue" })
        {
            var op = Step(2) with { Effect = RiskPolicy.Button(caption, false), Target = caption, Evidence = "Был выбран фильтр" };
            Assert.True(RiskPolicy.Review(op).Clarify);
            Assert.Empty(Review.Groups(new Control().Begin(), [op]));
            Assert.Equal(Risk.High, RiskPolicy.Review(op with { Evidence = "Применить фильтр и заменить файл" }).Level);
            Assert.False(RiskPolicy.Review(op with { Evidence = "Применить фильтр к списку" }).RequiresConsent);
            Assert.Equal(op.Effect, RiskPolicy.Button(caption, true));
        }
    }

    [Fact]
    public void EvenPlainMessagesNeedConsentAndCanBeEscalatedByTheModel()
    {
        var plain = Step(2) with { Effect = Effect.Message, Target = "Отправить сообщение", Evidence = "" };
        Assert.Equal(Risk.Significant, RiskPolicy.Review(plain).Level);
        Assert.Equal(Risk.High, RiskPolicy.Review(plain with { Effect = Effect.Send }).Level);
        Assert.Equal(Risk.High, RiskPolicy.Review(plain with { Model = new(Risk.Low, false, false, true, "Последствия") }).Level);
    }

    [Fact]
    public void SeparateSideEffectsAndFlagAmbiguousRows()
    {
        var gate = new Control();
        var job = gate.Begin();
        var external = new Consequence(Risk.High, true, false, true, "Чужая запись");
        var groups = Review.Groups(job, [Step(1), Step(2), Step(3) with { Model = external },
            Step(4), Step(4) with { Payload = "Новая сумма" }, Step(23)]);
        Assert.Equal(2, groups.Length);
        Assert.Equal([2, 1], groups.Select(g => g.Items.Count));
        Assert.All(groups, g => Assert.Equal(3, g.Exceptions.Count));
    }

    [Fact]
    public void HintsUseTheCurrentNameAndAvoidCompetingLocalCommands()
    {
        var consent = new ConsentOptions(Strict: "Даю согласие");
        var commands = Commands.Defaults();
        const string name = "Голубая звезда";
        var hint = consent.VoiceHint(Risk.High, name, commands);
        Assert.Contains("«Голубая звезда, Даю согласие»", hint);
        Assert.Contains("«Голубая звезда, отказываюсь»", hint);

        commands[LocalCommand.Keep] = "Отказываюсь!";
        commands[LocalCommand.Grant] = "Даю согласие";
        hint = consent.VoiceHint(Risk.High, name, commands);
        Assert.DoesNotContain(name, hint);
        Assert.Contains("«Отказаться»", hint);
        Assert.Contains("«Подтвердить»", hint);
    }

    [Fact]
    public void OnlyAnEnrolledFinalExplicitResponseToThisRequestWorks()
    {
        ConsentOptions choices = new(true, "Отправляй", "Отправляй");
        foreach (var phrase in new[] { "Отказ", "Отклоняю", "Запрещаю", "Не надо", "Отменить", "Отказываюсь" })
        {
            var bad = new ConsentOptions(true, phrase, phrase);
            Assert.False(bad.Matches(phrase, true, true, Risk.Significant, "Аэрис"));
            Assert.False(bad.Matches("Аэрис, " + phrase, true, true, Risk.High, "Аэрис"));
        }
        Assert.True(choices.Matches("Отправляй!", true, true, Risk.Significant, "Аэрис"));
        Assert.False(choices.Matches("Отправляй!", true, true, Risk.High, "Аэрис"));
        Assert.False(choices.Matches("Да", true, true, Risk.High, "Аэрис"));
        Assert.False(choices.Matches("Аэрис, не отправляй", true, true, Risk.High, "Аэрис"));
        Assert.False(choices.Matches("Аэрис, отправляй", false, true, Risk.High, "Аэрис"));
        Assert.False(choices.Matches("Аэрис, отправляй", true, false, Risk.High, "Аэрис"));
        Assert.True(choices.Matches("Аэрис, отправляй", true, true, Risk.High, "Аэрис"));
        Assert.True((choices with { ByRisk = false }).Matches("Отправляй", true, true, Risk.High, "Аэрис"));
        var gate = new Control();
        var job = gate.Begin();
        var step = Step(1) with { Effect = Effect.Send };
        var first = Review.Groups(job, [step]).Single();
        Assert.False(first.Accept(Guid.NewGuid(), job));
        Assert.False(first.Consume(job, step));
        Assert.True(first.Accept(first.Id, job));
        Assert.False(first.Consume(job, step with { Target = "Другой адресат" }));
        Assert.False(first.Consume(job, step with { Payload = "Новый текст" }));
        Assert.False(first.Consume(job, step with { Version = "2" }));
        Assert.True(first.Consume(job, step));
        Assert.False(first.Consume(job, step));
        var pending = Review.Groups(job, [step]).Single();
        gate.Stop();
        Assert.False(pending.Accept(pending.Id, job));
    }

    [Fact]
    public async Task EventuallyVisibleChangeIsOnlyDispatchedOnce()
    {
        var control = new Control();
        var job = control.Begin();
        var group = Assert.Single(Review.Groups(job, [Step(1), Step(2)]));
        Assert.True(group.Accept(group.Id, job));
        int dispatched = 0, polls = 0;
        var result = await new Batch(control, new()).RunAsync(job, group,
            (item, _) => Task.FromResult((item, ++polls % 4 == 0)),
            (_, _) => { dispatched++; return Task.FromResult(Outcome.Applied); });
        Assert.Equal(2, dispatched);
        Assert.Equal(8, polls);
        Assert.All(result, r => Assert.Equal(Outcome.Applied, r.Outcome));
    }

    [Theory]
    [InlineData("no", 0)]
    [InlineData("yes", 45)]
    [InlineData("changed", 44)]
    [InlineData("blocked", 44)]
    [InlineData("stop", 7)]
    [InlineData("side-effect", 7)]
    [InlineData("lost-reply", 45)]
    public async Task FortySevenDocuments(string scenario, int count)
    {
        var control = new Control();
        var job = control.Begin();
        var source = Enumerable.Range(1, 47).Select(Step).ToDictionary(op => op.Identity);
        var group = Assert.Single(Review.Groups(job, source.Values));
        Assert.Equal(45, group.Items.Count);
        Assert.Equal(["ID23", "ID42"], group.Exceptions.Select(x => x.Identity));
        if (scenario != "no") Assert.True(group.Accept(group.Id, job));
        var ledger = new HashSet<string>();
        source.Add("ID48", Step(48));
        if (scenario == "changed") source["ID3"] = Step(3) with { Payload = "Сумма 5" };
        source = source.OrderByDescending(row => row.Key).ToDictionary();
        var result = await new Batch(control, new()).RunAsync(job, group,
            (item, _) => Task.FromResult((source[item.Identity], ledger.Contains(item.Identity))),
            (item, pass) =>
            {
                if (scenario == "blocked" && item.Identity == "ID7") return Task.FromResult(Outcome.Blocked);
                Assert.True(control.Commit(pass, () => Assert.True(ledger.Add(item.Identity))));
                if (ledger.Count == 7 && scenario == "stop") control.Stop();
                return Task.FromResult(ledger.Count == 7 && scenario == "side-effect" ? Outcome.Unexpected :
                    scenario == "lost-reply" ? Outcome.Unknown : Outcome.Applied);
            });
        Assert.Equal(count, ledger.Count);
        Assert.DoesNotContain("ID23", ledger);
        Assert.DoesNotContain("ID42", ledger);
        Assert.DoesNotContain("ID48", ledger);
        if (scenario == "changed") Assert.DoesNotContain("ID3", ledger);
        Assert.Equal(scenario == "side-effect", control.Paused);
        Assert.Equal(ledger.Count, result.Count(item => item.Outcome is Outcome.Applied or Outcome.Unexpected));
    }

    [Theory]
    [InlineData(Access.Background, true, true)]
    [InlineData(Access.ReadOnlyInBackground, true, false)]
    [InlineData(Access.ForegroundOnly, false, false)]
    public void ToolSelectionCannotBypassBackgroundRestrictions(Access mode, bool reading, bool writing)
    {
        var all = Enum.GetValues<Tool>().ToHashSet();
        Assert.Equal(reading, Tools.Select(all, all, mode, false, false) != null);
        Assert.Equal(writing, Tools.Select(all, all, mode, false, true) != null);
        Assert.Null(Tools.Select(all, new HashSet<Tool> { Tool.Input }, mode, false, false));
        Assert.Equal(Tool.Automation, Tools.Select(all, new HashSet<Tool> { Tool.Input, Tool.Automation }, mode, true, true));
    }
}
