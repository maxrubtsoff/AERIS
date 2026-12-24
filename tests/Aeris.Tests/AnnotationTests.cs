namespace Aeris.Tests;

public class AnnotationTests
{
    const string Edit = """
        {"steps":[{"action":"annotate","target":"text","value":"edit","x":100,"y":0,
        "color":"#08B7f0","scale":150,"bold":true,"risk":"low","confirm":false,
        "others":false,"reversible":true,"reason":"Оформление"}]}
        """;

    [Fact]
    public void ChangesAccumulateWithoutReplacingTheResult()
    {
        var step = Assert.Single(Plan.Parse(Edit)!.Steps);
        Assert.True(step.Passive);
        var edit = Assert.IsType<AnnotationEdit>(step.Annotation);
        Assert.Null(edit.Caption);
        var first = new AnnotationStyle().Apply(edit);
        var second = first.Apply(new(AnnotationTarget.Text, AnnotationAction.Edit) { Dx = -16, Dy = 30 });
        Assert.Equal("#08B7f0", second.Color);
        Assert.True(second.Bold);
        Assert.Equal(32, second.Size);
        var area = new Box(-2300, -180, -300, 900);
        Assert.Equal(new Pixel(-724, -135), second.Place(area, 400, 150, new(0, 0), 1.5));
        var left = second.Apply(new(AnnotationTarget.Text, AnnotationAction.Edit) { X = 0 });
        Assert.Equal(new Pixel(-2300, -135), left.Place(area, 400, 150, new(0, 0), 1.5));
        Assert.Equal(new AnnotationStyle(), left.Apply(new(AnnotationTarget.Text, AnnotationAction.Reset)));
    }

    [Fact]
    public void StrictAndOrdinaryProvidersUseTheSameEdit()
    {
        string strict = Edit.Replace("\"x\":100", "\"shape\":null,\"size\":null,\"caption\":null,\"x\":100");
        Assert.Null(Plan.Parse(strict));
        Assert.Equal(Plan.Parse(Edit)!.Steps[0], Plan.Parse(strict, true)!.Steps[0]);
        Assert.NotNull(Plan.Parse(Edit.Replace("\"text\"", "\"marker\"").Replace("\"x\":100", "\"shape\":\"oval\"")));
        Assert.NotNull(Plan.Parse(Edit.Replace("\"edit\"", "\"replace\",\"caption\":\"Смета\"")));
    }

    [Theory]
    [InlineData("\"x\":100", "\"x\":101")]
    [InlineData("\"x\":100", "\"x\":\"50\"")]
    [InlineData("\"x\":100", "\"dx\":-4097")]
    [InlineData("\"x\":100", "\"shape\":\"oval\"")]
    [InlineData("\"x\":100", "\"opacity\":0")]
    [InlineData("\"x\":100", "\"caption\":\"подмена\"")]
    [InlineData("\"x\":100", "\"execute\":true")]
    [InlineData("\"scale\":150", "\"size\":22,\"scale\":150")]
    [InlineData("#08B7f0", "#00zz00")]
    [InlineData("\"edit\"", "\"replace\"")]
    [InlineData("\"edit\"", "\"hide\"")]
    [InlineData("\"low\"", "\"high\"")]
    [InlineData("\"others\":false", "\"others\":true")]
    public void RefuseAmbiguousOrInvalidEdits(string field, string invalid) =>
        Assert.Null(Plan.Parse(Edit.Replace(field, invalid), true));
}
