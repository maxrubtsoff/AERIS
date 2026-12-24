namespace Aeris.Tests;

public class PageLayoutTests
{
    static readonly PageLayout Sample = new(420, 230,
    [
        new(60, 32, 102, 41, "Север"), new(181, 32, 101, 41, "Юг"), new(301, 31, 100, 40, "Восток"),
        new(301, 93, 102, 40, "1"), new(182, 91, 100, 42, ""), new(60, 90, 101, 41, "2"),
        new(160, 181, 241, 53, "Отгружено")
    ]);

    [Fact]
    public void RowsDependOnPositionAndAllowRounding()
    {
        string text = Sample.Describe();
        Assert.Contains("Сетка 2×3", text);
        Assert.Contains("|Север|Юг|Восток|", text);
        Assert.Contains("|2|∅|1|", text);
        Assert.Contains("160,181 241×53 Отгружено", text);
        Assert.Equal(text, (Sample with { Items = Sample.Items.Reverse().ToArray() }).Describe());
    }

    [Fact]
    public void MissingOrCoveredContentIsNotAnEmptyCell()
    {
        var few = Sample with { Items = Sample.Items.Skip(1).ToArray() };
        Assert.DoesNotContain("Сетка", few.Describe());
        var duplicate = Sample with { Items = [Sample.Items[2], .. Sample.Items.Skip(1)] };
        Assert.DoesNotContain("Сетка", duplicate.Describe());
        Assert.Contains("Восток", duplicate.Describe());
    }

    [Theory]
    [InlineData(-5, 90, "Вне экрана")]
    [InlineData(110, 211, "Область обрезана")]
    [InlineData(60, 90, "Пароль")]
    [InlineData(60, 90, "БИК")]
    [InlineData(60, 90, "cекретный ключ")]
    [InlineData(60, 90, "Перенос\nстроки")]
    [InlineData(60, 90, "0000 1234 2345 3456")]
    public void NoTransmissionForUntrustedGeometryOrCredentials(int x, int y, string text)
    {
        var broken = Sample with { Items = [.. Sample.Items, new(x, y, 100, 42, text)] };
        Assert.Empty(broken.Describe());
    }
}
