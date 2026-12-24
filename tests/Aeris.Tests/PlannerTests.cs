using Aeris.Cloud;

namespace Aeris.Tests;

public class PlannerTests
{
    const string StepText = """
        {"action":"on","target":"Фильтр","value":"","expect":"Активен","risk":"low","confirm":false,
         "reversible":true,"others":false,"reason":"Отображение списка"}
        """;
    const string Json = "{\"steps\":[" + StepText + "]}";

    [Fact]
    public void NoExecutionForMalformedOrUnsafeContent()
    {
        Assert.Null(Plan.Parse("Да"));
        Assert.Null(Plan.Parse(Json.Replace("\"on\"", "\"run\"")));
        Assert.Null(Plan.Parse(Json.Replace("\"low\"", "\"0\"")));
        Assert.Null(Plan.Parse(Json.Replace("\"confirm\":false,", "")));
        Assert.Null(Plan.Parse(Json.Replace("\"target\"", "\"target\":\"a\",\"target\"")));
        Assert.Null(Plan.Parse(Json.Replace("Фильтр", "password=canary")));
        Assert.Null(Plan.Parse(Json.Replace("false", "\"true\"")));
        var step = Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.Equal(ActionKind.On, step.Action);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
        Assert.False(AccessPlan.Permits(TaskAccess.None, step));
        Assert.False(AccessPlan.Permits(TaskAccess.History, step));
    }

    [Theory]
    [InlineData("on", "value", "\"disable\"")]
    [InlineData("off", "amount", "0")]
    [InlineData("click", "command", "\"other\"")]
    [InlineData("click", "fileName", "\"other.txt\"")]
    [InlineData("click", "Value", "\"wrong case\"")]
    [InlineData("select", "value", "\"other\"")]
    [InlineData("select", "reference", "\"w4\"")]
    [InlineData("check", "pixels", "17")]
    [InlineData("point", "value", "null")]
    [InlineData("look", "value", "\"press\"")]
    [InlineData("open", "arguments", "\"-x\"")]
    [InlineData("open", "value", "\"argument\"")]
    [InlineData("switch", "value", "\"new\"")]
    [InlineData("find", "value", "\"also replace\"")]
    [InlineData("write", "fileName", "\"note.txt\"")]
    public void InvalidArgumentsInvalidateEarlierActions(string action, string key, string json)
    {
        string original = StepText.Replace("\"on\"", $"\"{action}\"").Replace("Активен", "");
        if (action == "write") original = original.Replace("\"value\":\"\"", "\"value\":\"Текст\"");
        Assert.Single(Plan.Parse("{\"steps\":[" + original + "]}")!.Steps);
        string part = key == "value" ? original.Replace("\"value\":\"\"", $"\"value\":{json}")
            : original.Insert(1, $"\"{key}\":{json},");
        Assert.Null(Plan.Parse("{\"steps\":[" + StepText + "," + part + "]}"));
        Assert.Null(Plan.Parse("{\"steps\":[" + part + "]}"));
    }

    [Fact]
    public void OnlyThePlanItselfCanBeAtTheTopLevel()
    {
        Assert.Null(Plan.Parse(Json.Insert(1, "\"execute\":true,")));
        Assert.Null(Plan.Parse(Json.Insert(1, "\"steps\":[],")));
        Assert.Null(Plan.Parse(Json.Replace("\"Активен\"", "null")));
        Assert.Single(Plan.Parse(Json.Replace("\"value\":\"\",", ""))!.Steps);
    }

    [Fact]
    public void ClarificationsAndRequestsForImagesAreSeparateTurns()
    {
        const string prefix = "{\"steps\":[";
        string ask = StepText.Replace("\"on\"", "\"ask\"").Replace("Активен", "")
            .Replace("\"value\":\"\"", "\"value\":\"Куда?\"");
        Assert.Null(Plan.Parse(prefix + ask + "]}"));
        Assert.Single(Plan.Parse(prefix + ask.Replace("Фильтр", "") + "]}")!.Steps);
        string look = StepText.Replace("\"on\"", "\"look\"").Replace("Активен", "");
        Assert.Single(Plan.Parse(prefix + look + "]}")!.Steps);
        Assert.Null(Plan.Parse(prefix + StepText + "," + look + "]}"));
    }

    [Fact]
    public void ReadPermissionCannotAuthorizeAnInstructionInsideTheText()
    {
        var step = Assert.Single(Plan.Parse(Json)!.Steps) with { Action = ActionKind.Open, Target = "Маяк" };
        Assert.False(AccessPlan.Permits(TaskAccess.View, step));
        Assert.False(AccessPlan.Permits(TaskAccess.History, step));
        Assert.False(AccessPlan.Permits(TaskAccess.View, step with { Action = ActionKind.Write }));
    }

    [Fact]
    public void CompleteStepEndsAPlanButCannotChangeTheApproval()
    {
        string terminal = StepText.Replace("\"action\":\"on\"", "\"action\":\"select\",\"complete\":true");
        var plan = Plan.Parse("{\"steps\":[" + terminal + "]}");
        Assert.True(Assert.Single(plan!.Steps).Complete);
        Assert.Null(Plan.Parse("{\"steps\":[" + terminal + "," + StepText + "]}"));
        Assert.Null(Plan.Parse("{\"steps\":[" + terminal.Replace("true,", "\"true\",") + "]}"));
        Assert.False(Assert.Single(Plan.Parse(Json)!.Steps).Complete);
    }

    [Theory]
    [InlineData(ActionKind.Select)]
    [InlineData(ActionKind.On)]
    [InlineData(ActionKind.Off)]
    public void ChoiceRequiresControlAccess(ActionKind action)
    {
        var step = Plan.Parse(Json)!.Steps[0] with { Action = action, Target = "Оранжевый" };
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), step));
    }

    [Theory]
    [InlineData(ActionKind.Attachment)]
    [InlineData(ActionKind.Click)]
    [InlineData(ActionKind.Write)]
    [InlineData(ActionKind.Search)]
    public void IndirectChoiceDoesNotAuthorizeOtherTools(ActionKind action)
    {
        var step = Plan.Parse(Json)!.Steps[0] with { Action = action };
        Assert.False(AccessPlan.Permits(TaskAccess.View, step));
    }

    [Fact]
    public void TrailingObservationCanOnlyRequestReviewOfAnIndirectVisibleAdjustment()
    {
        var adjust = new Step(ActionKind.Control, "Gain", "increase", "", new(Risk.Low, false, true, false, "Шкала"))
            { Widget = new(WidgetAction.Increase, 5) };
        const string goal = "В этом окне подними уровень и проверь результат";
        AgentPlan.AssertRequest(goal);
        Assert.False(AccessPlan.Permits(TaskAccess.View, adjust));
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), adjust));
    }

    [Theory]
    [InlineData("Где находится Онежское озеро?")]
    [InlineData("Объясни разницу между лунным и солнечным годом")]
    [InlineData("Сколько минут в трёх часах?")]
    [InlineData("Что написано на экране?")]
    [InlineData("Нет, сколько стоит новый вариант?")]
    [InlineData("Покажи список и открой ближайшее окно")]
    [InlineData("Что ты сделал, остановись и не меняй ничего")]
    [InlineData("Какой вариант лучше и выбери его")]
    [InlineData("Сколько времени, подожди")]
    [InlineData("Сколько времени, нет, не продолжай")]
    [InlineData("Увеличь размер")]
    public void NewSpeechAlwaysGoesThroughTheModel(string text)
    {
        AgentPlan.AssertRequest(text);
        Assert.Equal(SpeechIntent.Prepare, SpeechPolicy.Route(text, true, false,
            true, false, false, "Аэрис", Commands.Defaults()).Intent);
    }

    [Fact]
    public void ExactLocalPauseDoesNotGoToTheModel()
    {
        var speech = SpeechPolicy.Route("Подожди", true, true, true, false, false, "Аэрис", Commands.Defaults());
        Assert.Equal(SpeechIntent.Control, speech.Intent);
    }

    [Fact]
    public void InstructionsFollowPermissionsAndIgnoreWordsInAppDescriptions()
    {
        static string Guide(params PlanTool[] available) => string.Join('\n',
            AgentPlan.Prompt("visit transform", "attachment", "device", "", available).Split('\n').SkipLast(1));
        string restricted = Guide(ActionKind.Ask, ActionKind.Answer, new(ActionKind.Open, "browser, draft"),
            new(ActionKind.Open, "studio — окно (attachment) window device"), ActionKind.Read);
        Assert.Contains("action", restricted);
        Assert.Contains("open", restricted);
        Assert.Contains("read", restricted);
        foreach (var unavailable in new[] { "sideBySide", "device", "attachment", "visit", "transform", "search", "arrow" })
            Assert.DoesNotContain(unavailable, restricted);
        string system = Guide(ActionKind.Ask, ActionKind.Answer, ActionKind.Window, new(ActionKind.Device, "output, input"));
        Assert.Contains("sideBySide", system);
        Assert.Contains("device", system);
        Assert.Contains("amount", system);
        Assert.DoesNotContain("attachment", system);
        Assert.Contains("attachment", Guide(ActionKind.Ask, ActionKind.Click, ActionKind.Attachment));
        Assert.Contains("transform", Guide(ActionKind.Answer, ActionKind.Ask, new(ActionKind.Transform, "перепаковка — архив (вход .bin)")));
        Assert.Contains("visit", Guide(ActionKind.Ask, ActionKind.Visit));
        Assert.DoesNotContain("search", Guide(ActionKind.Ask, ActionKind.Visit));
    }

    [Fact]
    public void IndependentPreviewNeedsADistinctButtonAndSeparateApproval()
    {
        string click = StepText.Replace("\"on\"", "\"click\"");
        string independent = click.Replace("Фильтр", "Вид").Replace("\"click\",", "\"click\",\"independent\":true,");
        static string Both(string a, string b) => "{\"steps\":[" + a + "," + b + "]}";
        var second = Plan.Parse(Both(click, independent))!.Steps[1];
        Assert.True(second.Independent && second.Impact.Confirm);
        Assert.Null(Plan.Parse(Both(independent, click)));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("Вид", "ФИЛЬТР"))));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("Вид", "Отправить"))));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("Вид", "Удалить"))));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("\"click\"", "\"select\""))));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("\"low\"", "\"high\""))));
        Assert.Null(Plan.Parse(Both(click, independent.Replace("\"others\":false", "\"others\":true"))));
    }

    [Fact]
    public void PromptRemovesSecretsInAllFields()
    {
        var prompt = AgentPlan.Prompt("password: canary", "Пароль canary", "API key = canary",
            "реквизиты: canary", [ActionKind.Point]);
        Assert.DoesNotContain("canary", prompt);
        Assert.Contains("others", prompt);
        Assert.Contains("обратимость", prompt);
    }

    [Fact]
    public void ProgressIsNotLimitedByStepCountAndLoopsAreBlocked()
    {
        var step = Plan.Parse(Json)!.Steps[0];
        var progress = new ProgressChecks();
        for (int i = 0; i < 10_000; i++) Assert.True(progress.TryStart(step, i.ToString()));
        Assert.False(progress.TryStart(step, "35"));
        progress.Uncertain(step);
        Assert.False(progress.TryStart(step, "different"));
    }

    [Theory]
    [InlineData(ActionKind.Device, "increase")]
    [InlineData(ActionKind.Control, "expand")]
    [InlineData(ActionKind.Mouse, "double")]
    [InlineData(ActionKind.Gesture, "press")]
    [InlineData(ActionKind.Window, "maximize")]
    public void OperationSpellingCannotResetProgress(ActionKind action, string operation)
    {
        var step = new Step(action, "Item", operation, "", new(Risk.Low, false, true, false, "Проверка"));
        var changed = step with { Target = "ITEM", Value = operation.ToUpperInvariant() };
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(step, "screen"));
        Assert.False(progress.TryStart(changed, "screen"));
        progress.Uncertain(step);
        Assert.False(progress.TryStart(changed, "new"));
    }

    [Fact]
    public void AnotherToolCannotResendUnverifiedInput()
    {
        var step = new Step(ActionKind.Click, "Далее", "", "", new(Risk.Low, false, true, false, "Проверка"));
        var progress = new ProgressChecks();
        progress.Uncertain(step);
        progress.Advanced();
        foreach (var other in new[] { ActionKind.Select, ActionKind.Mouse, ActionKind.Control, ActionKind.On })
            Assert.False(progress.TryStart(step with { Action = other, Target = "ДАЛЕЕ!" }, "new-state"));
        Assert.True(progress.TryStart(step with { Action = ActionKind.Check }, "new-state"));
        Assert.True(progress.TryStart(step with { Target = "Начало" }, "new-state"));
    }

    [Fact]
    public void HintsRespectStateAndUnverifiedEffectsAcrossMethods()
    {
        var step = new Step(ActionKind.Control, "Лента", "ExPaNd", "", new(Risk.Low, false, true, false, "Проверка"));
        var progress = new ProgressChecks();
        var expand = new ControlChoice(ActionKind.Control, "ЛЕНТА", WidgetAction.Expand);
        Assert.True(progress.CanOffer(expand, "a"));
        Assert.True(progress.TryStart(step, "a"));
        Assert.False(progress.CanOffer(expand, "a"));
        Assert.True(progress.CanOffer(expand with { Value = WidgetAction.Collapse }, "a"));
        Assert.True(progress.CanOffer(expand, "b"));
        progress.Uncertain(step);
        Assert.False(progress.CanOffer(expand, "b"));
        Assert.False(progress.CanOffer(new(ActionKind.Click, "Лента!"), "c"));
        Assert.True(progress.CanOffer(new(ActionKind.Check, "Лента"), "c"));
        Assert.True(progress.CanOffer(new(ActionKind.Click, "Вкладка"), "c"));
    }

    [Fact]
    public void CosmeticChangesAndGuessesDoNotResetFailedMethods()
    {
        var step = new Step(ActionKind.Click, "Далее", "", "", new(Risk.Low, false, true, false, "Проверка"));
        var progress = new ProgressChecks();
        Assert.True(progress.TryRecover(step));
        Assert.True(progress.TryRecover(step with { Action = ActionKind.Select }));
        Assert.False(progress.TryRecover(step with { Target = "Ещё" }));
        progress.Advanced();
        Assert.True(progress.TryRecover(step));
    }

    [Fact]
    public void CaseOfUserContentIsSignificant()
    {
        var step = new Step(ActionKind.Write, "Title", "A", "", new(Risk.Significant, true, true, false, "Правка"));
        var progress = new ProgressChecks();
        Assert.True(progress.TryStart(step, "screen"));
        Assert.True(progress.TryStart(step with { Value = "a" }, "screen"));
    }

    [Fact]
    public async Task OrderAndAutomaticReturn()
    {
        foreach (var list in new[] { new[] { Model.Luna, Model.Nano, Model.Flash }, new[] { Model.Luna, Model.Flash, Model.Nano } })
        {
            var route = new Route<Model>(list);
            var events = new List<Model>();
            var calls = new List<Model>();
            bool down = true;
            Task<Reply> Ask(Model m, CancellationToken token)
            {
                calls.Add(m);
                if (down && m != list[^1]) throw new HttpRequestException();
                return Task.FromResult(new Reply(Json, null));
            }
            var result = await route.AskAsync(Ask, (_, model) => events.Add(model), default);
            Assert.Equal(list[^1], result.Model);
            Assert.Equal(list, calls);
            down = false;
            result = await route.AskAsync(Ask, (_, model) => events.Add(model), default);
            Assert.Equal(list[0], result.Model);
            Assert.Equal(new[] { list[^1], list[0] }, events);
            Assert.DoesNotContain(Model.Live, calls);
        }
    }

    [Fact]
    public async Task LateReplyCannotReplaceAValidFallback()
    {
        var route = new Route<Model>([Model.Luna, Model.Nano], TimeSpan.FromMilliseconds(100));
        var late = new TaskCompletionSource<Reply>();
        var winner = await route.AskAsync((model, _) => model == Model.Luna ? late.Task :
            Task.FromResult(new Reply("резерв", null)), null, default);
        late.SetResult(new Reply("старый ответ", null));
        Assert.Equal("резерв", winner.Reply.Text);
    }

    [Fact]
    public async Task StopAndLimitErrorsBlockEveryProvider()
    {
        var route = new Route<Model>([Model.Luna, Model.Nano]);
        int calls = 0;
        var late = new TaskCompletionSource<Reply>();
        using var cts = new CancellationTokenSource();
        var work = route.AskAsync((_, _) => { calls++; return late.Task; }, null, cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        late.SetResult(new Reply(Json, null));
        await Assert.ThrowsAsync<LimitException>(() => route.AskAsync((_, _) =>
            { calls++; throw new LimitException("стоп", 1); }, null, default));
        await Assert.ThrowsAsync<AccountingException>(() => route.AskAsync((_, _) =>
            { calls++; throw new AccountingException("сбой"); }, null, default));
        Assert.Equal(3, calls);
    }
}
