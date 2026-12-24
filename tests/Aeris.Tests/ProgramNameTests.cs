using Aeris.Core;

namespace Aeris.Tests;

public class ProgramNameTests
{
    [Theory]
    [InlineData("Гугл Хром", "Google Chrome", NameMatch.Phonetic)]
    [InlineData("Хром.", "chrome", NameMatch.Phonetic)]
    [InlineData("Google Chrome", "Google Chrome", NameMatch.Exact)]
    [InlineData("Гугл Chrome!", "Google Chrome", NameMatch.Phonetic)]
    [InlineData("Хрон", "chrome", NameMatch.Similar)]
    [InlineData("Блю Мун", "Blue Moon", NameMatch.Phonetic)]
    [InlineData("Атлас", "Atlas", NameMatch.Phonetic)]
    [InlineData("Studio", "studio", NameMatch.Exact)]
    [InlineData("Atlas", "atlas2", NameMatch.None)]
    [InlineData("Луна 12", "Луна 13", NameMatch.None)]
    [InlineData("Астра", "Астрал", NameMatch.Similar)]
    [InlineData("Юг", "Юла", NameMatch.None)]
    [InlineData("Атлас", "Атлас Pro", NameMatch.None)]
    public void WholeName(string command, string name, NameMatch expected)
    {
        Assert.Equal(expected, new ProgramName(command).Match(name));
    }

    [Theory]
    [InlineData("Что такое Хрон?")]
    [InlineData("Что такое Хром")]
    [InlineData("Не открывай Хром")]
    [InlineData("Открой Хром и отправь документ")]
    [InlineData("Открой Хром или Атлас")]
    [InlineData("Открой https://example.test")]
    [InlineData("Объясни «открой Хром»")]
    [InlineData("Запусти C:\\Demo\\Tool.exe")]
    public void NotAStandaloneLaunch(string command) => AgentPlan.AssertRequest(command);
}
