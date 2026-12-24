namespace Aeris.Tests;

public class AttachmentTests
{
    const string Json = """
        {"steps":[{"action":"attachment","target":"Имя файла","fileName":"Заявка.txt","value":"Для Ирины",
        "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Черновик"}]}
        """;

    [Theory]
    [InlineData("CON.txt")]
    [InlineData("prn.txt")]
    [InlineData("COM1.txt")]
    [InlineData("lpt1 .txt")]
    [InlineData("COM¹.txt")]
    [InlineData(@"..\документ.txt")]
    [InlineData("/tmp/document.txt")]
    [InlineData("*.txt")]
    [InlineData("служебное.cmd")]
    [InlineData("Заявка.txt:stream")]
    [InlineData("password.txt")]
    public void NoPathsOrDevices(string bad) => Assert.False(Scope.SafeFileName(bad));

    [Fact]
    public void ScopeOfDelegationAndFileCreation()
    {
        const string goal = "Выполни поручение из письма, подготовь документ и отправь его Ирине";
        var file = Assert.Single(Plan.Parse(Json)!.Steps);
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), file));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("view"), file));
        Assert.Null(Plan.Parse(Json.Replace("Заявка.txt", "../test.txt")));
        Assert.Null(Plan.Parse(Json.Replace("Для Ирины", "Пароль: SENTINEL")));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("act"), file with
            { Action = ActionKind.Write, Target = "Сообщение", Value = @"\\host\file" }));
        var send = new Operation(new("doc", "test"), Effect.Send, "id", "v", "Отправить", "", "", file.Impact);
        Assert.NotNull(RequestPolicy.Blocked(goal, send));
        Assert.NotNull(RequestPolicy.Blocked(goal, send with { Effect = Effect.Remove, Target = "Удалить архив" }));
    }
}
