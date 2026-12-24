using Aeris.Core;

namespace Aeris.Tests;

public sealed class FreefallStage4Tests
{
    [Fact]
    public void LookSupportsOptionalCoordinateZoomRegion()
    {
        const string validZoom = """
            {"steps":[{"action":"look","target":"","value":"100,200 400,500","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        var parsed = Plan.Parse(validZoom, constrained: true, compact: true);
        Assert.NotNull(parsed);
        Assert.Equal(ActionKind.Look, parsed!.Steps[0].Action);
        Assert.Equal("100,200 400,500", parsed.Steps[0].Value);

        var norm = ScreenPath.ParseRegion(parsed.Steps[0].Value);
        Assert.NotNull(norm);
        var mapped = ScreenPath.MapRegion(new Box(100, 50, 1100, 1050), norm!.Value);
        Assert.True(mapped.Left >= 199 && mapped.Left <= 201);
        Assert.True(mapped.Top >= 249 && mapped.Top <= 251);
        Assert.True(mapped.Width >= 298 && mapped.Width <= 303);
        Assert.True(mapped.Height >= 298 && mapped.Height <= 303);

        // Plain look without value still parses.
        const string plainLook = """
            {"steps":[{"action":"look","target":"","value":"","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        Assert.NotNull(Plan.Parse(plainLook, constrained: true, compact: true));

        // Too-small or inverted regions are rejected.
        Assert.Null(ScreenPath.ParseRegion("100,100 105,105"));
        Assert.Null(ScreenPath.ParseRegion("500,500 200,200"));
        Assert.Null(ScreenPath.ParseRegion("0,0 1001,500"));
        const string badZoom = """
            {"steps":[{"action":"look","target":"","value":"500,500 200,200","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        Assert.Null(Plan.Parse(badZoom, constrained: true, compact: true));
    }

    [Fact]
    public void NoteParsesAndRespectsPrivacyAndExclusionsInSessionContext()
    {
        const string validNote = """
            {"steps":[{"action":"note","target":"","value":"Итоговая сумма 4850 ₽ для счёта","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        var parsed = Plan.Parse(validNote, constrained: true, compact: true);
        Assert.NotNull(parsed);
        Assert.Equal(ActionKind.Note, parsed!.Steps[0].Action);
        Assert.True(parsed.Steps[0].Passive);

        // Local file paths and empty values are rejected in notes.
        const string pathNote = """
            {"steps":[{"action":"note","target":"","value":"C:\\Users\\secret\\file.txt","expect":"","complete":false,"risk":"low","effect":"local","reason":""}]}
            """;
        Assert.Null(Plan.Parse(pathNote, constrained: true, compact: true));

        var boundaries = new Boundaries();
        var ctx = new SessionContext(boundaries);
        var bank = new Surface("BankApp", "Account");
        var calc = new Surface("Calculator", "Calc");
        ctx.RecordNote("Баланс 1200", bank);
        ctx.RecordNote("Курс 90", calc);

        var prompt = ctx.ForPrompt();
        Assert.Contains("Заметки сеанса:", prompt);
        Assert.Contains("Баланс 1200", prompt);
        Assert.Contains("Курс 90", prompt);

        // R38 exclusion immediately purges notes from excluded surface.
        boundaries.Ignore(new(ExclusionType.Application, bank.App));
        ctx.ForgetExcluded();
        var filtered = ctx.ForPrompt();
        Assert.DoesNotContain("Баланс 1200", filtered);
        Assert.Contains("Курс 90", filtered);

        // R04 End clears all notes.
        ctx.Clear();
        Assert.DoesNotContain("Курс 90", ctx.ForPrompt());
    }
}
