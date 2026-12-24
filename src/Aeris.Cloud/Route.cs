using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed class OfflineException(bool temporary) : Exception(CloudLocale.T("Нет доступной разрешённой модели.", "No allowed model is available."))
{
    public bool Temporary { get; } = temporary;
    public HttpStatusCode? Status { get; init; }
    public string? Detail { get; init; }

    public string Describe(string provider) => Status switch
    {
        HttpStatusCode.Unauthorized => CloudLocale.T($"{provider} не принял ключ API (HTTP 401).", $"{provider} rejected the API key (HTTP 401)."),
        HttpStatusCode.PaymentRequired => CloudLocale.T($"{provider} отклонил запрос из-за оплаты или лимита (HTTP 402).", $"{provider} rejected the request due to billing or quota (HTTP 402)."),
        HttpStatusCode.Forbidden => CloudLocale.T(
            $"{provider} запретил доступ (HTTP 403). Проверьте доступ к сервису из этой сети и права аккаунта.",
            $"{provider} denied access (HTTP 403). Check network access and account permissions."),
        HttpStatusCode.ProxyAuthenticationRequired => CloudLocale.T("Прокси не принял логин или пароль (HTTP 407).", "Proxy rejected username or password (HTTP 407)."),
        HttpStatusCode.TooManyRequests => CloudLocale.T($"{provider} ограничил частоту запросов (HTTP 429).", $"{provider} rate-limited the request (HTTP 429)."),
        HttpStatusCode.BadRequest when !string.IsNullOrWhiteSpace(Detail) => CloudLocale.T($"{provider} вернул HTTP 400: {Detail}", $"{provider} returned HTTP 400: {Detail}"),
        { } code => CloudLocale.T($"{provider} вернул ошибку HTTP {(int)code}.", $"{provider} returned HTTP error {(int)code}."),
        null when !string.IsNullOrWhiteSpace(Detail) => CloudLocale.T($"Модель не ответила ({Detail}).", $"Model did not respond ({Detail})."),
        null => CloudLocale.T("Разрешённые модели недоступны.", "No allowed models are available.")
    };
}

public sealed record Routed<T>(T Model, Reply Reply);

// A decision starts with the primary. A late reply only completes its abandoned task,
// never a successor. Spending and permission errors must not lead to another provider.
public sealed class Route<T>(IEnumerable<T> allowed, TimeSpan? timeout = null) where T : struct
{
    readonly T[] order = allowed.Distinct().ToArray();
    readonly TimeSpan duration = timeout ?? TimeSpan.FromSeconds(35);
    readonly Lock sync = new();
    T? current;

    public async Task<Routed<T>> AskAsync(Func<T, CancellationToken, Task<Reply>> ask,
        Action<T, T>? switched, CancellationToken token)
    {
        bool temporary = false;
        HttpStatusCode? status = null;
        string? detail = null;
        Routed<T>? emptyReply = null;
        foreach (var model in order)
        {
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(duration);
            try
            {
                var response = await ask(model, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(response.Text) && (response.ToolCalls == null || response.ToolCalls.Length == 0))
                {
                    if (response.Usage != null) emptyReply ??= new(model, response);
                    continue;
                }
                T before;
                lock (sync)
                {
                    before = current ?? order[0];
                    current = model;
                }
                if (!EqualityComparer<T>.Default.Equals(before, model)) switched?.Invoke(before, model);
                return new(model, response);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { temporary = true; }
            catch (HttpRequestException ex)
            {
                status = ex.StatusCode;
                if (ex.Data["detail"] is string d && !string.IsNullOrWhiteSpace(d)) detail = d;
                if (ex.StatusCode == null || (int)ex.StatusCode >= 500) temporary = true;
            }
            catch (Exception ex) when (ex is WebSocketException or TimeoutException) { temporary = true; }
            catch (Exception ex) when (ex is FileNotFoundException or CryptographicException or JsonException or InvalidDataException)
            {
                if (detail == null)
                {
                    var m = $"{ex.GetType().Name}: {ex.Message}";
                    detail = m.Length <= 220 ? m : m[..220] + "…";
                }
            }
        }
        token.ThrowIfCancellationRequested();
        if (emptyReply != null) return emptyReply;
        throw new OfflineException(temporary) { Status = status, Detail = detail };
    }
}
