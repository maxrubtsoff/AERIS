namespace Aeris.Tests;

public class ScreenQuoteTests
{
    [Theory]
    [InlineData("Накладная №4821   | Парус | Сумма 7630", "Накладная 4821")]
    [InlineData("Счёт № 0007   Маяк  Итого 10 200,50 ₽", "счет 0007")]
    [InlineData("Invoice #741 • Harbor • Total 53.70", "total 53.70")]
    [InlineData("Отсек P-53 / линия B.03", "P-53")]
    [InlineData("HX7 (584/2) • серия Y", "584/2")]
    public void QuotesWholeTerms(string text, string quote) => Assert.True(ScreenQuote.Contains(text, quote));

    [Theory]
    [InlineData("Ряд 7321, сумма 100", "732")]
    [InlineData("Ряд 732-4", "ряд 732")]
    [InlineData("Ряд 732/4", "732")]
    [InlineData("Ряд 0732", "732")]
    [InlineData("Ряд A732", "732")]
    [InlineData("Ряд 321 Сумма 732", "Ряд 732")]
    [InlineData("Ряд 732 Сумма [скрыто]", "732")]
    [InlineData("Ряд 732 Сумма 55.02", "55")]
    [InlineData("Ряд 732 Сумма 55,01", "55")]
    [InlineData("Ряд 732", "№")]
    [InlineData("Ряд 732", "")]
    public void RejectsSubstringsAndHiddenRows(string text, string quote) => Assert.False(ScreenQuote.Contains(text, quote));
}
