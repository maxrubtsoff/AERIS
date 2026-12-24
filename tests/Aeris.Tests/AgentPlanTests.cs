using System.Text.Json;

namespace Aeris.Tests;

public sealed class AgentPlanTests
{
    internal static Step? Parse(string action, string target, string value = "", int? amount = null,
        string? reference = null, string? launch = null, bool complete = false, bool newWindow = false)
    {
        Dictionary<string, object> row = new()
        {
            ["action"] = action, ["target"] = target, ["value"] = value,
            ["risk"] = "low", ["confirm"] = false, ["reversible"] = true,
            ["others"] = false, ["reason"] = "Локальное действие"
        };
        if (reference != null) row["reference"] = reference;
        if (amount.HasValue) row["amount"] = amount.Value;
        if (launch != null) row["launch"] = launch;
        if (newWindow) row["newWindow"] = true;
        if (complete) row["complete"] = true;
        return Plan.Parse(JsonSerializer.Serialize(new { steps = new[] { row } }))?.Steps.SingleOrDefault();
    }

    [Theory]
    [InlineData("Нарисуй жёлтый квадрат и покажи результат")]
    [InlineData("Пусть это станет вдвое меньше. Нет, треть от текущего размера")]
    [InlineData("Сначала напомни, что я просил, затем открой приложение")]
    [InlineData("Перенеси подпись сюда, само окно не двигай")]
    [InlineData("Не запускай редактор. Я спросил только как он называется")]
    public void FullUtteranceEntersTheSameProtocol(string text) => AgentPlan.AssertRequest(text);

    [Fact]
    public void AnAsideIsAnExplicitTextOnlyChoiceDuringAnOrdinaryDecision()
    {
        Assert.DoesNotContain(AccessPlan.InitialTools(true), t => t.Action == ActionKind.Aside);
        Assert.Contains(AccessPlan.InitialTools(false, allowAside: true), t => t.Action == ActionKind.Aside);
        var aside = Parse("aside", "", "Минут в часе шестьдесят.")!;
        Assert.True(aside.Passive);
        Assert.True(AccessPlan.Permits(TaskAccess.None, aside));
        Assert.False(AccessPlan.Permits(TaskAccess.View, aside));
        Assert.Null(Parse("aside", "кнопка", "ответ"));
        Assert.Null(Parse("aside", ""));
        Assert.Null(Parse("aside", "", "ответ", launch: "Редактор"));
    }

    [Fact]
    public void GrantsComposeWithoutTurningObservationIntoControl()
    {
        var tools = Parse("read", "tools+view")!.Access;
        var action = Parse("read", "act+tools")!.Access;
        var open = Parse("open", "Редактор")!;
        Assert.False(AccessPlan.Permits(tools, open));
        Assert.True(AccessPlan.Permits(action, open));
        Assert.False(action.HasFlag(TaskAccess.Clipboard));
        Assert.False(action.HasFlag(TaskAccess.Manage));
        Assert.True(AccessPlan.Parse("act+manage").HasFlag(TaskAccess.Tools));
        Assert.False(AccessPlan.Permits(action, Parse("read", "act")!));
        Assert.Null(Parse("read", "selection+act"));
        Assert.Null(Parse("read", "act+pay"));
        Assert.Null(Parse("read", "history+view"));
        Assert.Null(Parse("read", "manage+tools"));
        Assert.Null(Parse("read", "view", launch: "Редактор"));
        Assert.Null(Parse("read", "act", launch: @"C:\tools\tool.exe"));
        Assert.Equal("Редактор", Parse("read", "act", launch: "Редактор")!.Launch);
        Assert.True(Parse("read", "act", launch: "Редактор", complete: true)!.Complete);
        Assert.Null(Parse("read", "act", complete: true));
        Assert.True(Parse("read", "act", launch: "Редактор", newWindow: true)!.NewWindow);
        Assert.Null(Parse("open", "Редактор", newWindow: true));
        Assert.Null(Parse("read", "act", newWindow: true));
        Assert.Null(Parse("click", "Обзор", newWindow: true));
        Assert.Null(Parse("read", "act+tools", launch: "Редактор", complete: true));
    }

    [Theory]
    [InlineData("ctrl+shift+left", true)]
    [InlineData("ctrl+f", true)]
    [InlineData("shift+tab", true)]
    [InlineData("pageup", true)]
    [InlineData("enter", true)]
    [InlineData("ctrl+v", true)]
    [InlineData("ctrl+z", true)]
    [InlineData("ctrl+alt+delete", false)]
    [InlineData("alt+f4", false)]
    [InlineData("alt+tab", false)]
    [InlineData("right;enter", false)]
    [InlineData("win+r", false)]
    [InlineData("0x041", false)]
    public void KeyboardHasNoRawKeyOrShellEscape(string target, bool valid) =>
        Assert.Equal(valid, Parse("key", target) != null);

    [Fact]
    public void ProtocolNamesSurviveRedactionButUntrustedToolArgumentsDoNot()
    {
        PlanTool[] tools = [ActionKind.Key, ActionKind.Tap, new(ActionKind.Open, "password: abcdef"), ActionKind.Stroke];
        var request = Plan.Agent("test", "", "", "", "", tools, default, 0, 0, null, "");
        using var doc = JsonDocument.Parse(request.Data);
        var available = doc.RootElement.GetProperty("available").GetString();
        Assert.Equal($"key tap open({Privacy.Hidden}) stroke", available);
        Assert.DoesNotContain("abcdef", Plan.WithTools(request.Data, tools));
    }

    [Fact]
    public async Task MouseMotionAndHumanInputHaveDifferentRecovery()
    {
        long time = 0;
        var control = new Control(() => time) { Settings = new(Transfer.Automatic, 400, 0) };
        var job = control.Begin();
        var original = await control.WaitAsync(job);
        control.HumanInput(true);
        time += 300;
        var after = await control.WaitAsync(job);
        Assert.False(control.Valid(original));
        Assert.True(control.OnlyMotionSince(original, after));
        control.HumanInput();
        control.HumanInput(true);
        time += 500;
        var newPermit = await control.WaitAsync(job);
        Assert.False(control.OnlyMotionSince(after, newPermit));
        control.Stop();
        Assert.False(control.OnlyMotionSince(original, newPermit));
    }

    [Fact]
    public void PointerMotionDoesNotReplaceTheExpectedOutline()
    {
        var plan = Plan.Parse("""
            {"steps":[{"action":"stroke","motion":"stretch","target":"auto",
            "value":"uniform 200,100 800,400 200,700 200,100",
            "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Локальный ввод"}]}
            """);
        var step = Assert.Single(plan!.Steps);
        Assert.Equal(StrokeMotion.Stretch, step.Motion);
        var area = new Box(-1500, 40, -99, 1041);
        var result = step.Path!.Map(area);
        var drag = step.Path.Gesture(area, true);
        Assert.Equal(2, drag.Length);
        Assert.Equal(new Pixel(result.Min(p => p.X), result.Min(p => p.Y)), drag[0]);
        Assert.Equal(new Pixel(result.Max(p => p.X), result.Max(p => p.Y)), drag[1]);
        Assert.Equal(result, step.Path.Gesture(area, false));
        Assert.All(drag, p => Assert.True(area.Contains(p)));
        Assert.Empty(Parse("stroke", "auto", "5,5 5,10 5,20")!.Path!.Gesture(area, true));
    }

    [Theory]
    [InlineData(2001, 1001)]
    [InlineData(1001, 2001)]
    public void GestureAndCoordinateSpaceAreIndependent(int width, int height)
    {
        const string shape = "200,200 800,200 800,500 200,500 200,200";
        var area = new Box(-500, 60, width - 500, height + 60);
        var plan = Plan.Parse("""
            {"steps":[{"action":"stroke","motion":"stretch","target":"auto",
            "coordinates":"uniform","value":"200,200 800,200 800,500 200,500 200,200",
            "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Рисование"}]}
            """);
        var path = Assert.Single(plan!.Steps).Path!;
        var drag = path.Gesture(area, true);
        Assert.Equal(600, drag[1].X - drag[0].X);
        Assert.Equal(300, drag[1].Y - drag[0].Y);
        var direct = ScreenPath.Parse(ActionKind.Stroke, "auto", shape, PathCoordinates.Screen)!;
        Assert.Equal(ScreenPath.Parse(ActionKind.Stroke, "auto", shape)!.Map(area), direct.Map(area));
        Assert.NotEqual(path.Map(area), direct.Map(area));
        Assert.Null(ScreenPath.Parse(ActionKind.Stroke, "auto", "uniform " + shape, PathCoordinates.Screen));
        Assert.Null(Plan.Parse("""
            {"steps":[{"action":"tap","target":"icon","coordinates":"uniform","value":"50,50",
            "risk":"low","confirm":false,"reversible":true,"others":false,"reason":"Проверка"}]}
            """));
    }

    [Fact]
    public void PathsRemainInTheSameCropAndKeepCorners()
    {
        var step = Parse("stroke", "#ffcc00", "0,0 1000,0 1000,1000 0,1000 0,0")!;
        var area = new Box(-1200, 40, -700, 540);
        var points = step.Path!.Map(area);
        var trace = ScreenPath.Interpolate(points, 6);
        Assert.Equal(0xFFCC00, step.Path.Color);
        Assert.Equal(trace[0], trace[^1]);
        Assert.All(points, p => Assert.Contains(p, trace));
        Assert.All(trace, p => Assert.True(area.Contains(p)));
        Assert.Null(Parse("stroke", "auto", "50,50 1001,500"));
        Assert.Null(Parse("tap", "icon circle", "5,5 5,6"));
        Assert.Null(Parse("stroke", "#123456", "200,200 200,200"));
        Assert.False(AccessPlan.Permits(TaskAccess.View, step));
    }

    [Theory]
    [InlineData(1601, 901)]
    [InlineData(901, 1601)]
    [InlineData(1920, 1080)]
    public void UniformStrokesKeepAspectAndLocationOnAnyMonitor(int width, int height)
    {
        const string vertices = "100,300 400,300 400,450";
        var area = new Box(-width, 60, 0, 60 + height);
        var original = Parse("stroke", "auto", vertices)!.Path!.Map(area);
        var fit = Parse("stroke", "auto", "uniform " + vertices)!.Path!.Map(area);
        Assert.All(fit, p => Assert.True(area.Contains(p)));
        Assert.InRange(Math.Abs(fit[1].X - fit[0].X - 2 * (fit[2].Y - fit[1].Y)), 0, 2);
        Assert.InRange(Math.Abs(fit[0].X + fit[2].X - original[0].X - original[2].X), 0, 2);
        Assert.InRange(Math.Abs(fit[0].Y + fit[2].Y - original[0].Y - original[2].Y), 0, 2);
        Assert.Null(Parse("tap", "icon brush", "uniform 100,200"));
        Assert.Null(Parse("stroke", "auto", "uniform 100,200"));
    }

    [Theory]
    [InlineData("Показание 7", "77", true)]
    [InlineData("75%", "80%", true)]
    [InlineData("75%", "80", false)]
    [InlineData("7", "7.0", false)]
    [InlineData("-0,25", "-0.25", false)]
    [InlineData("10:45", "10:46", false)]
    [InlineData("15", "Заявка 16", false)]
    public void OnlyADistinctReadingCanSupportAnotherIncrement(string prior, string next, bool changed) =>
        Assert.Equal(changed, StatusEvidence.DifferentReading(prior, next));

    [Fact]
    public void NoScreenObservationCanAddARecipient()
    {
        var op = new Operation(new("editor", "window"), Effect.Message, "key", "version", "Отправить", "", "")
            { Subject = "Анне", Content = "Ответ" };
        var ticket = new DirectRequest("send", "Анне", "Ответ");
        Assert.NotNull(RequestPolicy.Blocked("Отправь Анне Ответ", op));
        Assert.NotNull(RequestPolicy.Blocked("Отправь Ответ", op, ticket));
        Assert.NotNull(RequestPolicy.Blocked("Отправь Анне Ответ", op with { Subject = "Борису" }, ticket));
        Assert.Null(RequestPolicy.Blocked("Отправь Анне Ответ", op, ticket));
    }
}
