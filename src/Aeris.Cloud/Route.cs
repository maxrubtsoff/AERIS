using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed class OfflineException(bool temporary) : Exception("Нет доступной разрешённой модели.")
{
    public bool Temporary { get; } = temporary;
    public HttpStatusCode? Status { get; init; }
    public string? Detail { get; init; }

    public string Describe(string provider) => Status switch
    {
        HttpStatusCode.Unauthorized => $"{provider} не принял ключ API (HTTP 401).",
        HttpStatusCode.PaymentRequired => $"{provider} отклонил запрос из-за оплаты или лимита (HTTP 402).",
        HttpStatusCode.Forbidden => $"{provider} запретил доступ (HTTP 403). Проверьте доступ к сервису из этой сети и права аккаунта.",
        HttpStatusCode.ProxyAuthenticationRequired => "Прокси не принял логин или пароль (HTTP 407).",
        HttpStatusCode.TooManyRequests => $"{provider} ограничил частоту запросов (HTTP 429).",
        HttpStatusCode.BadRequest when !string.IsNullOrWhiteSpace(Detail) => $"{provider} вернул HTTP 400: {Detail}",
        { } code => $"{provider} вернул ошибку HTTP {(int)code}.",
        null when !string.IsNullOrWhiteSpace(Detail) => $"Модель не ответила ({Detail}).",
        null => "Разрешённые модели недоступны."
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
