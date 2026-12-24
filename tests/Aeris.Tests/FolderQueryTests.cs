namespace Aeris.Tests;

public class FolderQueryTests
{
    const string Row = """
        {"action":"files","target":"Мой Склад","value":"newest","complete":true,
         "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Выбрать по времени"}
        """;

    static string With(string fields) => Row.Replace("\"risk\":", fields + ",\"risk\":");
    static Plan? Parse(string row) => Plan.Parse("{\"steps\":[" + row + "]}");

    [Theory]
    [InlineData("count")]
    [InlineData("list")]
    [InlineData("single")]
    [InlineData("newest")]
    [InlineData("oldest")]
    [InlineData("largest")]
    [InlineData("smallest")]
    public void ReadsOnlyNamedFolders(string value)
    {
        var step = Assert.Single(Parse(Row.Replace("newest", value))!.Steps);
        Assert.True(step.Passive);
        Assert.Equal(Enum.Parse<FileChoice>(value, true), step.Files!.Choice);
        Assert.True(FolderQuery.Named("Проверь «Мой склад»", step.Target));
        Assert.False(FolderQuery.Named("Проверь Мой складской отсек", step.Target));
        Assert.False(FolderQuery.Named("Проверь чужой склад", step.Target));
        Assert.False(AccessPlan.Permits(TaskAccess.Tools, step with { Impact = step.Impact with { Confirm = true } }));
    }

    [Fact]
    public void ExactExtensionAndLiteralSubstring()
    {
        var step = Assert.Single(Parse(With("\"extension\":\"Csv\",\"reference\":\"Год-17\""))!.Steps);
        var query = step.Files!;
        Assert.True(query.Matches("Отчёт за год-17.CSV"));
        Assert.False(query.Matches("Отчёт за год-17.csv.exe"));
        Assert.False(query.Matches("Отчёт за год-18.csv"));
        Assert.False(query.Matches("Отчёт за год-17"));
        Assert.Contains(query.Contains!, "Где в Мой Склад файл ГОД-17?", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(query.Contains!, "Где в Мой Склад файл за июнь?", StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("\"destination\":\"мой-склад\"")]
    [InlineData("\"destination\":\"X:/out\"")]
    [InlineData("\"destination\":\"\"")]
    [InlineData("\"destination\":null")]
    [InlineData("\"reference\":\"../сводка\"")]
    [InlineData("\"reference\":\"Один:два\"")]
    [InlineData("\"reference\":\"*\"")]
    [InlineData("\"reference\":\" пароль qwerty\"")]
    [InlineData("\"reference\":\"secret=abc\"")]
    [InlineData("\"reference\":\"   \"")]
    [InlineData("\"reference\":false")]
    [InlineData("\"extension\":\"..txt\"")]
    [InlineData("\"extension\":\"*\"")]
    [InlineData("\"extension\":\"\"")]
    [InlineData("\"extension\":\"doc?\"")]
    [InlineData("\"extension\":\"abc/123\"")]
    [InlineData("\"extension\":null")]
    [InlineData("\"fileName\":\"new.txt\"")]
    [InlineData("\"replace\":true")]
    [InlineData("\"path\":\"/tmp\"")]
    [InlineData("\"expect\":\"готово\"")]
    public void NoPathsOrUnrelatedOptions(string field) => Assert.Null(Parse(With(field)));

    [Fact]
    public void CannotPerformBulkOrChainedChanges()
    {
        Assert.Null(Parse(Row + "," + Row));
        Assert.Null(Parse(Row.Replace("true,", "false,")));
        Assert.Null(Parse(Row.Replace("Мой Склад", "../storage")));
        Assert.Null(Parse(Row.Replace("newest", "erase")));
        foreach (var choice in new[] { "count", "list" })
            Assert.Null(Parse(With("\"destination\":\"Восток\"").Replace("newest", choice)));
        var tool = new PlanTool(ActionKind.Files, "Мой Склад");
        Assert.Contains("files —", AgentPlan.Prompt("цель", "", "", "", [tool]));
        Assert.DoesNotContain("files —", AgentPlan.Prompt("цель", "", "", "", [ActionKind.Transform]));
    }

    [Theory]
    [InlineData("Скопируй свежий из Мой склад в Восток", true)]
    [InlineData("Сделай копию самого нового. Источник Мой Склад, получатель Восток", true)]
    [InlineData("Покажи данные в Мой Склад и Восток", false)]
    [InlineData("Сколько файлов в Мой Склад и Восток?", false)]
    [InlineData("Скопируй свежий из Мой Склад в Восточный", false)]
    [InlineData("Скопируй свежий в Восток", false)]
    [InlineData("Не копируй из Мой Склад в Восток", false)]
    [InlineData("Отменяю, нет, ни в Мой Склад, ни в Восток", false)]
    [InlineData("Процитируй «Скопируй из Мой Склад в Восток»", false)]
    public void BothFoldersInTheRequestAndMandatoryHighRiskReview(string goal, bool allowed)
    {
        var step = Assert.Single(Parse(With("\"destination\":\"Восток\""))!.Steps);
        Assert.False(step.Passive);
        AgentPlan.AssertRequest(goal);
        if (allowed)
        {
            Assert.True(FolderQuery.Named(goal, step.Files!.Folder));
            Assert.True(FolderQuery.Named(goal, step.Files.Destination!));
        }
        Assert.False(AccessPlan.Permits(TaskAccess.Tools, step));
        var op = new Operation(new("files", "test"), Effect.CopyFile, "id", "v", "копия", "", "", step.Impact);
        Assert.Equal(Risk.High, RiskPolicy.Review(op).Level);
    }
}
