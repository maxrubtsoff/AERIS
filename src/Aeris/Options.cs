using Aeris.Core;
using Aeris.Cloud;
using Aeris.Windows;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aeris;

// Built-ins retain the numeric values in existing settings. Named profiles
// stay selected when other profiles are reordered or removed.
[JsonConverter(typeof(PlannerRefConverter))]
internal readonly record struct PlannerRef(Model Kind, string? Name = null)
{
    public static implicit operator PlannerRef(Model kind) => new(kind);
    public override string ToString() => Name ?? Kind.Label();
}

internal sealed class PlannerRefConverter : JsonConverter<PlannerRef>
{
    public override PlannerRef Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetInt32(out int id) => new((Model)id),
            JsonTokenType.String => new(Model.Custom, reader.GetString()),
            _ => throw new JsonException()
        };

    public override void Write(Utf8JsonWriter writer, PlannerRef value, JsonSerializerOptions options)
    {
        if (value.Name != null) writer.WriteStringValue(value.Name);
        else writer.WriteNumberValue((int)value.Kind);
    }
}

internal sealed record CloudSettings(bool Enabled = true, PlannerRef Primary = default, bool Video = false)
{
    // Preserve the saved workspace on settings edits. Legacy Omni flags are ignored.
    public string Workspace { get; init; } = "";
    public bool Inworld { get; init; }
    public PlannerRef? Eyes { get; init; }
    public SpeechConfig? Speech { get; init; }
    public string? ReasoningEffort { get; init; }
    [JsonIgnore] public string EffectiveReasoningEffort => ReasoningEffort is "none" or "low" or "medium" or "high" ? ReasoningEffort : "low";
    [JsonIgnore] public SpeechConfig EffectiveSpeech => Speech ?? (Inworld ? new(SpeechProvider.Inworld) : new(SpeechProvider.Local));
    public string? ProtectedProxy { get; init; }
    public System.Net.IWebProxy? NetworkProxy() => ModelProxy.Read(ProtectedProxy)?.Create();
    public Dictionary<string, ModelProfile> Profiles { get; init; } = [];
    public ModelProfile? Stream { get; init; }
    public List<PlannerRef> Fallbacks { get; init; } = [];
    [JsonIgnore] public IEnumerable<PlannerRef> Order => Fallbacks.Prepend(Primary).Distinct();
    public ModelProfile? Profile(PlannerRef key) => key.Name == null ? null : Profiles.GetValueOrDefault(key.Name);
    public string Label(PlannerRef key) => Profile(key) is { } p
        ? (key.Name != null && key.Name.Contains(p.Id, StringComparison.OrdinalIgnoreCase) ? key.Name : $"{key.Name} · {p.Id}")
        : key.Kind.Label();
    // Retire old routes without redirecting the user's data to another provider.
    public CloudSettings WithoutLive()
    {
        bool Removed(PlannerRef key) => key.Kind == Model.Live ||
            key.Name != null && Profiles.TryGetValue(key.Name, out var p) && p?.IsGeminiLive == true;
        bool disabled = Removed(Primary);
        return this with
        {
            Enabled = Enabled && !disabled,
            Primary = disabled ? Model.LunaFast : Primary,
            Eyes = Eyes is { } e && Removed(e) ? null : Eyes,
            Profiles = Profiles.Where(pair => pair.Value?.IsGeminiLive != true).ToDictionary(),
            Fallbacks = disabled ? [] : Fallbacks.Where(k => !Removed(k)).ToList(),
            Video = false, Stream = null
        };
    }

    [JsonIgnore] public bool HasLocal => Order.Any(key => Profile(key)?.Local == true);
}

internal sealed record Options
{
    public Pixel? Position { get; set; }
    public string Language { get; set; } = AppLocale.Auto;
    public string Name { get; set; } = "Аэрис";
    public bool Motion { get; set; } = true;
    public Handoff Transfer { get; set; } = new();
    public ConsentOptions Consent { get; set; } = new();
    public VisionSettings Vision { get; set; } = new();
    public Recording.RecordingOptions Recording { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    public CloudSettings Cloud { get; set; } = new(Primary: Model.LunaFast);
    public WebSearch Search { get; set; } = new();
    public List<Files.LocalFolder> Folders { get; set; } = [];
    public List<Files.FileTool> FileTools { get; set; } = [];
    public SpendingLimits Limits { get; set; } = new();
    public HashSet<Tool> Tools { get; set; } = [Tool.Integration, Tool.Automation, Tool.Input];
    public Dictionary<string, Access> Background { get; set; } = [];
    public List<RegisteredApp> Programs { get; set; } = [];
    public List<Exclusion> Exclusions { get; set; } = [];
    public Access Mode(string app) => Background.GetValueOrDefault(app.ToLowerInvariant(), Access.ForegroundOnly);
    public Dictionary<LocalCommand, string> Commands { get; set; } = Core.Commands.Defaults();
    public Dictionary<LocalCommand, Hotkey> Shortcuts { get; set; } = new() { [LocalCommand.Stop] = new(3, 0x78) };

    [JsonIgnore] internal string ResolvedUiLanguage => AppLocale.ResolveUi(Language);
    [JsonIgnore] internal string? ResolvedSpeechLanguage => AppLocale.ResolveSpeech(Voice.Language, Language);
    internal string ShortSpeechPrompt() =>
        $"{Commands[LocalCommand.Stop]}. {Commands[LocalCommand.End]}. {Commands[LocalCommand.Pause]}. {Name}.";

    internal void ApplyLanguageDefaults(string nextUiLanguage)
    {
        var target = AppLocale.ResolveUi(nextUiLanguage);
        if (string.Equals(Name, "Аэрис", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Name, "Aeris", StringComparison.OrdinalIgnoreCase))
            Name = AppLocale.DefaultWakeName(target);
        if (Core.Commands.IsDefaultSet(Commands))
            Commands = Core.Commands.Defaults(target);
        if (Consent.IsDefaultPair)
        {
            var nextConsent = ConsentOptions.Defaults(target);
            Consent = Consent with { Standard = nextConsent.Standard, Strict = nextConsent.Strict };
        }
    }

    internal void Validate()
    {
        if (!AppLocale.IsValidUiSetting(Language))
            throw new FormatException(AppLocale.T("Выберите доступный язык интерфейса.", "Select a valid interface language."));
        if (Programs.Any(p => p == null || string.IsNullOrWhiteSpace(p.Name)) ||
            Commands.Values.Any(string.IsNullOrWhiteSpace) ||
            !Enum.GetValues<LocalCommand>().ToHashSet().SetEquals(Commands.Keys) ||
            Shortcuts.Keys.Any(k => !Enum.IsDefined(k)) ||
            Shortcuts.Values.Any(k => k.Modifiers is 0 or > 15 || k.Key is 0 or > 254))
            throw new FormatException(AppLocale.T("Не удалось прочитать программы, команды или сочетания клавиш.", "Failed to read programs, commands, or keyboard shortcuts."));
        if (Tools.Any(t => !Enum.IsDefined(t)) || Background.Any(p => string.IsNullOrWhiteSpace(p.Key) || !Enum.IsDefined(p.Value)) ||
            Exclusions.Any(rule => rule == null || !Enum.IsDefined(rule.Type) || string.IsNullOrWhiteSpace(rule.Value) ||
                rule.Type == ExclusionType.Site && Exclusion.Host(rule.Value).Length == 0))
            throw new FormatException(AppLocale.T("Проверьте правила доступа и исключения.", "Check access rules and exclusions."));
        if (!Enum.IsDefined(Transfer.Mode) || Transfer.QuietMs is < 0 or > 600000 || Transfer.WarningMs is < 0 or > 60000 ||
            !Enum.IsDefined(Vision.Mode) || !Enum.IsDefined(Vision.Quality) || Vision.MaxFps is < 1 or > 30 ||
            Vision.MaxPixels is < 256 or > 4096 || Vision.DurationSeconds is < 2 or > 3600 || Vision.MemoryMiB is < 8 or > 1024)
            throw new FormatException(AppLocale.T("Проверьте настройки передачи управления и захвата экрана.", "Check control handoff and screen capture settings."));
        if (Voice.Recognizer is not ("auto" or "cuda" or "cpu"))
            throw new FormatException(AppLocale.T("Выберите доступный режим распознавания.", "Select a valid speech recognition mode."));
        Voice.ValidateLanguage();
        Voice.ValidateVocabulary();
        Search.Validate();
        Recording.Validate();
        RegisteredApp.Validate(Programs);
        Files.LocalFolder.Validate(Folders);
        Files.FileTool.Validate(FileTools);
        ValidateCloud();
        ValidateCommands();
    }

    void ValidateCloud()
    {
        if (new[] { Limits.Session, Limits.Day, Limits.Month }.Any(n => n is < .000001m or > 100000m))
            throw new FormatException(AppLocale.T("Проверьте лимиты расходов.", "Check spending limits."));
        foreach (var (name, profile) in Cloud.Profiles)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 60 || name.Any(char.IsControl) ||
                name != name.Trim() || name is "Нет" or "None" || Models.Planners.Any(m => m.Id() == name) ||
                profile == null || profile.IsGeminiLive || !Adapters.Planners.ContainsKey(profile.Api))
                throw new FormatException(AppLocale.T("Проверьте название и протокол профиля модели.", "Check the model profile name and protocol."));
            profile.Validate();
        }
        Cloud.Stream?.Validate();
        Cloud.Speech?.Validate();
        if (Cloud.Eyes is { } eyesRef)
        {
            bool validEyes = eyesRef.Kind == Model.Custom
                ? eyesRef.Name != null && Cloud.Profiles.TryGetValue(eyesRef.Name, out var ep) && !ep.IsGeminiLive
                : Models.Planners.Contains(eyesRef.Kind) && eyesRef.Name == null;
            if (!validEyes)
                throw new FormatException(AppLocale.T("Выберите доступную модель для роли «Глаза».", "Select a valid model for the Eyes role."));
        }
        if (Cloud.Video && !Cloud.Enabled || Cloud.Stream != null && Cloud.Stream.Api != ModelApi.GeminiLive)
            throw new FormatException(AppLocale.T("Для передачи видео включите доступ к моделям и выберите совместимый потоковый API.", "Enable model access and select a compatible streaming API for video."));
        if (Cloud.Order.Any(m => m.Kind == Model.Custom
                ? m.Name == null || !Cloud.Profiles.TryGetValue(m.Name, out var selected) || selected.IsGeminiLive
                : !Models.Planners.Contains(m.Kind) || m.Name != null))
            throw new FormatException(AppLocale.T("Выберите доступный профиль модели.", "Select a valid model profile."));
        if (Cloud.Order.Count() != Cloud.Fallbacks.Count + 1 ||
            Cloud.Order.Where(m => m.Kind == Model.Custom).Select(m => Cloud.Profile(m)!)
                .GroupBy(p => (p.Endpoint.AbsoluteUri, p.Id)).Any(g => g.Count() > 1))
            throw new FormatException(AppLocale.T("Основная и резервные модели должны различаться.", "Primary and fallback models must be different."));
    }

    void ValidateCommands()
    {
        if (Core.Commands.Normalize(Name).Length is 0 or > 50)
            throw new FormatException(AppLocale.T("Укажите имя для обращения.", "Enter a wake name."));
        var words = Commands.Values.Append(Name).Select(Core.Commands.Normalize).ToArray();
        if (words.Any(string.IsNullOrEmpty) || words.Distinct().Count() != words.Length)
            throw new FormatException(AppLocale.T("Для имени и каждой команды нужны разные непустые фразы.", "Wake name and every voice command must be distinct and non-empty."));
        if (!Shortcuts.ContainsKey(LocalCommand.Stop) ||
            Shortcuts.Values.Distinct().Count() != Shortcuts.Count)
            throw new FormatException(AppLocale.T("Назначьте клавишу остановки и устраните повторы сочетаний.", "Assign a Stop hotkey and remove duplicate shortcuts."));
        foreach (var level in new[] { Risk.Significant, Risk.High })
        {
            var phrase = Consent.Phrase(level, Name);
            if (!Consent.Matches(phrase, true, true, level, Name) ||
                words.Contains(Core.Commands.Normalize(phrase)) || string.IsNullOrWhiteSpace(Consent.Strict))
                throw new FormatException(AppLocale.T("Проверьте фразы голосового согласия.", "Check voice consent phrases."));
        }
    }
}

internal sealed class OptionsFile(string directory)
{
    internal string Root { get; } = directory;
    internal static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS");
    string Filename => Path.Combine(Root, "settings.json");
    internal DateTime KnownWriteUtc { get; private set; } = DateTime.MinValue;
    internal DateTime LastWriteUtc => File.Exists(Filename) ? File.GetLastWriteTimeUtc(Filename) : DateTime.MinValue;
    internal bool ChangedExternally => LastWriteUtc > KnownWriteUtc;

    static readonly JsonSerializerOptions format = new()
    {
        WriteIndented = true,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    };

    internal Options Load()
    {
        byte[] contents;
        try { contents = File.ReadAllBytes(Filename); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var fresh = new Options();
            fresh.ApplyLanguageDefaults(AppLocale.Auto);
            return fresh;
        }

        var options = JsonSerializer.Deserialize<Options>(contents, format)
            ?? throw new InvalidDataException(AppLocale.T("Пустые настройки AERIS", "Empty AERIS settings"));
        options.Language = AppLocale.NormalizeUiSetting(options.Language);
        options.Voice = options.Voice with { Language = AppLocale.NormalizeSpeechSetting(options.Voice.Language) };
        options.Cloud = options.Cloud.WithoutLive();
        options.Validate();
        KnownWriteUtc = LastWriteUtc;
        return options;
    }

    internal void Save(Options options)
    {
        options.Validate();
        LocalFile.Save(Filename, JsonSerializer.SerializeToUtf8Bytes(options, format));
        KnownWriteUtc = LastWriteUtc;
    }
}
