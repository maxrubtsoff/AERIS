using System.Text.Json.Serialization;

namespace Aeris.Cloud;

public enum ModelApi { ChatCompletions, Responses, GeminiLive, Anthropic }

// A profile describes a wire contract. It never contains a credential.
public sealed record ModelProfile(string Id, ModelApi Api, string Url,
    [property: JsonRequired] decimal InputUsd, [property: JsonRequired] decimal OutputUsd,
    bool Vision = false, bool JsonMode = false, string? ServiceTier = null, bool UseChatGptOAuth = false)
{
    [JsonIgnore] public bool IsGeminiLive => Api == ModelApi.GeminiLive ||
        Id?.Split('/').Last().StartsWith("gemini-live", StringComparison.OrdinalIgnoreCase) == true;
    [JsonIgnore] public Uri Endpoint => IsGeminiLive ? throw new NotSupportedException() : ParseEndpoint(Url);
    [JsonIgnore] public bool Local => !IsGeminiLive && IsLocal(Endpoint);

    static bool IsLocal(Uri uri) => uri.IsLoopback &&
        (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || uri.Host == "localhost");
    [JsonIgnore] public string Label => $"{Id} · {Api}";

    public static Uri ParseEndpoint(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024 || value.Any(char.IsWhiteSpace) ||
            value.Contains('\\') || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0 ||
            uri.Scheme != "https" && !(uri.Scheme == "http" && IsLocal(uri)))
            throw new FormatException(CloudLocale.T(
                "Укажите полный HTTPS-адрес API без логина, параметров и фрагмента. HTTP доступен только на этом компьютере.",
                "Enter a full HTTPS API URL without credentials, query parameters, or fragments. HTTP is allowed on localhost only."));
        return uri;
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Api) || string.IsNullOrWhiteSpace(Id) || Id.Length > 200 ||
            Id.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ||
            !Id.All(c => char.IsAsciiLetterOrDigit(c) || "-_./:@+".Contains(c)))
            throw new FormatException(CloudLocale.T(
                "Проверьте протокол и ID модели. Ключ вводится в отдельном поле.",
                "Check the API protocol and model ID. Enter the API key in its separate field."));
        if (Api == ModelApi.GeminiLive && (Url != "" || Id.Contains('/') || !Vision || JsonMode))
            throw new FormatException(CloudLocale.T(
                "Укажите ID модели Gemini Live без префикса models/.",
                "Enter the Gemini Live model ID without the models/ prefix."));
        if (ServiceTier is not (null or "" or "default" or "fast" or "auto" or "flex"))
            throw new FormatException(CloudLocale.T("Недопустимый service_tier профиля.", "Invalid profile service_tier."));
        if (InputUsd is < 0 or > 10000 || OutputUsd is < 0 or > 10000 ||
            !Local && !UseChatGptOAuth && InputUsd + OutputUsd == 0)
            throw new FormatException(CloudLocale.T(
                "Укажите цены в USD за миллион токенов. Два нуля допустимы для локального сервера или подписки ChatGPT.",
                "Enter USD prices per million tokens. Zero is allowed for local servers or a ChatGPT subscription."));
    }

    internal decimal Cost(int input, int output) => input * InputUsd + output * OutputUsd;
}
