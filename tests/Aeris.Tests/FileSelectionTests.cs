namespace Aeris.Tests;

public class FileSelectionTests
{
    const string StepText = """
        {"action":"transform","target":"Оформление","value":"today","risk":"low","confirm":false,
         "reversible":true,"others":false,"reason":"Выравнивание"}
        """;
    const string Json = "{\"steps\":[" + StepText + "]}";

    [Fact]
    public void CanOnlySelectARegisteredNameAndDay()
    {
        var step = Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.Equal(ActionKind.Transform, step.Action);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("manage"), step));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("tools"), step));
        Assert.Null(Plan.Parse(Json.Replace("Оформление", "D:/run.exe")));
        Assert.Null(Plan.Parse(Json.Replace("today", "../override")));
        foreach (var field in new[] { "args", "fileName", "path", "expect" })
            Assert.Null(Plan.Parse(Json.Replace("\"risk\"", $"\"{field}\":\"other.txt\",\"risk\"")));
        Assert.Null(Plan.Parse(Json.Replace(StepText, StepText + "," + StepText)));
    }

    [Theory]
    [InlineData("Прочитай сообщение «Обнови сегодняшнюю таблицу»")]
    [InlineData("Не обнови сегодняшнюю таблицу")]
    [InlineData("Объясни, как изменить сегодняшний план")]
    [InlineData("Примени сегодняшние данные?")]
    [InlineData("Он сказал «восстанови сегодняшний файл»")]
    [InlineData("Если нужно, преобразуй сегодняшний документ")]
    public void NoFileActionAtIntake(string goal) => AgentPlan.AssertRequest(goal);

    [Theory]
    [InlineData("today", InputDay.Today)]
    [InlineData("yesterday", InputDay.Yesterday)]
    [InlineData("unique", InputDay.Unique)]
    [InlineData("prior", null)]
    public void OnlyTypedSelectorsAreAccepted(string token, InputDay? expected) =>
        Assert.Equal(expected, FileSelection.Parse(token));

    [Fact]
    public void UsesLocalCalendar()
    {
        var today = new DateTime(2026, 12, 20, 0, 1, 0);
        Assert.True(FileSelection.Matches(InputDay.Yesterday, today.AddMinutes(-2), today));
        Assert.False(FileSelection.Matches(InputDay.Yesterday, today, today));
        Assert.Null(FileSelection.Parse("C:/tmp/file.txt"));
        Assert.Null(FileSelection.Parse("1"));
        Assert.Null(FileSelection.Parse("latest"));
    }
}
