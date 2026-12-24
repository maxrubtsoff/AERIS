using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.Versioning;
using System.Text.Json;

namespace Aeris.Cloud;

public interface ITranscriber
{
    void Prepare() { }
    void Reset() { }
    Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop);
    Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop,
        Action<string> preview) => Recognize(session, task, pcm, stop);
}

// One utterance per stream. Never reuse a previous speaker's context or accept
// an interim transcript as a complete command.
public sealed class Inworld(Spending book, IWebProxy? proxy = null, string? language = "ru") : ITranscriber
{
    public const string Label = "Inworld STT-1.5";
    internal const string ModelId = "inworld/inworld-stt-1.5-realtime";
    static readonly Uri Endpoint = new("wss://openrouter.ai/api/alpha/realtime?model=" + ModelId);
    internal static decimal Price(int milliseconds) => milliseconds * .10m / 3_600_000m;

    // Only the handshake is speculative. No config, audio or recognition request
    // before VAD and the spending reservation. Never reconnect in an idle loop.
    sealed class WarmSocket
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Task<ClientWebSocket> Ready;

        [SupportedOSPlatform("windows")]
        internal WarmSocket(Inworld owner) => Ready = Task.Run(() => owner.Open(Stop.Token));

        internal void Release()
        {
            Stop.Cancel();
            _ = Ready.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully) task.Result.Dispose();
                else _ = task.Exception;
                Stop.Dispose();
            }, TaskScheduler.Default);
        }
    }

    WarmSocket? warm;

    [SupportedOSPlatform("windows")]
    public void Prepare()
    {
        if (Volatile.Read(ref warm) != null) return;
        var pending = new WarmSocket(this);
        if (Interlocked.CompareExchange(ref warm, pending, null) != null) pending.Release();
        else _ = Expire(pending);
    }

    async Task Expire(WarmSocket pending)
    {
        await Task.Delay(TimeSpan.FromSeconds(55));
        if (Interlocked.CompareExchange(ref warm, null, pending) == pending) pending.Release();
    }

    public void Reset() => Interlocked.Exchange(ref warm, null)?.Release();

    [SupportedOSPlatform("windows")]
    async Task<ClientWebSocket> Open(CancellationToken cancel)
    {
        var socket = new ClientWebSocket();
        try
        {
            socket.Options.CollectHttpResponseDetails = true;
            socket.Options.SetRequestHeader("Authorization", "Bearer " + Credentials.ReadCustom(OpenRouter.Qwen4));
            using var transport = new HttpMessageInvoker(ProviderConnection.Handler(proxy));
            await socket.ConnectAsync(Endpoint, transport, cancel);
            return socket;
        }
        catch (WebSocketException) when ((int)socket.HttpStatusCode >= 400)
        {
            var code = socket.HttpStatusCode;
            socket.Dispose();
            throw new HttpRequestException("Inworld handshake rejected", null, code);
        }
        catch { socket.Dispose(); throw; }
    }

    [SupportedOSPlatform("windows")]
    async Task<ClientWebSocket> Connect(CancellationToken cancel)
    {
        var pending = Interlocked.Exchange(ref warm, null);
        if (pending == null) return await Open(cancel);
        using var lifetime = pending.Stop;
        using var registration = cancel.Register(lifetime.Cancel);
        try { return await pending.Ready; }
        catch (HttpRequestException ex) when ((int?)ex.StatusCode is >= 400 and < 500) { throw; }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException && !cancel.IsCancellationRequested)
        { return await Open(cancel); }
    }

    [SupportedOSPlatform("windows")]
    public Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop) =>
        Recognize(session, task, pcm, stop, _ => { });

    [SupportedOSPlatform("windows")]
    public async Task<string> Recognize(Guid session, Guid task, IAsyncEnumerable<byte[]> pcm, CancellationToken stop,
        Action<string> preview)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        lifetime.CancelAfter(TimeSpan.FromSeconds(36));
        var cancel = lifetime.Token;
        var watch = Stopwatch.StartNew();
        using var socket = await Connect(cancel);
        var ticket = book.ReserveSpeech(session, task);
        ChargeStatus status = ChargeStatus.Failed;
        int? billed = 0;
        try
        {
            // The local detector already chose the turn boundaries. A second VAD
            // could discard quiet commands or split a correction into two finals.
            await Send(new { transcribeConfig = new { language = string.IsNullOrWhiteSpace(language) ? "en" : language, audioEncoding = "LINEAR16",
                sampleRateHertz = 16000, numberOfChannels = 1, inworldSttV1Config = new { vadThreshold = 0 } } });
            var read = Receive(socket, cancel, preview);
            try
            {
                int bytes = 0;
                await foreach (var chunk in pcm.WithCancellation(cancel))
                {
                    if (read.IsCompleted || chunk.Length % 2 != 0 || chunk.Length > 30 * 32000 - bytes)
                        throw new InvalidDataException();
                    bytes += chunk.Length;
                    billed = null;
                    await Send(new { audioChunk = new { content = chunk } });
                }
                if (bytes == 0) return "";
                await Send(new { closeStream = new { } });
                lifetime.CancelAfter(TimeSpan.FromSeconds(4));
                var response = await read;
                billed = response.AudioMs;
                status = ChargeStatus.Received;
                return response.Text;
            }
            finally
            {
                lifetime.Cancel();
                await ((Task)read).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch (OperationCanceledException) { status = ChargeStatus.Cancelled; throw; }
        finally { book.CompleteSpeech(ticket, status, watch.ElapsedMilliseconds, billed); }

        async Task Send(object message)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(message);
            try { await socket.SendAsync(data.AsMemory(), WebSocketMessageType.Text, true, cancel); }
            finally { Array.Clear(data); }
        }
    }

    internal static async Task<(string Text, int? AudioMs)> Receive(WebSocket socket, CancellationToken cancel, Action<string>? preview = null)
    {
        var buffer = new byte[65536];
        var finals = new List<string>();
        bool interim = false;
        string Completed() => interim ? "" : string.Join(" ", finals);
        while (true)
        {
            int length = 0;
            ValueWebSocketReceiveResult part;
            do
            {
                if (length == buffer.Length) throw new InvalidDataException();
                part = await socket.ReceiveAsync(buffer.AsMemory(length), cancel);
                if (part.MessageType == WebSocketMessageType.Close && socket.CloseStatus == WebSocketCloseStatus.NormalClosure)
                    return (Completed(), null);
                if (part.MessageType != WebSocketMessageType.Text) throw new InvalidDataException();
                length += part.Count;
            } while (!part.EndOfMessage);
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out _)) throw new InvalidDataException();
            if (!root.TryGetProperty("result", out var result)) continue;
            if (result.TryGetProperty("transcription", out var t))
            {
                interim = !t.TryGetProperty("isFinal", out var done) || done.ValueKind != JsonValueKind.True;
                if (t.TryGetProperty("transcript", out var value) && value.GetString()?.Trim() is { Length: > 0 } text)
                {
                    if (!interim) finals.Add(text);
                    else preview?.Invoke(finals.Count == 0 ? text : string.Join(" ", finals) + " " + text);
                }
                else if (!interim) throw new InvalidDataException();
            }
            if (result.TryGetProperty("usage", out var usage) &&
                usage.TryGetProperty("transcribedAudioMs", out var ms) && ms.TryGetInt32(out int count) && count >= 0)
                return (Completed(), count);
        }
    }
}
