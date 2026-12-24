using System.Text.Json;

namespace Aeris.Tests;

public sealed class SourceMeasureTests
{
    static SourceMeasures? Read(params string[] data) =>
        SourceMeasures.Read(data.Select((s, i) => new SourceNote("w" + (i + 1), s)));

    [Fact]
    public void OperationsUseOnlyTheMeasuredValues()
    {
        var set = Read("Холод\nЗамер −7,5 °C", "Бриз\nЗамер 3.50 °C", "Свет\nЗамер +10 °C")!;
        Assert.Equal("Минимум — Замер -7,5 °C · Холод (w1)", set.Describe(Calculation.Minimum));
        Assert.Equal("Максимум — Замер 10 °C · Свет (w3)", set.Describe(Calculation.Maximum));
        Assert.Equal("Сумма — Замер 6 °C", set.Describe(Calculation.Sum));
        Assert.Equal("Среднее — Замер 2 °C", set.Describe(Calculation.Mean));
        Assert.Equal("Размах — Замер 17,5 °C", set.Describe(Calculation.Spread));
        Assert.Throws<ArgumentOutOfRangeException>(() => set.Describe((Calculation)100));
    }

    [Fact]
    public void FieldWithoutUnitIsComparableWhenNamedAndRepeated()
    {
        var set = Read("A\nБаллы 241", "B\nБаллы 169", "C\nБаллы 654")!;
        Assert.EndsWith("169 · B (w2)", set.Describe(Calculation.Minimum));
        Assert.EndsWith("654 · C (w3)", set.Describe(Calculation.Maximum));
        Assert.EndsWith("≈ 354,666667", set.Describe(Calculation.Mean));
    }

    [Fact]
    public void TiesIncludeEverySource()
    {
        var set = Read("2 kg", "1 kg", "2,00 kg")!;
        Assert.Equal("Максимум — 2 kg · w1, w3", set.Describe(Calculation.Maximum));
        Assert.Equal("Минимум — 1 kg · w2", set.Describe(Calculation.Minimum));
    }

    [Theory]
    [InlineData("Код 4", "Номер 5")]
    [InlineData("Итог 1,000", "Итог 9")]
    [InlineData("Итог 10 000", "Итог 2")]
    [InlineData("Итог на 3 дня 20", "Итог на 3 дня 5")]
    [InlineData("1", "3")]
    [InlineData("1 кг", "1 г")]
    [InlineData("MW 1", "mW 2")]
    [InlineData("Измерено 10 %", "Измерено 4")]
    [InlineData("Итого ≤ 4", "Итого ≤ 7")]
    [InlineData("Вес - 2 кг", "Вес - 4 кг")]
    [InlineData("Запись 1\nДлина 3 м", "Длина 5 м")]
    [InlineData("Запись", "Запись 4")]
    [InlineData("Запись 4", "")]
    [InlineData("Проба 4\nПроба 5", "Проба 4")]
    public void RefuseMismatchedOrAmbiguousFields(string a, string b) => Assert.Null(Read(a, b));

    [Fact]
    public void OnlyDistinctSourcesCanContribute()
    {
        Assert.Null(Read());
        Assert.Null(Read("Ток 5 мА"));
        Assert.Null(SourceMeasures.Read([new("t1", "1 м"), default]));
        Assert.Null(Read($"Ток 4 мА\n{Privacy.Hidden}", "Ток 5 мА"));
        Assert.Null(SourceMeasures.Read([new("t1", "1 м"), new("t1", "2 м")]));
    }

    [Theory]
    [InlineData("maximum", "", true)]
    [InlineData("minimum", "w1", false)]
    [InlineData("sum", "500", false)]
    [InlineData("500", "", false)]
    [InlineData("minimum 4", "", false)]
    [InlineData("choose", "", false)]
    public void OperationCannotSupplyOperandsOrWinner(string value, string target, bool valid)
    {
        var row = new { action = "calculate", value, target, risk = "low", confirm = false,
            reversible = true, others = false, reason = "Вычисление" };
        var plan = Plan.Parse(JsonSerializer.Serialize(new { steps = new[] { row } }));
        Assert.Equal(valid, plan != null);
        if (!valid) return;
        var step = Assert.Single(plan!.Steps);
        Assert.True(step.Passive);
        Assert.Equal(Calculation.Maximum, step.Calculation);
    }
}
