namespace Aeris.Tests;

public class FragmentPlanTests
{
    const string Read = """
        {"action":"fragment","risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Выделение"}
        """;
    const string Edit = """
        {"action":"revise","target":"fragment","value":"  Солнце\r\nвстаёт ","complete":true,
         "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Изменение выделения"}
        """;

    static Plan? Parse(string row) => Plan.Parse("{\"steps\":[" + row + "]}");

    [Fact]
    public void ReadAndRevisionAreSeparate()
    {
        var read = Assert.Single(Parse(Read)!.Steps);
        var edit = Assert.Single(Parse(Edit)!.Steps);
        Assert.True(read.Passive);
        Assert.False(edit.Passive);
        Assert.Equal("  Солнце\nвстаёт ", edit.Value);
        Assert.Null(Parse(Read + "," + Edit));
        Assert.Null(Parse(Read.Insert(1, "\"target\":\"editor\",")));
        Assert.Null(Parse(Edit.Replace("\"fragment\"", "\"editor\"")));
        Assert.Null(Parse(Edit.Replace("Солнце", "Пароль: скрыть")));
        Assert.Null(Parse(Edit.Replace("Солнце", "Сол\u200bнце")));
        Assert.Null(Parse(Edit.Replace("Солнце", new string('я', TextFragment.MaxContent))));
        foreach (var extra in new[] { "\"position\":2", "\"reference\":\"other\"", "\"path\":\"other\"",
                     "\"offset\":13", "\"expect\":\"готово\"", "\"pixels\":20", "\"fileName\":\"new.txt\"" })
        {
            Assert.Null(Parse(Read.Insert(1, extra + ",")));
            Assert.Null(Parse(Edit.Insert(1, extra + ",")));
        }
        Assert.True(AccessPlan.Permits(AccessPlan.Parse("edit"), edit));
        Assert.False(AccessPlan.Permits(AccessPlan.Parse("selection"), edit));
        Assert.True(AccessPlan.Permits(TaskAccess.Selection, read));
        Assert.False(AccessPlan.Permits(TaskAccess.History, read));
    }

    [Theory]
    [InlineData("Прочитай выделенное")]
    [InlineData("Переформулируй выделенный абзац в этом окне")]
    [InlineData("Здесь есть отмеченный отрывок")]
    [InlineData("Сократи этот фрагмент на экране")]
    [InlineData("Shorten the selected text")]
    public void PartIsNotPermissionToDiscloseTheWhole(string goal)
    {
        AgentPlan.AssertRequest(goal);
        var access = AccessPlan.Parse("edit");
        Assert.False(access.HasFlag(TaskAccess.View));
        Assert.False(AccessPlan.Permits(access, Assert.Single(Parse(Edit)!.Steps) with { Action = ActionKind.Write }));
    }

    [Fact]
    public void RevisionIsOnlyOfferedForTheIsolatedSelection()
    {
        string start = AgentPlan.Prompt("", "", "", "", [ActionKind.Fragment, ActionKind.Read]);
        Assert.Contains("fragment", start);
        Assert.DoesNotContain("revise", start);
        string view = AgentPlan.Prompt("", "", "фрагмент", "", [ActionKind.Answer, ActionKind.Ask], topic: PlanTopic.Fragment);
        Assert.DoesNotContain("revise", view);
        string edit = AgentPlan.Prompt("", "", "фрагмент", "", [ActionKind.Answer, ActionKind.Revise], topic: PlanTopic.Fragment);
        Assert.Contains("revise", edit);
        Assert.DoesNotContain("write", edit);
        Assert.DoesNotContain("click", edit);
    }
}
