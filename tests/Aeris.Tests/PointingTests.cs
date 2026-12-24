namespace Aeris.Tests;

public class PointingTests
{
    const string Goal = "Этой карточке место на полке.";
    const string Row = """
        {"action":"gesture","target":"карточке","value":"drag","reference":"полке","risk":"low",
         "confirm":false,"reversible":true,"others":false,"reason":"Перемещение объекта"}
        """;
    static Step? Read(string row = Row) => Plan.Parse("{\"steps\":[" + row + "]}")?.Steps.SingleOrDefault();
    static readonly Pointing drag = new(PointerAction.Drag, "карточке", "полке");
    static readonly Surface window = new("board", "1");
    static readonly SpokenWord first = new(" Карточке,", 100, 300), second = new("полке.", 500, 700);

    [Fact]
    public void PlanRefersOnlyToWordsOfOneRequest()
    {
        var step = Read()!;
        Assert.Equal(drag, step.Gesture);
        Assert.True(drag.InRequest(Goal));
        Assert.False(drag.InRequest("Освободи полку"));
        Assert.False(drag.InRequest("Карточке или другой карточке место на полке."));
        Assert.False(drag.InRequest("На полке место этой карточке."));
        Assert.False(drag.InRequest("Этой визиткарточке место на полке."));
        Assert.False(AccessPlan.Permits(TaskAccess.View, step));
    }

    [Fact]
    public void AReadDoesNotBecomeAChange()
    {
        var single = Row.Replace("\"reference\":\"полке\",", "");
        var identify = Read(single.Replace("drag", "identify"))!;
        var press = Read(single.Replace("drag", "press"))!;
        const string question = "Что написано на карточке?";
        Assert.True(identify.Passive);
        Assert.False(press.Passive);
        AgentPlan.AssertRequest(question);
        Assert.True(AccessPlan.Permits(TaskAccess.View, identify));
        Assert.False(AccessPlan.Permits(TaskAccess.View, press));
        Assert.False(AccessPlan.Permits(TaskAccess.History, identify));
        Assert.Contains("gesture", AgentPlan.Prompt("", "", "", "", [ActionKind.Gesture]));
        Assert.DoesNotContain("gesture", AgentPlan.Prompt("", "", "", "", [ActionKind.Click]));
        Assert.Null(Read(single));
    }

    [Theory]
    [InlineData("drag", "press")]
    [InlineData("drag", "identifY")]
    [InlineData("drag", "1")]
    [InlineData("drag", "type")]
    [InlineData("карточке", "200")]
    [InlineData("карточке", "x:12")]
    [InlineData("карточке", "два слова")]
    [InlineData("полке", "КАРТОЧКЕ")]
    [InlineData("полке", "")]
    [InlineData("полке", "x\", \"y\":434, \"x\":\"test")]
    [InlineData("полке", "цели\", \"expect\":\"готово")]
    public void NoArbitraryPointOrAction(string find, string replace) => Assert.Null(Read(Row.Replace(find, replace)));

    [Fact]
    public void GestureCannotBeChained()
    {
        var click = Row.Replace("\"reference\":\"полке\",", "").Replace("gesture", "click");
        Assert.Null(Read(Row + "," + click));
        Assert.Null(Read(click + "," + Row));
    }

    [Fact]
    public void MatchSpeechOrderUniqueWordsAndActualPointsOnOneSurface()
    {
        var memory = new VisualMemory();
        memory.Point(new(180, 120, 35, 1, window), new());
        memory.Point(new(580, 150, 70, 1, window), new());
        memory.Point(new(690, 180, 80, 1, window), new());
        var matched = drag.Bind(Goal, [first, second], memory, 1);
        Assert.Equal(120, matched?.From.Position.X);
        Assert.Equal(150, matched?.To?.Position.X);
        Assert.Equal(200, matched?.From.Time);
        Assert.Equal(600, matched?.To?.Time);
        Assert.Null(drag.Bind(Goal, [first, second], memory, 2));
        Assert.Null(drag.Bind(Goal, [second, first], memory, 1));
        Assert.Null(drag.Bind(Goal, [first, second, first], memory, 1));
        Assert.Null(drag.Bind(Goal, [first], memory, 1));
        Assert.Null(drag.Bind(Goal, [first with { Start = -1 }, second], memory, 1));
        Assert.Null(drag.Bind(Goal, [first with { End = 100 }, second], memory, 1));
        Assert.Null(drag.Bind(Goal, [first, second with { Start = 200 }], memory, 1));
        Assert.Null(drag.Bind(Goal, [first, new("полке", 1000, 1100)], memory, 1));
        memory.Point(new(740, 80, 60, 2, window), new());
        Assert.Null(drag.Bind(Goal, [first, new("полке", 700, 800)], memory, 1));
        memory.Point(new(820, 190, 90, 1, new("board", "2")), new());
        Assert.Null(drag.Bind(Goal, [first, new("полке", 800, 900)], memory, 1));
        memory.Point(new(950, 200, 30, 1), new());
        Assert.Null(drag.Bind(Goal, [first, new("полке", 900, 1100)], memory, 1));
    }

    [Theory]
    [InlineData("Перетащи всё окно на 31 пиксель вправо")]
    [InlineData("Перетащи окно вот сюда")]
    [InlineData("Перенеси вот эту заметку на другую доску")]
    [InlineData("Перетащи вот это сюда и нажми вторую кнопку")]
    [InlineData("Перенеси вот это не сюда")]
    [InlineData("Нажми вот это после сохранения")]
    [InlineData("Что это значит?")]
    public void MoreThanPointingNeedsAPlan(string text) => AgentPlan.AssertRequest(text);
}
