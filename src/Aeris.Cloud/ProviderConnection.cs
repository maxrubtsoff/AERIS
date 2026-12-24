using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

[SupportedOSPlatform("windows")]
public static class Credentials
{
    static string PathFor(Model model) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS", model switch
        {
            Model.Luna or Model.LunaFast or Model.Terra => "openai.dpapi",
            Model.Flash => "deepseek.dpapi",
            Model.Nano => "mistral.dpapi",
            _ => throw new ArgumentOutOfRangeException(nameof(model))
        });

    public static string BuiltinPath(Model model) => PathFor(model);

    public static bool Installed(Model model) => Models.Planners.Contains(model) && File.Exists(PathFor(model));

    public static string CustomPath(Uri endpoint)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(endpoint.AbsoluteUri));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AERIS", $"provider-{Convert.ToHexString(hash)}.dpapi");
    }

    public static bool Installed(Model model, ModelProfile? profile) => profile switch
    {
        null => Installed(model),
        { IsGeminiLive: true } => false,
        { UseChatGptOAuth: true } => ChatGptOAuth.IsConnected,
        _ => profile.Local || File.Exists(CustomPath(profile.Endpoint))
    };

    public static string? ReadCustomByEndpoint(Uri endpoint, bool allowMissingIfLocal = false)
    {
        string path = CustomPath(endpoint);
        return allowMissingIfLocal && !File.Exists(path) ? null : (File.Exists(path) ? ReadFile(path, 1) : null);
    }

    internal static string? ReadCustom(ModelProfile profile)
    {
        string path = CustomPath(profile.Endpoint);
        return profile.Local && !File.Exists(path) ? null : ReadFile(path, 1);
    }

    internal static string Read(Model model) => ReadFile(PathFor(model), 12);

    static string ReadFile(string path, int minimum)
    {
        byte[] key = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try
        {
            if (key.Length < minimum || key.Any(b => b is < 33 or > 126)) throw new InvalidDataException();
            return Encoding.ASCII.GetString(key);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static void Check(Model model) => _ = Read(model);
}

// The only public inference entry is billed. No redirects, cookies, fallback or automatic
// replay of a POST. Windows validates the TLS certificate.
public sealed class ProviderConnection : IModelClient, IDisposable
{
    private readonly MeteredClient billed;
    private readonly HttpClient http;
    private readonly Func<Model, string> key;
    private readonly Func<ModelProfile, string?> customKey;
    private readonly Func<CancellationToken, Task<string>>? oauthToken;

    internal static SocketsHttpHandler Handler(IWebProxy? proxy) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(3),
        UseProxy = proxy != null,
        Proxy = proxy
    };

    [SupportedOSPlatform("windows")]
    public ProviderConnection(IAccounting accounting, IWebProxy? proxy = null)
        : this(accounting, Credentials.Read, Handler(proxy), Credentials.ReadCustom,
            ct => ChatGptOAuth.GetAccessTokenAsync(proxy, ct)) { }

    internal ProviderConnection(IAccounting accounting, Func<Model, string> key, HttpMessageHandler rest,
        Func<ModelProfile, string?>? customKey = null, Func<CancellationToken, Task<string>>? oauthToken = null)
    {
        this.customKey = customKey ?? (_ => throw new FileNotFoundException());
        this.oauthToken = oauthToken;
        this.key = key;
        http = new HttpClient(rest)
        {
            MaxResponseContentBufferSize = 2_097_152,
            Timeout = Timeout.InfiniteTimeSpan
        };
        billed = new MeteredClient(accounting, Send);
    }

    public Task<Reply> AskAsync(Query query, CancellationToken token)
    {
        // Historical models still have an id for reports. Reject them before billing.
        if (query.Model is Model.Qwen or Model.Live || query.Omni != null || query.Video != null || query.Profile?.IsGeminiLive == true)
            return Task.FromException<Reply>(new NotSupportedException("Поставщик отключён."));
        return billed.AskAsync(query, token);
    }

    // A best-effort handshake on the very same pool as the billed POST.
    // No API key, content, redirects or model invocation.
    public async Task Warm(Model model, CancellationToken token)
    {
        if (!Models.Planners.Contains(model)) return;
        using var request = new HttpRequestMessage(HttpMethod.Head, new Uri(Wire.Endpoint(model), "/"))
        {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
    }

    public static async Task<bool> Reachable(Model model, CancellationToken token,
        ModelProfile? profile = null, IWebProxy? proxy = null)
    {
        if (model == Model.Custom ? profile == null || profile.IsGeminiLive : !Models.Planners.Contains(model) || profile != null) return false;
        profile?.Validate();
        var endpoint = profile?.Endpoint ?? Wire.Endpoint(model);
        using var client = new HttpClient(Handler(proxy));
        bool catalog = endpoint == OpenRouter.Qwen4.Endpoint;
        using var request = catalog
            ? new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "/api/v1/models"))
            : new HttpRequestMessage(HttpMethod.Head, new Uri(endpoint, "/"));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (catalog) return response.IsSuccessStatusCode;
        return (int)response.StatusCode < 500 && response.StatusCode is not
            (HttpStatusCode.Forbidden or HttpStatusCode.ProxyAuthenticationRequired or HttpStatusCode.TooManyRequests);
    }

    Task<Reply> Send(Query query, CancellationToken token) =>
        Adapters.For(query).Send(this, query, token);

    internal async Task<Reply> Post(Query query, byte[] body, Action<HttpRequestMessage, string> authorize, JsonAdapter adapter, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, query.Profile?.Endpoint ?? Wire.Endpoint(query.Model))
        {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new Once(body)
        };
        string? secret = query.Profile switch
        {
            { UseChatGptOAuth: true } => oauthToken != null
                ? await oauthToken(token).ConfigureAwait(false)
                : throw new FileNotFoundException("Аккаунт ChatGPT не подключён."),
            { } profile => customKey(profile),
            null => key(query.Model)
        };
        if (secret != null) authorize(request, secret);
        else if (query.Profile?.Local != true) throw new FileNotFoundException();
        bool wantsStream = query.TextDelta != null || query.OnToolCall != null || query.Profile?.UseChatGptOAuth == true;
        if (wantsStream)
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var response = await http.SendAsync(request,
            wantsStream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        query.OnHeaders?.Invoke();
        if (!response.IsSuccessStatusCode)
        {
            string? detail = await ReadErrorDetail(response, token).ConfigureAwait(false);
            var err = new HttpRequestException(detail ?? $"HTTP {(int)response.StatusCode}", null, response.StatusCode);
            if (!string.IsNullOrWhiteSpace(detail)) err.Data["detail"] = detail;
            throw err;
        }
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        bool isSse = string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase)
            || query.Profile?.UseChatGptOAuth == true
            || (wantsStream && !string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase));
        if (isSse)
        {
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            return await adapter.StreamReply(stream, query, token).ConfigureAwait(false);
        }
        await response.Content.LoadIntoBufferAsync(2_097_152, token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        return adapter.Decode(json.RootElement);
    }

    static async Task<string?> ReadErrorDetail(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (raw.Length > 4096) raw = raw[..4096];
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                {
                    var parts = new List<string>();
                    if (err.Field("code") is { Length: > 0 } code) parts.Add($"code={code}");
                    if (err.Field("param") is { Length: > 0 } param) parts.Add($"param={param}");
                    if (err.Field("message") is { Length: > 0 } msg) parts.Add(msg);
                    if (parts.Count > 0) return Truncate(string.Join(" · ", parts), 240);
                }
                if (root.Field("detail") is { Length: > 0 } d) return Truncate(d, 240);
                if (root.Field("message") is { Length: > 0 } m) return Truncate(m, 240);
            }
            catch (JsonException) { }
            return Truncate(raw.Replace('\r', ' ').Replace('\n', ' ').Trim(), 200);
        }
        catch { return null; }
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    sealed class Once : HttpContent
    {
        readonly byte[] body;
        int sent;
        public Once(byte[] body)
        {
            this.body = body;
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        protected override bool TryComputeLength(out long length) { length = body.Length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            if (Interlocked.Exchange(ref sent, 1) != 0) throw new InvalidOperationException("Повтор заблокирован.");
            return stream.WriteAsync(body, 0, body.Length, token);
        }
    }

    public async Task<IReadOnlyList<Balance>> DeepSeekBalance(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key(Model.Flash));
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var result = new List<Balance>();
        foreach (var item in json.RootElement.GetProperty("balance_infos").EnumerateArray())
            if (item.Field("currency") is "USD" or "CNY" &&
                decimal.TryParse(item.Field("total_balance"), System.Globalization.CultureInfo.InvariantCulture, out var value))
                result.Add(new Balance(item.Field("currency")!, value));
        return result;
    }

    public void Dispose() => http.Dispose();
}

public record Balance(string Currency, decimal Amount);
