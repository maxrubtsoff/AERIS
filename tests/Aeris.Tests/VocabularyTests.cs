namespace Aeris.Tests;

public class VocabularyTests
{
    [Fact]
    public void SpellingHintsAreOptional()
    {
        var defaults = new VoiceSettings();
        Assert.Empty(defaults.Vocabulary);
        defaults.ValidateVocabulary();
        (defaults with { Vocabulary = "Ладога, Pegasus-4, Новинка" }).ValidateVocabulary();
    }

    [Theory]
    [InlineData("список,")]
    [InlineData("нажми кнопку")]
    [InlineData("первый\nвторой")]
    [InlineData("начало, ,конец")]
    [InlineData("Ключ:123456")]
    public void RejectsSentencesAndEmptyEntries(string text) =>
        Assert.Throws<FormatException>(() => new VoiceSettings(Vocabulary: text).ValidateVocabulary());
}
