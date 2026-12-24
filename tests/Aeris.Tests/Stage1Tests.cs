namespace Aeris.Tests;

public class Stage1Tests
{
    [Theory]
    [InlineData("enter", 0x0D, false, false, false)]
    [InlineData("escape", 0x1B, false, false, false)]
    [InlineData("backspace", 0x08, false, false, false)]
    [InlineData("delete", 0x2E, false, false, false)]
    [InlineData("space", 0x20, false, false, false)]
    [InlineData("tab", 0x09, false, false, false)]
    [InlineData("shift+tab", 0x09, false, true, false)]
    [InlineData("ctrl+a", 0x41, true, false, false)]
    [InlineData("ctrl+c", 0x43, true, false, false)]
    [InlineData("ctrl+v", 0x56, true, false, false)]
    [InlineData("ctrl+x", 0x58, true, false, false)]
    [InlineData("ctrl+z", 0x5A, true, false, false)]
    [InlineData("ctrl+shift+z", 0x5A, true, true, false)]
    [InlineData("ctrl+y", 0x59, true, false, false)]
    [InlineData("ctrl+s", 0x53, true, false, false)]
    [InlineData("ctrl+l", 0x4C, true, false, false)]
    [InlineData("ctrl+t", 0x54, true, false, false)]
    [InlineData("ctrl+w", 0x57, true, false, false)]
    [InlineData("f2", 0x71, false, false, false)]
    [InlineData("f5", 0x74, false, false, false)]
    [InlineData("alt+left", 0x25, false, false, true)]
    [InlineData("alt+right", 0x27, false, false, true)]
    public void KeyChordParsesSafeEditingAndNavigationKeys(string chord, int code, bool ctrl, bool shift, bool alt)
    {
        var parsed = KeyChord.Parse(chord);
        Assert.NotNull(parsed);
        Assert.Equal((ushort)code, parsed!.Value.Code);
        Assert.Equal(ctrl, parsed.Value.Control);
        Assert.Equal(shift, parsed.Value.Shift);
        Assert.Equal(alt, parsed.Value.Alt);
    }

    [Theory]
    [InlineData("alt+f4")]
    [InlineData("alt+tab")]
    [InlineData("ctrl+alt+delete")]
    [InlineData("ctrl+alt+del")]
    [InlineData("win+r")]
    [InlineData("win+e")]
    [InlineData("ctrl+shift+escape")]
    [InlineData("alt+enter")]
    [InlineData("alt+space")]
    [InlineData("ctrl+tab")]
    [InlineData("")]
    [InlineData("f4")]
    public void KeyChordRejectsDangerousOrUnsupportedChords(string chord)
    {
        Assert.Null(KeyChord.Parse(chord));
    }

    [Theory]
    [InlineData("low", "permanent", true)]
    [InlineData("significant", "permanent", true)]
    [InlineData("high", "permanent", false)]
    [InlineData("low", "others", false)]
    public void KeyShortcutAllowsSavePermanentEffectButBlocksHighOrOthers(string risk, string effect, bool valid)
    {
        var json = $$"""{"steps":[{"action":"key","target":"ctrl+s","value":"","expect":"","complete":true,"risk":"{{risk}}","effect":"{{effect}}","reason":"Сохранение файла"}]}""";
        var plan = Plan.Parse(json, constrained: true, compact: true);
        Assert.Equal(valid, plan != null);
        if (plan != null)
            Assert.True(AccessPlan.Permits(TaskAccess.View | TaskAccess.Control | TaskAccess.Tools, plan.Steps[0]));
    }

    [Theory]
    [InlineData("Очистить запись", false)]
    [InlineData("Очистить поиск", false)]
    [InlineData("Очистить поле", false)]
    [InlineData("Clear entry", false)]
    [InlineData("Очистить корзину", true)]
    [InlineData("Удалить заявку", true)]
    [InlineData("Delete account", true)]
    public void SafeClearInputsAreAllowedWhileDestructiveDeletesStayBlocked(string label, bool blockedAsRemove)
    {
        var op = new Operation(new("app", "w1"), Effect.Press, "b1", "v1", label, "", "",
            new Consequence(Risk.Low, false, true, false, "Локальный ввод"));
        Assert.Equal(blockedAsRemove ? "remove" : null, RequestPolicy.ConsequenceOf(op));
        Assert.Equal(blockedAsRemove, RiskPolicy.Review(op).RequiresConsent);
    }

    [Fact]
    public void DragPlanParsesAndValidatesBoundsAndPermissions()
    {
        var step = AgentPlanTests.Parse("drag", "auto", "100,200 400,600", complete: true);
        Assert.NotNull(step);
        Assert.Equal(ActionKind.Drag, step!.Action);
        Assert.NotNull(step.Path);
        Assert.True(AccessPlan.Permits(TaskAccess.View | TaskAccess.Control, step));
        Assert.False(AccessPlan.Permits(TaskAccess.View, step));

        var area = new Box(100, 50, 1100, 1050);
        var mapped = step.Path!.Map(area);
        Assert.Equal(2, mapped.Length);
        Assert.All(mapped, p => Assert.True(area.Contains(p)));

        Assert.Null(AgentPlanTests.Parse("drag", "auto", "100,200")); // Single point
        Assert.Null(AgentPlanTests.Parse("drag", "auto", "100,200 1001,600")); // Out of bounds
        Assert.Null(AgentPlanTests.Parse("drag", "auto", "100,200 100,200")); // Identical consecutive points
        Assert.Null(AgentPlanTests.Parse("drag", "", "100,200 400,600")); // Empty target
    }

    [Fact]
    public void RiskPolicyR14AllowsReversibleControlsAndBlocksSensitiveActions()
    {
        var low = new Consequence(Risk.Low, false, true, false, "Локальный обратимый шаг");
        var surface = new Surface("app", "win");

        // Routine reversible button click -> Risk.Low without consent
        var click = new Operation(surface, Effect.Press, "b1", "v1", "Окно — Выбрать дневной", "", "", low);
        Assert.False(RiskPolicy.Review(click).RequiresConsent);
        Assert.Null(RequestPolicy.Blocked("Выбери дневной рейс", click));

        // Routine reversible field write -> Risk.Low without consent
        var write = new Operation(surface, Effect.Write, "e1", "v1", "Окно — Пассажир", "Ольга", "", low);
        Assert.False(RiskPolicy.Review(write).RequiresConsent);
        Assert.Null(RequestPolicy.Blocked("Замени пассажира на Ольга", write));

        // Reversible drag -> Risk.Low without consent
        var drag = new Operation(surface, Effect.Drag, "d1", "v1", "Перетаскивание", "звезда", "", low);
        Assert.False(RiskPolicy.Review(drag).RequiresConsent);
        Assert.Null(RequestPolicy.Blocked("Опусти звезду ниже", drag));

        // Benign editor tools are not falsely flagged by MayChangeData
        Assert.False(RiskPolicy.MayChangeData("Eraser"));
        Assert.False(RiskPolicy.MayChangeData("Ластик"));
        Assert.False(RiskPolicy.MayChangeData("Изменить размер"));
        Assert.False(RiskPolicy.MayChangeData("Изменить цвета"));
        Assert.False(RiskPolicy.MayChangeData("Сбросить фильтр"));
        Assert.False(RiskPolicy.MayChangeData("Reset zoom"));

        // Destructive, payment, and sending controls remain strictly blocked without direct request
        Assert.True(RiskPolicy.MayChangeData("Удалить файл"));
        Assert.True(RiskPolicy.MayChangeData("Оплатить заказ"));
        Assert.True(RiskPolicy.MayChangeData("Отправить письмо"));
        Assert.True(RiskPolicy.MayChangeData("Save changes"));
        Assert.True(RiskPolicy.MayChangeData("Erase all data"));

        var send = new Operation(surface, Effect.Message, "s1", "v1", "Почта — Отправить", "Привет", "", low)
            { Subject = "Анне", Content = "Привет" };
        Assert.NotNull(RequestPolicy.Blocked("Подготовь черновик Анне", send));

        var remove = new Operation(surface, Effect.Remove, "r1", "v1", "Файлы — Удалить", "", "", low)
            { Subject = "Отчёт" };
        Assert.NotNull(RequestPolicy.Blocked("Покажи Отчёт", remove));

        var pay = new Operation(surface, Effect.Press, "p1", "v1", "Магазин — Оплатить", "500 ₽", "", low)
            { Subject = "Магазин", Content = "500 ₽" };
        Assert.NotNull(RequestPolicy.Blocked("Посмотри сумму 500 ₽", pay));
    }

    [Fact]
    public async Task WorkStateAllowsReclickingButtonOnlyAfterStateChanges()
    {
        var control = new Control();
        var job = control.Begin();
        var permit = await control.WaitAsync(job);
        var surface = new Surface("browser", "w1");

        long attempt = control.StartAttempt(permit, surface, "Далее")!.Value;
        Assert.True(job.Work.Settle(attempt, confirmed: true, state: "w1/v1"));

        Assert.True(job.Work.JustApplied(surface, "Далее"));
        Assert.True(job.Work.JustApplied(surface, "Далее", "w1/v1"));
        Assert.False(job.Work.JustApplied(surface, "Далее", "w1/v2"));
    }

    [Fact]
    public void InputPixelToleranceAcceptsSmallDpiRoundingAndRejectsDrift()
    {
        var target = new Pixel(385, 455);
        Assert.True(target.Near(new Pixel(385, 455)));
        Assert.True(target.Near(new Pixel(385, 454)));
        Assert.True(target.Near(new Pixel(387, 453)));
        Assert.False(target.Near(new Pixel(385, 458)));
        Assert.False(target.Near(new Pixel(395, 455)));
    }
}
