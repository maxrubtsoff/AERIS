namespace Aeris.Tests;

public class Stage4Tests
{
    [Theory]
    [InlineData("500,300", null)]
    [InlineData("right 500,300", MouseOperation.Context)]
    [InlineData("double 500,300", MouseOperation.Double)]
    [InlineData("hover 500,300", MouseOperation.Hover)]
    public void TapParsesCoordinateButtonModifiers(string value, MouseOperation? expected)
    {
        var step = AgentPlanTests.Parse("tap", "область", value);
        Assert.NotNull(step);
        Assert.NotNull(step!.Path);
        Assert.Equal(expected, step.Path!.Button);
        Assert.Single(step.Path.Map(new Box(0, 0, 1000, 1000)));
    }

    [Theory]
    [InlineData("middle 500,300")]
    [InlineData("right 500,300 600,400")]
    [InlineData("double 1001,300")]
    public void TapRejectsInvalidModifiersOrCoordinates(string value)
    {
        Assert.Null(AgentPlanTests.Parse("tap", "область", value));
    }

    [Fact]
    public void ProgressChecksStopsLoopsAndResetsAfterVerifiedProgress()
    {
        var progress = new ProgressChecks();
        var step = AgentPlanTests.Parse("click", "@BCDFGHJLMN")!;

        Assert.True(progress.TryStart(step, "w1/v1"));
        Assert.False(progress.TryStart(step, "w1/v1")); // exact duplicate on same state blocked

        progress.NotStarted(step, "w1/v1");
        Assert.True(progress.TryRecover(step));
        Assert.False(progress.TryRecover(step)); // second failure without progress stops loop

        progress.Advanced();
        Assert.True(progress.TryRecover(step)); // recovery budget restored after progress
    }

    [Fact]
    public void SessionContextPreservesPriorGoalAndActionsAcrossOnTheFlyCorrection()
    {
        var boundaries = new Boundaries();
        var session = new SessionContext(boundaries);
        var app = new Surface("notepad", "w1");

        session.RecordWindow(app, "Заметки — Блокнот", 10);
        session.RecordUser("Запиши два пункта и сохрани черновик", isCorrection: false, app, 20);
        session.RecordAction("write", "Редактор", "Проверено. Текст изменён.", app, 30);
        session.RecordUser("Нет, второй пункт исправь на вторник", isCorrection: true, app, 40);

        var summary = session.ForPrompt();
        Assert.Contains("Запиши два пункта", summary);
        Assert.Contains("Нет, второй пункт исправь на вторник", summary);
        Assert.Contains("Проверено. Текст изменён.", summary);
    }
}
