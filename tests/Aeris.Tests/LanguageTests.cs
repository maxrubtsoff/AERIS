namespace Aeris.Tests;

public class LanguageTests
{
    static string Step(string target) => $$"""
        {"action":"language","target":"{{target}}","complete":true,"confirm":false,"risk":"low",
         "reversible":true,"others":false,"reason":"Язык ввода"}
        """;

    static Plan? Parse(string row) => Plan.Parse("{\"steps\":[" + row + "]}");

    [Theory]
    [InlineData("current", 2)]
    [InlineData("AVAILABLE", 2)]
    [InlineData("next", 3)]
    [InlineData("Previous", 1)]
    [InlineData("Fr", 0)]
    [InlineData("ko-KR", 2)]
    [InlineData("ES-419", 1)]
    [InlineData("sr-Latn", 3)]
    [InlineData("sr-latn-RS", 3)]
    [InlineData("en", null)]
    [InlineData("fr-CH", null)]
    [InlineData("ja", null)]
    public void MapOnlyToTheCurrentEnumeratedSet(string target, int? index)
    {
        string[] installed = ["fr-CA", "es-419", "ko-KR", "sr-Latn-RS", "en-US", "en-GB"];
        var step = Assert.Single(Parse(Step(target))!.Steps);
        var request = Assert.IsType<InputLanguage>(step.Language);
        Assert.Equal(index, request.Resolve(installed, 2));
        Assert.Null(request.Resolve([], 0));
        Assert.Null(request.Resolve(installed, -1));
        Assert.Null(request.Resolve(installed, installed.Length));
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("act"), step));
        Assert.Equal(step.Passive, AccessPlan.Permits(TaskAccess.View, step));
    }

    [Fact]
    public void CycleAndAmbiguity()
    {
        string[] same = ["de-DE", "de-DE"];
        Assert.Null(InputLanguage.Parse("de-DE")!.Resolve(same, 0));
        Assert.Equal(0, InputLanguage.Parse("next")!.Resolve(same, 1));
        Assert.Equal(1, InputLanguage.Parse("previous")!.Resolve(same, 0));
        Assert.Equal(0, InputLanguage.Parse("next")!.Resolve(["pt-BR"], 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("ru_RU")]
    [InlineData("lang:DE")]
    [InlineData("Ctrl+Shift")]
    [InlineData("0x0409")]
    [InlineData("en|ja")]
    [InlineData("en-gb-")]
    [InlineData("ru--RU")]
    [InlineData("current;other")]
    [InlineData("любой")]
    public void StrictParameter(string target) => Assert.Null(Parse(Step(target)));

    [Fact]
    public void NoArbitraryArgumentsAndNoBatch()
    {
        string row = Step("current");
        foreach (var extra in new[] { "\"value\":\"layout\"", "\"amount\":1", "\"expect\":\"OK\"",
            "\"pixels\":12", "\"reference\":\"w1\"", "\"fileName\":\"new.txt\"" })
            Assert.Null(Parse(row.Insert(1, extra + ",")));
        Assert.Null(Parse(row.Replace("\"complete\":true", "\"complete\":false") + "," + Step("next")));
        Assert.Contains("language", AgentPlan.Prompt("", "", "", "", [ActionKind.Language]));
        Assert.DoesNotContain("language", AgentPlan.Prompt("", "", "", "", [ActionKind.Status]));
    }
}
