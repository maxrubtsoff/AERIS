using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Aeris.Core;

namespace Aeris.Windows;

// Native HTTP helper for reading web pages or downloading files cleanly with the
// configured AERIS proxy, timeouts, and Content-Type verification (replacing fragile PowerShell Invoke-WebRequest).
internal static partial class WebFetcher
{
    const int MaxTextDownloadBytes = 1_500_000;
    const int MaxFileDownloadBytes = 50_000_000;
    const int MaxReturnedChars = 14_000;

    static HttpClient CreateClient(IWebProxy? proxy, HttpMessageHandler? customHandler = null)
    {
        HttpMessageHandler handler = customHandler ?? new SocketsHttpHandler
        {
            UseProxy = proxy != null,
            Proxy = proxy,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var client = new HttpClient(handler, disposeHandler: customHandler == null)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        return client;
    }

    internal static Uri ValidateHttpUri(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
            throw new FormatException("Укажите корректный http:// или https:// URL.");
        return uri;
    }

    internal static async Task<string> ReadTextAsync(string url, IWebProxy? proxy, CancellationToken ct,
        HttpMessageHandler? customHandler = null)
    {
        var uri = ValidateHttpUri(url);
        using var client = CreateClient(proxy, customHandler);
        using var resp = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "unknown";
        if (!resp.IsSuccessStatusCode)
            return $"HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) — {uri.AbsoluteUri}";

        var bytes = await ReadBoundedAsync(resp.Content, MaxTextDownloadBytes, ct).ConfigureAwait(false);
        string raw = Encoding.UTF8.GetString(bytes);
        string text = mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
            ? HtmlToText(raw)
            : raw.Trim();
        text = Privacy.CleanPreservingUrls(text);
        if (text.Length > MaxReturnedChars)
            text = text[..MaxReturnedChars] + "\n...[обрезано]";
        return $"HTTP {(int)resp.StatusCode} ({mediaType}, {bytes.Length} Б):\n{text}";
    }

    internal static async Task<string> DownloadAsync(string url, string? savePath, IWebProxy? proxy, CancellationToken ct,
        HttpMessageHandler? customHandler = null)
    {
        var uri = ValidateHttpUri(url);
        using var client = CreateClient(proxy, customHandler);
        using var resp = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        if (!resp.IsSuccessStatusCode)
            return $"Ошибка загрузки: HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}) — {uri.AbsoluteUri}";

        var bytes = await ReadBoundedAsync(resp.Content, MaxFileDownloadBytes, ct).ConfigureAwait(false);
        string dest = ResolvePath(savePath, uri, mediaType);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        await File.WriteAllBytesAsync(dest, bytes, ct).ConfigureAwait(false);

        string warning = "";
        string ext = Path.GetExtension(dest).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" &&
            !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            warning = $" ВНИМАНИЕ: сервер вернул {mediaType} вместо изображения — проверь файл!";

        return $"Скачано: {dest} ({bytes.Length} Б, {mediaType}).{warning}";
    }

    static string ResolvePath(string? savePath, Uri uri, string mediaType)
    {
        if (!string.IsNullOrWhiteSpace(savePath))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(savePath.Trim()));
        string name = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            name = "download";
        if (!Path.HasExtension(name))
        {
            name += mediaType.ToLowerInvariant() switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "image/gif" => ".gif",
                "application/pdf" => ".pdf",
                "application/json" => ".json",
                "text/html" => ".html",
                _ => ".bin"
            };
        }
        return Path.Combine(Path.GetTempPath(), $"aeris-dl-{Guid.NewGuid():N}"[..17] + "-" + name);
    }

    static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var src = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buf = new byte[16_384];
        int read;
        while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            int take = Math.Min(read, maxBytes - (int)ms.Length);
            if (take > 0) ms.Write(buf, 0, take);
            if (ms.Length >= maxBytes) break;
        }
        return ms.ToArray();
    }

    internal static string HtmlToText(string html)
    {
        var s = ScriptStyleRegex().Replace(html, " ");
        s = TagRegex().Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = WhitespaceRegex().Replace(s, " ");
        return s.Trim();
    }

    [GeneratedRegex(@"<(script|style|noscript|svg)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"[ \t\r\n]+")]
    private static partial Regex WhitespaceRegex();
}
