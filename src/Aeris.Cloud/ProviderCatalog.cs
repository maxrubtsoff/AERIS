using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed record ProviderTemplate(
    string Name,
    ModelApi Api,
    string EndpointUrl,
    string DefaultModelId,
    decimal DefaultInputUsd,
    decimal DefaultOutputUsd,
    bool DefaultVision,
    bool Local = false,
    string? DefaultServiceTier = null);

public sealed record DiscoveredModel(
    string Id,
    string Name,
    decimal? InputUsd,
    decimal? OutputUsd,
    bool Vision);

public sealed record DiscoveryResult(
    bool Ok,
    string Message,
    IReadOnlyList<DiscoveredModel> Models);

// Data-driven provider templates and live /models discovery.
// Keeps provider URLs and starter defaults out of core agent logic.
public static class ProviderCatalog
{
    public static IReadOnlyList<ProviderTemplate> BuiltInTemplates { get; } =
    [
        new("OpenAI", ModelApi.Responses, "https://api.openai.com/v1/responses",
            "gpt-5.4-mini", 0.25m, 2.00m, true, false, "default"),
        new("OpenRouter", ModelApi.ChatCompletions, "https://openrouter.ai/api/v1/chat/completions",
            "openai/gpt-5.4-mini", 0.25m, 2.00m, true),
        new("Anthropic (Claude)", ModelApi.Anthropic, "https://api.anthropic.com/v1/messages",
            "claude-sonnet-4-5", 3.00m, 15.00m, true),
        new("DeepSeek", ModelApi.ChatCompletions, "https://api.deepseek.com/chat/completions",
            "deepseek-chat", 0.27m, 1.10m, false),
        new("Google Gemini", ModelApi.ChatCompletions, "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
            "gemini-2.5-flash", 0.15m, 0.60m, true),
        new("Ollama (Локально)", ModelApi.ChatCompletions, "http://127.0.0.1:11434/v1/chat/completions",
            "qwen2.5:14b", 0m, 0m, false, Local: true),
        new("LM Studio (Локально)", ModelApi.ChatCompletions, "http://127.0.0.1:1234/v1/chat/completions",
            "local-model", 0m, 0m, false, Local: true),
        new("Свой сервер", ModelApi.ChatCompletions, "https://",
            "", 1.00m, 3.00m, false)
    ];

    public static Uri ModelsEndpoint(Uri inferenceEndpoint)
    {
        string raw = inferenceEndpoint.AbsoluteUri.TrimEnd('/');
        foreach (var suffix in new[] { "/chat/completions", "/responses", "/messages", "/audio/transcriptions" })
        {
            if (raw.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return new Uri(raw[..^suffix.Length] + "/models");
        }
        return new Uri(inferenceEndpoint, "/v1/models");
    }

    [SupportedOSPlatform("windows")]
    public static Task<DiscoveryResult> FetchModelsAsync(
        Uri inferenceEndpoint, ModelApi api, string? apiKey, IWebProxy? proxy, CancellationToken token) =>
        FetchModelsAsync(inferenceEndpoint, api, apiKey, ProviderConnection.Handler(proxy), token);

    internal static async Task<DiscoveryResult> FetchModelsAsync(
        Uri inferenceEndpoint, ModelApi api, string? apiKey, HttpMessageHandler handler, CancellationToken token)
    {
        var url = ModelsEndpoint(inferenceEndpoint);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (api == ModelApi.Anthropic)
            {
                req.Headers.TryAddWithoutValidation("x-api-key", apiKey.Trim());
                req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicAdapter.ApiVersion);
            }
            else
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }
        }
        else if (api == ModelApi.Anthropic)
        {
            req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicAdapter.ApiVersion);
        }

        try
        {
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string reason = (int)resp.StatusCode switch
                {
                    401 => CloudLocale.T("Ключ отклонён (401).", "API key rejected (401)."),
                    403 => CloudLocale.T("Доступ запрещён (403).", "Access forbidden (403)."),
                    404 => CloudLocale.T(
                        "Список моделей недоступен по адресу /models (404), но ID можно ввести вручную.",
                        "Model list unavailable at /models (404), but you can enter the model ID manually."),
                    _ => CloudLocale.T($"Ошибка сервера ({(int)resp.StatusCode}).", $"Server error ({(int)resp.StatusCode}).")
                };
                return new(false, reason, []);
            }
            var body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var parsed = ParseModelsPayload(body);
            return new(true, parsed.Count > 0
                ? CloudLocale.T($"Подключено · найдено моделей: {parsed.Count}", $"Connected · models found: {parsed.Count}")
                : CloudLocale.T("Подключено, но список моделей пуст — укажите ID вручную.", "Connected, but the model list is empty — enter the model ID manually."), parsed);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(false, CloudLocale.T("Таймаут подключения к серверу.", "Connection timed out."), []);
        }
        catch (HttpRequestException ex)
        {
            return new(false, CloudLocale.T("Нет связи с сервером: ", "Connection failed: ") + ex.Message, []);
        }
        catch (JsonException)
        {
            return new(false, CloudLocale.T("Сервер ответил не в формате JSON.", "Server returned non-JSON response."), []);
        }
    }

    public static IReadOnlyList<DiscoveredModel> ParseModelsPayload(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<DiscoveredModel>();
        JsonElement modelsArr = default;
        bool hasModelsEnvelope = root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("models", out modelsArr) && modelsArr.ValueKind == JsonValueKind.Array;
        var items = root.ValueKind == JsonValueKind.Array ? root
            : root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data
            : hasModelsEnvelope ? modelsArr
            : default;
        if (items.ValueKind != JsonValueKind.Array) return list;

        foreach (var item in items.EnumerateArray())
        {
            if (item.Field("visibility") is { Length: > 0 } vis &&
                !string.Equals(vis, "list", StringComparison.OrdinalIgnoreCase))
                continue;
            var id = item.Field("slug") ?? item.Field("id") ?? item.Field("name");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var name = item.Field("display_name") ?? item.Field("name") ?? id;
            decimal? inputUsd = null, outputUsd = null;
            var pricing = item.Child("pricing");
            if (pricing.ValueKind == JsonValueKind.Object)
            {
                if (TryRatePerMillion(pricing, "prompt", out var p)) inputUsd = p;
                if (TryRatePerMillion(pricing, "completion", out var c)) outputUsd = c;
            }
            bool vision = DetectVision(id, item);
            list.Add(new(id, name, inputUsd, outputUsd, vision));
        }
        return hasModelsEnvelope ? list : list.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static bool TryRatePerMillion(JsonElement pricing, string field, out decimal perMillion)
    {
        perMillion = 0;
        if (!pricing.TryGetProperty(field, out var el)) return false;
        decimal raw;
        if (el.ValueKind == JsonValueKind.String &&
            decimal.TryParse(el.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out raw))
        { }
        else if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out raw))
        { }
        else return false;
        if (raw < 0) return false;
        perMillion = Math.Round(raw * 1_000_000m, 4);
        return true;
    }

    static bool DetectVision(string id, JsonElement item)
    {
        var arch = item.Child("architecture");
        if (arch.ValueKind == JsonValueKind.Object)
        {
            foreach (var mod in arch.Child("input_modalities").ArrayOf())
                if (string.Equals(mod.GetString(), "image", StringComparison.OrdinalIgnoreCase))
                    return true;
            var modality = arch.Field("modality") ?? "";
            if (modality.Contains("image", StringComparison.OrdinalIgnoreCase)) return true;
        }
        string lower = id.ToLowerInvariant();
        return lower.Contains("vision") || lower.Contains("-vl") || lower.Contains("gpt-4o") ||
            lower.Contains("gpt-5") || lower.Contains("gpt-6") || lower.Contains("claude-3") ||
            lower.Contains("claude-4") || lower.Contains("claude-sonnet") || lower.Contains("claude-opus") ||
            lower.Contains("claude-haiku") || lower.Contains("gemini-2") || lower.Contains("gemini-1.5") ||
            lower.Contains("pixtral") || lower.Contains("llava");
    }
}
