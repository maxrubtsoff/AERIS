using System.Globalization;

namespace Aeris.Core;

public static class AppLocale
{
    public const string Auto = "auto";
    public const string Russian = "ru";
    public const string English = "en";
    public const string Detect = "detect";

    static volatile string current = ResolveUi(Auto);

    public static string Current => current;
    public static bool IsRussian => current == Russian;
    public static bool IsEnglish => current == English;

    public static event Action? Changed;

    public static bool IsValidUiSetting(string? value) =>
        value is null or "" or Auto or Russian or English;

    public static bool IsValidSpeechSetting(string? value)
    {
        if (value is null or "" or Auto or Detect) return true;
        if (value.Length is < 2 or > 3) return false;
        foreach (char c in value)
            if (c is < 'a' or > 'z') return false;
        return true;
    }

    public static string NormalizeUiSetting(string? value) =>
        value is Russian or English ? value : Auto;

    public static string NormalizeSpeechSetting(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Auto : value.Trim().ToLowerInvariant();

    public static string DetectSystemLanguage(CultureInfo? culture = null)
    {
        var source = culture ?? CultureInfo.CurrentUICulture;
        var iso = source.TwoLetterISOLanguageName.ToLowerInvariant();
        if (iso.Length == 2 && iso != "iv") return iso;

        var installed = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        return installed.Length == 2 && installed != "iv" ? installed : English;
    }

    public static string ResolveUi(string? setting, CultureInfo? systemCulture = null)
    {
        if (setting is Russian or English) return setting;
        return DetectSystemLanguage(systemCulture) == Russian ? Russian : English;
    }

    /// <summary>
    /// Resolves the ISO 639-1 language code for Whisper / cloud STT.
    /// Returns null when speechSetting is "detect" (auto-detect spoken language per utterance).
    /// When speechSetting is "auto", follows an explicit UI language override, or detects
    /// the Windows system UI language directly (supporting all Whisper languages, not just ru/en).
    /// </summary>
    public static string? ResolveSpeech(string? speechSetting, string? uiSetting = null, CultureInfo? systemCulture = null)
    {
        var speech = NormalizeSpeechSetting(speechSetting);
        if (speech == Detect) return null;
        if (speech != Auto) return speech;
        if (uiSetting is Russian or English) return uiSetting;
        return DetectSystemLanguage(systemCulture);
    }

    public static string OcrLanguageTag(string? uiSetting = null, CultureInfo? systemCulture = null) =>
        ResolveUi(uiSetting, systemCulture) == Russian ? "ru-RU" : "en-US";

    public static string DefaultWakeName(string language) =>
        language == Russian ? "Аэрис" : "Aeris";

    public static string Apply(string? uiSetting, CultureInfo? systemCulture = null)
    {
        var next = ResolveUi(uiSetting, systemCulture);
        if (current == next) return next;
        current = next;
        Changed?.Invoke();
        return next;
    }

    public static string T(string ru, string en) => current == Russian ? ru : en;
}
