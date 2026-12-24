namespace Aeris.Tests;

public class ControlTests
{
    [Fact]
    public async Task DefaultHandoffRequiresNoTimerAndDoesNotInterruptForHover()
    {
        var control = new Control(() => 0);
        var job = control.Begin();
        var original = await control.WaitAsync(job);
        control.NeedForeground(job);
        for (int i = 0; i < 100; i++) control.HumanInput(pointerMotion: true);
        Assert.True(control.Valid(original));
        Assert.Equal(WaitReason.Ready, control.State().State);
        control.HumanInput(pressed: true);
        Assert.False(control.Valid(original));
        Assert.Equal(WaitReason.PhysicalInput, control.State().State);
        Assert.Equal(WaitReason.Ready, control.State(independent: true).State);
        control.HumanInput(pressed: false);
        var resumed = control.WaitAsync(job, pointerMoved: () => true);
        Assert.True(resumed.IsCompletedSuccessfully);
        Assert.True(control.Valid(await resumed));
        control.KeepControl();
        control.HumanInput(pointerMotion: true);
        control.NeedForeground(job);
        Assert.Equal(WaitReason.NeedPermission, control.State().State);
    }

    [Fact]
    public async Task MotionDuringOurDragReleasesItImmediately()
    {
        var control = new Control(() => 0);
        var job = control.Begin();
        var permit = await control.WaitAsync(job);
        bool held = true;
        control.Release += () => held = false;
        control.HumanInput(pointerMotion: true, holdingInput: () => held);
        Assert.False(held);
        Assert.False(control.Valid(permit));
        Assert.Equal(WaitReason.Ready, control.State().State);
    }

    [Fact]
    public async Task PointerMotionRevokesInputWithoutPromotingItToAForegroundTransfer()
    {
        long time = 0;
        var c = new Control(() => time) { Settings = new(Transfer.Warn, 20, 200) };
        var job = c.Begin();
        var original = await c.WaitAsync(job);
        c.HumanInput(pointerMotion: true);
        Assert.False(c.Valid(original));
        Assert.Equal(WaitReason.Pointer, c.State().State);
        time += 20;
        var next = await c.WaitAsync(job);
        Assert.NotEqual(original, next);
        c.HumanInput();
        c.HumanInput(pointerMotion: true);
        time += 20;
        Assert.Equal(WaitReason.Countdown, c.State().State);
        c.TransferNow();
        c.HumanInput(pointerMotion: true);
        c.NeedForeground(job);
        time += 20;
        Assert.Equal(WaitReason.Countdown, c.State().State);
        c.KeepControl();
        c.HumanInput(pointerMotion: true);
        time += 500;
        Assert.Equal(WaitReason.NeedPermission, c.State().State);
    }

    [Theory]
    [InlineData("Покажи где включить фильтр", Intent.Point, true)]
    [InlineData("Подскажи, как выключить фильтр", Intent.Teach, false)]
    [InlineData("Научи меня включать фильтр", Intent.Teach, true)]
    [InlineData("Научи как нажать кнопку Фильтр", Intent.Teach, null)]
    public void HintCarriesGoalWithoutExecuting(string text, Intent intent, bool? goal)
    {
        AgentPlan.AssertRequest(text);
        Assert.True(intent is Intent.Point or Intent.Teach);
        Assert.False(AccessPlan.Permits(TaskAccess.View,
            new(goal == false ? ActionKind.Off : ActionKind.On, "фильтр", "", "", new(Risk.Low, false, true, false, "local"))));
    }

    [Fact]
    public async Task StopRevokesEvenALateReplyAndDoesNotRollback()
    {
        int committed = 0, released = 0;
        var control = new Control();
        var job = control.Begin();
        control.Release += () => released++;
        var permit = await control.WaitAsync(job);
        var background = await control.WaitAsync(job, true);
        Assert.True(control.Commit(permit, () => committed++));
        control.Stop();
        control.Continue();
        Assert.True(job.Cancellation.IsCancellationRequested);
        Assert.False(control.Commit(permit, () => committed++));
        Assert.False(control.Valid(background));
        Assert.Equal(1, committed);
        Assert.Equal(1, released);
        Assert.False(control.Running);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => control.WaitAsync(job).AsTask());
    }

    [Fact]
    public async Task RepeatedHandoffDoesNotDropActiveInput()
    {
        var control = new Control();
        var job = control.Begin();
        var first = await control.WaitAsync(job);
        control.TransferNow();
        Assert.True(control.Valid(first));
        control.HumanInput();
        Assert.False(control.Valid(first));
        control.TransferNow();
        var next = await control.WaitAsync(job);
        control.TransferNow();
        Assert.True(control.Valid(next));
        Assert.False(control.Valid(first));
    }

    [Fact]
    public async Task OnlyIndependentWorkCanSurviveManualInput()
    {
        long time = 0;
        var c = new Control(() => time) { Settings = new(Transfer.Warn, 500, 300) };
        var job = c.Begin();
        var a = await c.WaitAsync(job);
        var b = await c.WaitAsync(job, true);
        c.HumanInput();
        Assert.False(c.Valid(a));
        Assert.True(c.Valid(b));
        Assert.Equal(WaitReason.Yield, c.State().State);
        time += 550;
        Assert.Equal(new Availability(WaitReason.Countdown, 250), c.State());
        c.HumanInput();
        time += 300;
        Assert.Equal(WaitReason.Yield, c.State().State);
        time += 501;
        Assert.Equal(WaitReason.Ready, c.State().State);
        Assert.False(c.Valid(a));
        c.Pause();
        Assert.False(c.Valid(b));
        c.TransferNow();
        Assert.Equal(WaitReason.Paused, c.State().State);
        c.Continue();
        c.Moving(true);
        Assert.Equal(WaitReason.Moving, c.State(true).State);
        c.Moving(false);
        Assert.True(c.Valid(await c.WaitAsync(job)));
    }

    [Theory]
    [InlineData(Transfer.Automatic, WaitReason.Ready)]
    [InlineData(Transfer.Explicit, WaitReason.NeedPermission)]
    [InlineData(Transfer.Warn, WaitReason.Ready)]
    public async Task ManualHoldNeverExpiresAndNewJobSupersedesOld(Transfer mode, WaitReason after)
    {
        long time = 0;
        var c = new Control(() => time) { Settings = new(mode) };
        var first = c.Begin();
        var p = await c.WaitAsync(first);
        c.HumanInput();
        time += 50000;
        Assert.Equal(after, c.State().State);
        c.KeepControl();
        var next = c.Begin();
        time += 50000;
        Assert.Equal(WaitReason.NeedPermission, c.State().State);
        c.TransferNow();
        Assert.False(c.End(first));
        Assert.False(c.Valid(p));
        Assert.True(c.Valid(await c.WaitAsync(next)));
    }

    [Fact]
    public async Task PointerChangeAtTimerBoundaryDelaysHandoffButAnExplicitGrantDoesNot()
    {
        long time = 0;
        var control = new Control(() => time) { Settings = new(Transfer.Warn, 60, 90) };
        var job = control.Begin();
        control.NeedForeground(job);
        time = 150;
        int waits = 0;
        var permit = await control.WaitAsync(job, pointerMoved: () => true, waiting: state =>
        {
            Assert.Equal(1, ++waits);
            Assert.Equal(new Availability(WaitReason.Yield, 60), state);
            control.TransferNow();
        });
        Assert.Equal(1, waits);
        Assert.True(control.Valid(permit));
    }

    [Fact]
    public void NoLostNegation()
    {
        Assert.True(Commands.Addressed("Аэрис", "Аэрис, не отправляй файл.", out var body));
        Assert.Equal("не отправляй файл.", body);
        Assert.False(Commands.Addressed("Ян", "Яндекс", out _));
        AgentPlan.AssertRequest("Не нажми на ОК");
        AgentPlan.AssertRequest("Нажми ОК, нет, отмена");
        AgentPlan.AssertRequest("Покажи как включить фильтр");
    }
}
