using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed record ChatGptAccountInfo(string Email, string Name, DateTimeOffset ExpiresAtUtc, string ClientId);

internal sealed record ChatGptSession(
    string ClientId,
    string HostId,
    string AccessToken,
    string RefreshToken,
    DateTimeOffset ExpiresAtUtc,
    string Email,
    string Name);

// Official "Sign in with ChatGPT" OAuth 2.0 + PKCE (dynamic_agent_client) integration.
// Tokens are persisted strictly encrypted via Windows DPAPI (CurrentUser) and refreshed automatically.
public static class ChatGptOAuth
{
    public const string DynamicClientId = "dynamic_agent_client";
    public const string AuthorizeEndpoint = "https://auth.openai.com/api/accounts/authorize";
    public const string TokenEndpoint = "https://auth.openai.com/api/accounts/oauth/token";
    public const string InferenceUrl = "https://api.openai.com/v1/responses";
    public const string Scope = "openid profile email offline_access chatgpt.tokens.use.direct resource.invoke";
    public const string Resource = "https://api.openai.com/v1";

    static readonly SemaphoreSlim refreshGate = new(1, 1);

    public static string VaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AERIS", "chatgpt-oauth.dpapi");

    [SupportedOSPlatform("windows")]
    public static bool IsConnected => ReadSession() is { AccessToken.Length: > 0 };

    [SupportedOSPlatform("windows")]
    public static ChatGptAccountInfo? CurrentAccount() =>
        ReadSession() is { AccessToken.Length: > 0 } s
            ? new ChatGptAccountInfo(s.Email, s.Name, s.ExpiresAtUtc, s.ClientId)
            : null;

    [SupportedOSPlatform("windows")]
    public static void SignOut()
    {
        try
        {
            if (File.Exists(VaultPath)) File.Delete(VaultPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static (string Verifier, string Challenge) CreatePkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }

    public static string NormalizeHostId(string? hostId)
    {
        if (string.IsNullOrWhiteSpace(hostId)) return $"urn:uuid:{Guid.NewGuid():D}";
        var trimmed = hostId.Trim();
        return trimmed.StartsWith("urn:", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("did:", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"urn:uuid:{trimmed}";
    }

    public static string BuildAuthorizeUrl(
        string clientId, string hostId, string redirectUri, string state, string nonce, string codeChallenge)
    {
        var effectiveClientId = string.IsNullOrWhiteSpace(clientId) ? DynamicClientId : clientId;
        var pairs = new List<(string K, string V)>
        {
            ("response_type", "code"),
            ("client_id", effectiveClientId),
            ("redirect_uri", redirectUri),
            ("scope", Scope),
            ("resource", Resource),
            ("state", state),
            ("nonce", nonce),
            ("code_challenge", codeChallenge),
            ("code_challenge_method", "S256"),
            ("ext_agent_host_id", NormalizeHostId(hostId))
        };
        if (string.Equals(effectiveClientId, DynamicClientId, StringComparison.Ordinal))
            pairs.Add(("agent_name_hint", "AERIS"));
        var query = string.Join("&", pairs.Select(p => $"{Uri.EscapeDataString(p.K)}={Uri.EscapeDataString(p.V)}"));
        return $"{AuthorizeEndpoint}?{query}";
    }

    [SupportedOSPlatform("windows")]
    public static async Task<ChatGptAccountInfo> SignInAsync(
        IWebProxy? proxy, Action<string>? openBrowser, CancellationToken ct)
    {
        var existing = ReadSession();
        var hostId = NormalizeHostId(existing?.HostId);
        var initialClientId = !string.IsNullOrWhiteSpace(existing?.ClientId)
            && !string.Equals(existing.ClientId, DynamicClientId, StringComparison.Ordinal)
            ? existing.ClientId
            : DynamicClientId;

        var (verifier, challenge) = CreatePkce();
        var state = Base64Url(RandomNumberGenerator.GetBytes(24));
        var nonce = Base64Url(RandomNumberGenerator.GetBytes(24));

        int port = PickFreeLoopbackPort();
        string redirectUri = $"http://127.0.0.1:{port}/auth/callback";
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/auth/callback/");
        listener.Start();

        var authUrl = BuildAuthorizeUrl(initialClientId, hostId, redirectUri, state, nonce, challenge);
        if (openBrowser != null) openBrowser(authUrl);
        else Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var stopListener = timeout.Token.Register(() =>
        {
            try { listener.Stop(); } catch { }
        });

        HttpListenerContext ctx;
        try { ctx = await listener.GetContextAsync().ConfigureAwait(false); }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            throw new OperationCanceledException(CloudLocale.T(
                "Время ожидания входа через ChatGPT истекло или вход отменён.",
                "ChatGPT sign-in timed out or was cancelled."));
        }

        var qs = ctx.Request.QueryString;
        string? error = qs["error"];
        string? errorDesc = qs["error_description"];
        string? returnedState = qs["state"];
        string? code = qs["code"];
        string? callbackClientId = qs["client_id"] ?? qs["issued_client_id"];

        if (!string.IsNullOrEmpty(error))
        {
            await WriteCallbackHtml(ctx.Response, false, CloudLocale.T($"Вход отклонён: {errorDesc ?? error}", $"Sign-in rejected: {errorDesc ?? error}")).ConfigureAwait(false);
            throw new InvalidOperationException(CloudLocale.T($"OpenAI отклонил вход: {errorDesc ?? error}", $"OpenAI rejected sign-in: {errorDesc ?? error}"));
        }
        if (!string.Equals(returnedState, state, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(code))
        {
            await WriteCallbackHtml(ctx.Response, false, CloudLocale.T("Некорректный ответ авторизации (state/code).", "Invalid authorization response (state/code).")).ConfigureAwait(false);
            throw new InvalidOperationException(CloudLocale.T("Некорректный ответ OAuth (несовпадение state или пустой code).", "Invalid OAuth response (state mismatch or empty code)."));
        }

        string exchangeClientId = !string.IsNullOrWhiteSpace(callbackClientId) ? callbackClientId : initialClientId;
        if (!string.Equals(exchangeClientId, DynamicClientId, StringComparison.Ordinal))
        {
            // Persist hostId + issued client_id immediately so a retry doesn't lose dynamic registration.
            SaveSession(new ChatGptSession(exchangeClientId, hostId, "", "", DateTimeOffset.MinValue,
                existing?.Email ?? "", existing?.Name ?? ""));
        }

        ChatGptSession session;
        try
        {
            session = await ExchangeCodeAsync(
                code, verifier, redirectUri, exchangeClientId, hostId,
                ProviderConnection.Handler(proxy), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await WriteCallbackHtml(ctx.Response, false, CloudLocale.T($"Не удалось завершить вход: {ex.Message}", $"Could not complete sign-in: {ex.Message}")).ConfigureAwait(false);
            throw;
        }

        SaveSession(session);
        await WriteCallbackHtml(ctx.Response, true, CloudLocale.T(
            "Вход в ChatGPT выполнен! Можно закрыть вкладку и вернуться в AERIS.",
            "Signed in to ChatGPT! You can close this tab and return to AERIS.")).ConfigureAwait(false);
        return new ChatGptAccountInfo(session.Email, session.Name, session.ExpiresAtUtc, session.ClientId);
    }

    internal static async Task<ChatGptSession> ExchangeCodeAsync(
        string code, string verifier, string redirectUri, string clientId, string hostId,
        HttpMessageHandler handler, CancellationToken ct)
    {
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier,
            ["resource"] = Resource
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string cidKind = string.Equals(clientId, DynamicClientId, StringComparison.Ordinal)
                ? DynamicClientId
                : (clientId.Length <= 12 ? clientId : clientId[..12] + "…");
            throw new HttpRequestException(CloudLocale.T(
                $"Не удалось получить OAuth-токен ({(int)resp.StatusCode}, cid={cidKind}): {Short(body)}",
                $"Failed to obtain OAuth token ({(int)resp.StatusCode}, cid={cidKind}): {Short(body)}"), null, resp.StatusCode);
        }

        return ParseTokenResponse(body, clientId, hostId, previous: null);
    }

    internal static async Task<ChatGptSession> RefreshSessionAsync(
        ChatGptSession current, HttpMessageHandler handler, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(current.RefreshToken))
            throw new InvalidOperationException(CloudLocale.T("Нет refresh_token — войдите через ChatGPT заново.", "Missing refresh_token — please sign in with ChatGPT again."));
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = current.RefreshToken,
            ["client_id"] = current.ClientId,
            ["resource"] = Resource
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(CloudLocale.T(
                $"Не удалось обновить токен ChatGPT ({(int)resp.StatusCode}). Войдите заново.",
                $"Failed to refresh ChatGPT token ({(int)resp.StatusCode}). Please sign in again."), null, resp.StatusCode);

        return ParseTokenResponse(body, current.ClientId, current.HostId, current);
    }

    [SupportedOSPlatform("windows")]
    public static async Task<string> GetAccessTokenAsync(IWebProxy? proxy, CancellationToken ct)
    {
        var session = ReadSession()
            ?? throw new FileNotFoundException(CloudLocale.T(
                "Аккаунт ChatGPT не подключён. Нажмите «Войти через ChatGPT» в настройках.",
                "ChatGPT account is not connected. Click \"Sign in with ChatGPT\" in Settings."));
        if (session.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(3) && session.AccessToken.Length > 0)
            return session.AccessToken;

        await refreshGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            session = ReadSession() ?? session;
            if (session.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(3) && session.AccessToken.Length > 0)
                return session.AccessToken;
            var refreshed = await RefreshSessionAsync(session, ProviderConnection.Handler(proxy), ct).ConfigureAwait(false);
            SaveSession(refreshed);
            return refreshed.AccessToken;
        }
        finally
        {
            refreshGate.Release();
        }
    }

    internal static ChatGptSession ParseTokenResponse(string json, string fallbackClientId, string hostId, ChatGptSession? previous)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var access = root.Field("access_token") ?? throw new InvalidDataException("В ответе OAuth нет access_token.");
        var refresh = root.Field("refresh_token") ?? previous?.RefreshToken ?? "";
        var (email, name, aud) = DecodeIdTokenClaims(root.Field("id_token"));
        var issuedClientId = root.Field("client_id")
            ?? (!string.Equals(fallbackClientId, DynamicClientId, StringComparison.Ordinal) ? fallbackClientId : null)
            ?? (!string.IsNullOrWhiteSpace(aud) && !string.Equals(aud, DynamicClientId, StringComparison.Ordinal) ? aud : null)
            ?? fallbackClientId;
        int expiresIn = root.Number("expires_in") ?? 3600;
        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(expiresIn, 60, 86400 * 30));

        if (string.IsNullOrWhiteSpace(email)) email = previous?.Email ?? "ChatGPT";
        if (string.IsNullOrWhiteSpace(name)) name = previous?.Name ?? "";

        return new ChatGptSession(issuedClientId, NormalizeHostId(hostId), access, refresh, expiresAt, email, name);
    }

    internal static (string Email, string Name, string Aud) DecodeIdTokenClaims(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt)) return ("", "", "");
        var parts = jwt.Split('.');
        if (parts.Length < 2) return ("", "", "");
        try
        {
            var payload = Base64UrlDecode(parts[1]);
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            string aud = root.Field("aud") ?? "";
            if (aud.Length == 0 && root.TryGetProperty("aud", out var audEl) && audEl.ValueKind == JsonValueKind.Array && audEl.GetArrayLength() > 0)
                aud = audEl[0].GetString() ?? "";
            return (root.Field("email") ?? "", root.Field("name") ?? "", aud);
        }
        catch { return ("", "", ""); }
    }

    [SupportedOSPlatform("windows")]
    static ChatGptSession? ReadSession()
    {
        if (!File.Exists(VaultPath)) return null;
        try
        {
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(VaultPath), null, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<ChatGptSession>(raw); }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        catch { return null; }
    }

    [SupportedOSPlatform("windows")]
    static void SaveSession(ChatGptSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(VaultPath)!);
        var raw = JsonSerializer.SerializeToUtf8Bytes(session);
        try
        {
            var cipher = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            var temp = VaultPath + ".tmp";
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, VaultPath, overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    static int PickFreeLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        return ((IPEndPoint)tcp.LocalEndpoint).Port;
    }

    static async Task WriteCallbackHtml(HttpListenerResponse resp, bool ok, string message)
    {
        string lang = CloudLocale.IsRussian ? "ru" : "en";
        string heading = ok
            ? CloudLocale.T("AERIS подключён", "AERIS Connected")
            : CloudLocale.T("Ошибка входа", "Sign-in Error");
        string html = $$"""
            <!DOCTYPE html><html lang="{{lang}}"><head><meta charset="utf-8"><title>AERIS • ChatGPT</title>
            <style>body{margin:0;height:100vh;display:flex;align-items:center;justify-content:center;background:#0b1220;color:#f1f5f9;font-family:Segoe UI,sans-serif}
            .card{padding:28px 34px;border-radius:16px;background:#132036;border:1px solid {{(ok ? "#38bdf8" : "#f43f5e")}};max-width:440px;text-align:center}
            h2{margin:0 0 10px;color:{{(ok ? "#38bdf8" : "#fda4af")}}}p{margin:0;color:#cbd5e1;font-size:14px}</style></head>
            <body><div class="card"><h2>{{heading}}</h2><p>{{WebUtility.HtmlEncode(message)}}</p></div></body></html>
            """;
        var bytes = Encoding.UTF8.GetBytes(html);
        resp.StatusCode = ok ? 200 : 400;
        resp.ContentType = "text/html; charset=utf-8";
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
    }

    static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static byte[] Base64UrlDecode(string value)
    {
        string s = value.Replace('-', '+').Replace('_', '/');
        s += (s.Length % 4) switch { 2 => "==", 3 => "=", _ => "" };
        return Convert.FromBase64String(s);
    }

    static string Short(string s) => s.Length <= 420 ? s : s[..420] + "…";
}
