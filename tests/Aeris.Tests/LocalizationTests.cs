using System.Globalization;
using System.Net;
using System.Text;
using Aeris.Cloud;
using Aeris.Core;

namespace Aeris.Tests;

public sealed class LocalizationTests
{
    sealed class CaptureHandler : HttpMessageHandler
    {
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(ct) : "";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"text":"hello world"}""", Encoding.UTF8, "application/json")
            };
        }
    }

    [Theory]
    [InlineData("auto", "ru-RU", "ru")]
    [InlineData("auto", "en-US", "en")]
    [InlineData("auto", "de-DE", "en")]
    [InlineData("auto", "ja-JP", "en")]
    [InlineData("en", "ru-RU", "en")]
    [InlineData("ru", "en-US", "ru")]
    [InlineData("", "en-GB", "en")]
    [InlineData(null, "ru-RU", "ru")]
    public void ResolveUiDetectsSystemLanguageAndRespectsExplicitChoice(string? setting, string culture, string expected)
    {
        var actual = AppLocale.ResolveUi(setting, CultureInfo.GetCultureInfo(culture));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("auto", "auto", "ru-RU", "ru")]
    [InlineData("auto", "auto", "en-US", "en")]
    [InlineData("auto", "auto", "de-DE", "de")]
    [InlineData("auto", "auto", "ja-JP", "ja")]
    [InlineData("auto", "en", "ru-RU", "en")]
    [InlineData("auto", "ru", "en-US", "ru")]
    [InlineData("detect", "auto", "ru-RU", null)]
    [InlineData("detect", "ru", "ru-RU", null)]
    [InlineData("en", "ru", "ru-RU", "en")]
    [InlineData("ru", "en", "en-US", "ru")]
    [InlineData("fr", "auto", "en-US", "fr")]
    public void ResolveSpeechSupportsAutoSystemExplicitAndDetect(string? speech, string? ui, string culture, string? expected)
    {
        var actual = AppLocale.ResolveSpeech(speech, ui, CultureInfo.GetCultureInfo(culture));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ValidatesUiAndSpeechLanguageSettings()
    {
        foreach (var validUi in new string?[] { null, "", "auto", "ru", "en" })
            Assert.True(AppLocale.IsValidUiSetting(validUi));
        foreach (var badUi in new[] { "de", "english", "RU", "ru-RU" })
            Assert.False(AppLocale.IsValidUiSetting(badUi));

        foreach (var validSpeech in new string?[] { null, "", "auto", "detect", "ru", "en", "de", "uk", "yue" })
        {
            Assert.True(AppLocale.IsValidSpeechSetting(validSpeech));
            new VoiceSettings(Language: validSpeech ?? "auto").ValidateLanguage();
        }
        foreach (var badSpeech in new[] { "english", "ru-RU", "12", "a", "abcd", "ru;rm" })
        {
            Assert.False(AppLocale.IsValidSpeechSetting(badSpeech));
            Assert.Throws<FormatException>(() => new VoiceSettings(Language: badSpeech).ValidateLanguage());
        }
    }

    [Fact]
    public void EnglishCommandsConsentAndEnrollmentWork()
    {
        var enCommands = Commands.Defaults(AppLocale.English);
        Assert.Equal("Stop", enCommands[LocalCommand.Stop]);
        Assert.Equal("Dismiss", enCommands[LocalCommand.End]);
        Assert.True(Commands.IsDefaultSet(enCommands));
        Assert.True(Commands.IsDefaultSet(Commands.Defaults(AppLocale.Russian)));

        var custom = new Dictionary<LocalCommand, string>(enCommands) { [LocalCommand.Stop] = "Halt" };
        Assert.False(Commands.IsDefaultSet(custom));

        var enConsent = ConsentOptions.Defaults(AppLocale.English);
        Assert.True(enConsent.IsDefaultPair);
        Assert.True(enConsent.Matches("Confirm", true, true, Risk.Significant, "Aeris"));
        Assert.True(enConsent.Matches("Aeris, approve action", true, true, Risk.High, "Aeris"));
        foreach (var refusal in new[] { "no", "cancel", "decline", "reject", "deny", "don't", "нет", "отмена" })
            Assert.True(ConsentOptions.Declined(refusal));

        var phrases = Speakers.EnrollmentPhrases("Aeris", enCommands, enConsent, AppLocale.English);
        Assert.Equal(9, phrases.Length);
        Assert.StartsWith("Aeris,", phrases[0]);
        Assert.Equal("Stop.", phrases[3]);
        Assert.Equal("Confirm.", phrases[6]);
    }

    [Fact]
    public async Task OpenAiTranscriberHonorsResolvedAndDetectLanguages()
    {
        Assert.Equal("en", OpenAiTranscriber.EffectiveLanguage("auto", "en"));
        Assert.Equal("de", OpenAiTranscriber.EffectiveLanguage("auto", "de"));
        Assert.Equal("fr", OpenAiTranscriber.EffectiveLanguage("fr", "en"));
        Assert.Null(OpenAiTranscriber.EffectiveLanguage("detect", "ru"));
        Assert.Null(OpenAiTranscriber.EffectiveLanguage("auto", null));

        static async IAsyncEnumerable<byte[]> Audio()
        {
            yield return new byte[1600];
            await Task.Yield();
        }

        var explicitHandler = new CaptureHandler();
        var explicitStt = new OpenAiTranscriber(
            new("https://api.openai.com/v1/audio/transcriptions"),
            "whisper-1", "en", () => "sk-test", () => explicitHandler);
        Assert.Equal("hello world", await explicitStt.Recognize(Guid.NewGuid(), Guid.NewGuid(), Audio(), CancellationToken.None));
        Assert.Contains("name=language", explicitHandler.LastBody);
        Assert.Contains("en", explicitHandler.LastBody);

        var detectHandler = new CaptureHandler();
        var detectStt = new OpenAiTranscriber(
            new("https://api.openai.com/v1/audio/transcriptions"),
            "whisper-1", null, () => "sk-test", () => detectHandler);
        Assert.Equal("hello world", await detectStt.Recognize(Guid.NewGuid(), Guid.NewGuid(), Audio(), CancellationToken.None));
        Assert.DoesNotContain("name=language", detectHandler.LastBody);
    }
}
