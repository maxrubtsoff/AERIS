namespace Aeris.Tests;

public class DeviceTests
{
    static readonly DeviceState Sound = new(DeviceType.Output, "output", "a", true, 37);
    static readonly DeviceState Wireless = new(DeviceType.Radio, "radio.Test", "b", false);
    const string Body = """
        {"action":"device","target":"output","value":"set","amount":42,
        "confirm":false,"risk":"low","reversible":true,"others":false,"reason":"Обратимо","complete":true}
        """;

    static Plan? Parse(string body) => Plan.Parse("{\"steps\":[" + body + "]}");

    [Theory]
    [InlineData(DeviceAction.Set, 25, 25)]
    [InlineData(DeviceAction.Set, 0, 0)]
    [InlineData(DeviceAction.Set, 100, 100)]
    [InlineData(DeviceAction.Increase, 25, 62)]
    [InlineData(DeviceAction.Increase, 80, 100)]
    [InlineData(DeviceAction.Decrease, 25, 12)]
    [InlineData(DeviceAction.Decrease, 50, 0)]
    [InlineData(DeviceAction.Increase, null, 42)]
    [InlineData(DeviceAction.Decrease, null, 32)]
    public void VolumeNeverChangesMute(DeviceAction action, int? amount, int result)
    {
        foreach (bool enabled in new[] { true, false })
        {
            var before = Sound with { Enabled = enabled };
            var change = new DeviceChange(action, amount);
            Assert.Equal(before with { Level = result }, change.Apply(before));
            Assert.Null(change.Apply(Wireless));
        }
    }

    [Fact]
    public void SwitchIsIdempotentAndBoundToOnePhysicalEndpoint()
    {
        var enable = new DeviceChange(DeviceAction.Enable);
        Assert.Equal(Sound, enable.Apply(Sound));
        Assert.Equal(Wireless with { Enabled = true }, enable.Apply(Wireless));
        Assert.Equal(Wireless, new DeviceChange(DeviceAction.Read).Apply(Wireless));
        Assert.False(Sound.OneChange(Sound));
        Assert.False(Sound.OneChange(Sound with { Identity = "x", Level = 41 }));
        Assert.False(Sound.OneChange(Sound with { Level = 29, Enabled = false }));
        Assert.Equal(Risk.High, Wireless.RiskOf(enable.Apply(Wireless)!));
        var input = Sound with { Type = DeviceType.Input, Key = "input" };
        Assert.Equal(Risk.High, input.RiskOf(input with { Enabled = false }));
        Assert.Equal(Risk.High, Sound.RiskOf(Sound with { Level = 99 }));
        Assert.Equal(Risk.Significant, Sound.RiskOf(Sound with { Level = 52 }));
        Assert.Equal(Risk.Low, Sound.RiskOf(Sound with { Level = 40 }));
        Assert.Throws<ArgumentException>(() => Sound.RiskOf(Wireless));
    }

    [Theory]
    [InlineData("42", "-1")]
    [InlineData("42", "101")]
    [InlineData("42", "42.5")]
    [InlineData("42", "\"17\"")]
    [InlineData("42", "42,\"pixels\":5")]
    [InlineData("42", "42,\"id\":\"xyz\"")]
    [InlineData("42", "42,\"command\":\"anything\"")]
    [InlineData("42", "42,\"expect\":\"ok\"")]
    [InlineData("42", "42,\"fileName\":\"abc.txt\"")]
    [InlineData("set", "read")]
    [InlineData("set", "toggle")]
    [InlineData("set", "enable")]
    [InlineData("set", "0")]
    [InlineData("output", "file:///C:/")]
    public void DeviceProtocolRejectsUnexpectedPayloads(string original, string invalid) =>
        Assert.Null(Parse(Body.Replace(original, invalid)));

    [Fact]
    public void AskingForAnInspectionDoesNotGrantWriteAccessToAnyTool()
    {
        var set = Assert.Single(Parse(Body)!.Steps);
        var read = set with { Device = new(DeviceAction.Read), Value = "read" };
        var move = set with { Action = ActionKind.Window, Window = new(Placement.Up), Device = null, Target = "active" };
        Step[] changes = [set, move, new(ActionKind.On, "Индикатор", "", "", set.Impact)];
        foreach (var request in new[] { "Проверь, работает ли сейчас беспроводной модуль.", "Узнай состояние.",
            "Пожалуйста, выясни, как включить.", "Посмотри, включён ли индикатор?", "Как мне включить индикатор?",
            "Видно ли его на экране?", "Насколько громко сейчас?", "Процитируй слова «сверни окно» без выполнения.",
            "На странице расскажи, как включить индикатор.", "Сначала здесь поясни, что значит «поставь метку».",
            "Если возможно, проверь состояние.", "В этом окне объясни надпись «нажми кнопку».",
            "Здесь опиши то, что видно.", "Рядом со мной, пожалуйста, прочитай надпись «выбери меня».",
            "In the current window explain the command «click here».",
            "Сравни две строки на экране", "На сколько процентов сейчас выставлен уровень?", "Please check the status." })
        {
            AgentPlan.AssertRequest(request);
            Assert.True(AccessPlan.Permits(TaskAccess.Tools, read));
            Assert.All(changes, step => Assert.False(AccessPlan.Permits(TaskAccess.Tools, step)));
        }
    }

    [Theory]
    [InlineData("Разложи по порядку и проверь")]
    [InlineData("Выровняй по высоте и доложи")]
    [InlineData("Здесь переведи в другой режим и сравни")]
    [InlineData("Проверь и сравни")]
    [InlineData("В этом окне сначала опиши и нажми на элемент")]
    [InlineData("Здесь поясни, что изменит кнопка и почему")]
    [InlineData("Кто автор? Прочитай и доложи")]
    [InlineData("В окне слева что меняет кнопка «Открой»?")]
    [InlineData("На этой странице сколько заданий в очереди?")]
    [InlineData("В правой панели есть ли метка?")]
    [InlineData("Выбери вариант и скажи, как он называется")]
    [InlineData("Открой пункт без выполнения")]
    [InlineData("Ничего не меняй и проверь")]
    public void VariantsReachTheModelBeforeAnyDeviceChange(string request) => AgentPlan.AssertRequest(request);

    [Theory]
    [InlineData("view", false)]
    [InlineData("act+tools", false)]
    [InlineData("manage", true)]
    [InlineData("view+manage", true)]
    public void DeviceWriteRequiresManagement(string granted, bool expected) =>
        Assert.Equal(expected, AccessPlan.Permits(AccessPlan.Parse(granted), Assert.Single(Parse(Body)!.Steps)));

    [Fact]
    public void ReadOnlyInstructionsCannotEscalateToChangingDevice()
    {
        var proposal = Assert.Single(Parse(Body)!.Steps);
        var read = Assert.Single(Parse(Body.Replace("\"set\",\"amount\":42", "\"read\""))!.Steps);
        Assert.Equal(new DeviceChange(DeviceAction.Set, 42), proposal.Device);
        Assert.True(read.Passive);
        foreach (var request in new[] { "Прочитай сообщение", "Объясни, как убрать шум", "Что тут происходит?",
            "Не трогай настройки", "Уровень не меняй", "Погромче… нет, оставь как есть", "Передумал",
            "Как включить звук?", "Почему всё тихо?", "Стоит ли сейчас что-то менять?" })
        {
            AgentPlan.AssertRequest(request);
            Assert.True(AccessPlan.Permits(TaskAccess.Tools, read));
            Assert.False(AccessPlan.Permits(TaskAccess.Tools, proposal));
        }
        foreach (var request in new[] { "Потише", "Сделай музыку погромче", "Мне плохо слышно", "Верни на сорок два" })
        {
            AgentPlan.AssertRequest(request);
            Assert.True(AccessPlan.Permits(AccessPlan.Parse("manage"), proposal));
        }
        Assert.Null(Parse(Body + "," + Body));
        Assert.False(new DeviceChange(DeviceAction.Increase, 0).Valid);
        Assert.Null(new DeviceChange(DeviceAction.Decrease, 0).Apply(Sound));
    }
}
