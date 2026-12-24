using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

public enum SpeechProvider { Local, Inworld, OpenAiCompatible }

public sealed record SpeechConfig(
    SpeechProvider Provider = SpeechProvider.Local,
    string? Url = null,
    string? ModelId = null,
    string Language = "auto")
{
    public Uri? Endpoint => string.IsNullOrWhiteSpace(Url) ? null : ModelProfile.ParseEndpoint(Url);
    public bool LocalEndpoint => Endpoint is { } u && u.IsLoopback &&
        (u.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 || u.Host == "localhost");

    public void Validate()
    {
        if (!Enum.IsDefined(Provider))
            throw new FormatException(CloudLocale.T("Неизвестный тип облачного распознавания речи.", "Unknown cloud speech provider."));
        if (Provider == SpeechProvider.OpenAiCompatible)
        {
            _ = ModelProfile.ParseEndpoint(Url ?? "");
            if (string.IsNullOrWhiteSpace(ModelId) || ModelId.Length > 120)
                throw new FormatException(CloudLocale.T(
                    "Укажите ID модели STT (например, whisper-1 или whisper-large-v3-turbo).",
                    "Enter an STT model ID (e.g., whisper-1 or whisper-large-v3-turbo)."));
        }
    }
}

// Universal OpenAI-compatible HTTP /audio/transcriptions STT client:
// works with OpenAI Whisper / gpt-4o-mini-transcribe, Groq Whisper, or local faster-whisper servers.
public sealed class OpenAiTranscriber : ITranscriber
{
    readonly Uri endpoint;
    readonly string modelId;
    readonly string? language;
    readonly Func<string?> readKey;
    readonly Func<HttpMessageHandler> handlerFactory;

    [SupportedOSPlatform("windows")]
    public OpenAiTranscriber(SpeechConfig config, IWebProxy? proxy = null, string? resolvedLanguage = null)
        : this(
            config.Endpoint ?? throw new ArgumentException("STT endpoint required"),
            config.ModelId ?? "whisper-1",
            EffectiveLanguage(config.Language, resolvedLanguage),
            () => Credentials.ReadCustomByEndpoint(config.Endpoint!, config.LocalEndpoint),
            () => ProviderConnection.Handler(proxy))
    { }

    internal static string? EffectiveLanguage(string? configLanguage, string? resolvedLanguage)
    {
        if (string.Equals(configLanguage, "detect", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrWhiteSpace(configLanguage) &&
            !configLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return configLanguage.Trim().ToLowerInvariant();
        return string.IsNullOrWhiteSpace(resolvedLanguage) ? null : resolvedLanguage.Trim().ToLowerInvariant();
    }

    internal OpenAiTranscriber(Uri endpoint, string modelId, string? language,
        Func<string?> readKey, Func<HttpMessageHandler> handlerFactory)
    {
        this.endpoint = endpoint;
        this.modelId = modelId;
        this.language = language;
        this.readKey = readKey;
        this.handlerFactory = handlerFactory;
    }

    public async Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop)
    {
        using var audio = new MemoryStream();
        await foreach (var chunk in pcm.WithCancellation(stop).ConfigureAwait(false))
        {
            if (chunk.Length == 0) continue;
            if (audio.Length + chunk.Length > 30 * 32000) break;
            audio.Write(chunk, 0, chunk.Length);
        }
        if (audio.Length == 0) return "";

        byte[] wav = BuildWav16kMono(audio.ToArray());
        using var client = new HttpClient(handlerFactory()) { Timeout = TimeSpan.FromSeconds(30) };
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wav);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(fileContent, "file", "speech.wav");
        form.Add(new StringContent(modelId), "model");
        if (!string.IsNullOrWhiteSpace(language))
            form.Add(new StringContent(language), "language");

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = form };
        var key = readKey();
        if (!string.IsNullOrWhiteSpace(key))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, stop).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(stop).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        return (doc.RootElement.Field("text") ?? "").Trim();
    }

    internal static byte[] BuildWav16kMono(byte[] pcm)
    {
        var wav = new byte[44 + pcm.Length];
        using var ms = new MemoryStream(wav);
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        bw.Write("RIFF"u8);
        bw.Write(36 + pcm.Length);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);          // PCM chunk size
        bw.Write((short)1);    // AudioFormat = PCM
        bw.Write((short)1);    // Mono
        bw.Write(16000);       // SampleRate
        bw.Write(32000);       // ByteRate = 16000 * 1 * 16/8
        bw.Write((short)2);    // BlockAlign
        bw.Write((short)16);   // BitsPerSample
        bw.Write("data"u8);
        bw.Write(pcm.Length);
        bw.Write(pcm);
        return wav;
    }
}
