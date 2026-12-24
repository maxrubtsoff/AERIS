using System.Text.Json;
using System.Text.Json.Serialization;
using Aeris.Cloud;
using Aeris.Core;

namespace Aeris;

// Portable, strictly secret-free model & role configuration preset for sharing or quick setup.
// Never contains API keys, DPAPI blobs, or proxy credentials.
internal sealed record ConfigPreset(
    int Version,
    string Name,
    PlannerRef Primary,
    PlannerRef? Eyes,
    List<PlannerRef> Fallbacks,
    Dictionary<string, ModelProfile> Profiles,
    SpeechConfig? Speech,
    string? ReasoningEffort = null)
{
    static readonly JsonSerializerOptions jsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    internal static string ExportJson(CloudSettings cloud, string? name = null)
    {
        var preset = new ConfigPreset(
            Version: 1,
            Name: name ?? AppLocale.T("Моя сборка AERIS", "My AERIS Preset"),
            Primary: cloud.Primary,
            Eyes: cloud.Eyes,
            Fallbacks: [.. cloud.Fallbacks],
            Profiles: new Dictionary<string, ModelProfile>(cloud.Profiles),
            Speech: cloud.EffectiveSpeech,
            ReasoningEffort: cloud.EffectiveReasoningEffort);
        return JsonSerializer.Serialize(preset, jsonOpts);
    }

    internal static CloudSettings ImportJson(string json, CloudSettings current)
    {
        var preset = JsonSerializer.Deserialize<ConfigPreset>(json, jsonOpts)
            ?? throw new FormatException(AppLocale.T("Файл конфигурации пуст.", "Configuration file is empty."));
        if (preset.Version != 1)
            throw new FormatException(AppLocale.T($"Неподдерживаемая версия конфигурации: {preset.Version}.", $"Unsupported configuration version: {preset.Version}."));

        var profiles = new Dictionary<string, ModelProfile>();
        if (preset.Profiles != null)
            foreach (var (k, v) in preset.Profiles)
                if (v != null && !v.IsGeminiLive) profiles[k] = v;

        var speech = preset.Speech ?? new SpeechConfig(SpeechProvider.Local);
        var updated = current with
        {
            Enabled = true,
            Primary = preset.Primary,
            Eyes = preset.Eyes,
            Fallbacks = preset.Fallbacks?.Distinct().Where(f => f != preset.Primary).ToList() ?? [],
            Profiles = profiles,
            Speech = speech,
            ReasoningEffort = preset.ReasoningEffort is "none" or "low" or "medium" or "high" ? preset.ReasoningEffort : current.EffectiveReasoningEffort,
            Inworld = speech.Provider == SpeechProvider.Inworld
        };
        // Validate completely before applying so malformed configs are rejected cleanly.
        (new Options { Cloud = updated }).Validate();
        return updated;
    }

    internal static CloudSettings BuildHybridOpenAi(CloudSettings current) => current with
    {
        Enabled = true,
        Primary = new PlannerRef(Model.LunaFast),
        Eyes = new PlannerRef(Model.Terra),
        Fallbacks = []
    };

    internal static CloudSettings BuildOpenRouterPack(CloudSettings current)
    {
        var profiles = new Dictionary<string, ModelProfile>(current.Profiles)
        {
            ["OpenRouter · Быстрый мозг"] = new("openai/gpt-5.4-mini", ModelApi.ChatCompletions,
                "https://openrouter.ai/api/v1/chat/completions", 0.25m, 2.00m, Vision: true),
            ["OpenRouter · Глаза"] = new("anthropic/claude-sonnet-4.5", ModelApi.ChatCompletions,
                "https://openrouter.ai/api/v1/chat/completions", 3.00m, 15.00m, Vision: true)
        };
        return current with
        {
            Enabled = true,
            Primary = new PlannerRef(Model.Custom, "OpenRouter · Быстрый мозг"),
            Eyes = new PlannerRef(Model.Custom, "OpenRouter · Глаза"),
            Profiles = profiles,
            Fallbacks = []
        };
    }

    internal static CloudSettings BuildLocalOllama(CloudSettings current)
    {
        var profiles = new Dictionary<string, ModelProfile>(current.Profiles)
        {
            ["Ollama · Локальный мозг"] = new("qwen2.5:14b", ModelApi.ChatCompletions,
                "http://127.0.0.1:11434/v1/chat/completions", 0m, 0m, Vision: false)
        };
        return current with
        {
            Enabled = true,
            Primary = new PlannerRef(Model.Custom, "Ollama · Локальный мозг"),
            Eyes = null,
            Profiles = profiles,
            Fallbacks = [],
            Speech = new SpeechConfig(SpeechProvider.Local),
            Inworld = false
        };
    }

    internal const string ChatGptPrefix = "ChatGPT · ";

    internal static ModelProfile ChatGptModelProfile(string modelId) =>
        new(modelId, ModelApi.Responses, ChatGptOAuth.InferenceUrl,
            0m, 0m, Vision: true, JsonMode: false, ServiceTier: null, UseChatGptOAuth: true);

    internal static CloudSettings BuildChatGptSubscription(CloudSettings current, string brainModel = "gpt-6-luna", string eyesModel = "gpt-6.1-terra")
    {
        var profiles = new Dictionary<string, ModelProfile>(current.Profiles);
        // Migrate legacy synthetic wrapper names if present
        profiles.Remove("ChatGPT · Мозг");
        profiles.Remove("ChatGPT · Глаза");
        string brainName = ChatGptPrefix + brainModel;
        string eyesName = ChatGptPrefix + eyesModel;
        profiles[brainName] = ChatGptModelProfile(brainModel);
        profiles[eyesName] = ChatGptModelProfile(eyesModel);
        return current with
        {
            Enabled = true,
            Primary = new PlannerRef(Model.Custom, brainName),
            Eyes = new PlannerRef(Model.Custom, eyesName),
            Profiles = profiles,
            Fallbacks = []
        };
    }
}
