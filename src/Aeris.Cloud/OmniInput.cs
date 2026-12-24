using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace Aeris.Cloud;

public sealed class OmniAccessException() : Exception(
    "Alibaba Cloud отклонил доступ к Qwen. Проверьте активацию Model Studio в Сингапуре (AccessDenied.Unpurchased).");

// One manually committed utterance, one response. No previous audio or video
// is replayed to a new request. The producer owns the boundary of the turn.
public sealed class OmniInput(Func<bool> current) : IDisposable
{
    public const int Seconds = 30, FrameLimit = 30, JpegLimit = 190_000;
    const int AudioLimit = Seconds * 16000 * 2;
    readonly Channel<(bool Video, byte[] Bytes)> queue =
        Channel.CreateBounded<(bool, byte[])>(64);
    int audio, frames, connected;
    // Record local WebSocket write completions, never frame content or
    // device identifiers. Local enqueue times do not show transport latency.
    long firstAudio, firstImage;
    int imagesSent;
    public long FirstAudioAt => Interlocked.Read(ref firstAudio);
    public long FirstImageAt => Interlocked.Read(ref firstImage);
    public int ImagesSent => Volatile.Read(ref imagesSent);
    volatile bool disposed;
    // Single producer. On backpressure abandon this turn, never drop a negation.
    public bool Append(ReadOnlySpan<byte> bytes, bool image = false)
    {
        if (disposed || bytes.IsEmpty || !current()) return false;
        if (image)
        {
            if (audio == 0 || frames >= FrameLimit || bytes.Length > JpegLimit ||
                bytes is not [0xff, 0xd8, .., 0xff, 0xd9]) return false;
        }
        else if (bytes.Length % 2 != 0 || bytes.Length > AudioLimit - audio) return false;
        var copy = bytes.ToArray();
        if (!queue.Writer.TryWrite((image, copy)))
        {
            CryptographicOperations.ZeroMemory(copy);
            return false;
        }
        if (image) frames++;
        else audio += bytes.Length;
        return true;
    }

    public bool Finish() => !disposed && audio > 0 && current() && queue.Writer.TryComplete();

    public void Dispose()
    {
        disposed = true;
        queue.Writer.TryComplete();
        while (queue.Reader.TryRead(out var packet)) CryptographicOperations.ZeroMemory(packet.Bytes);
    }

    internal void Check(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (disposed || !current()) throw new VideoChangedException();
    }

    internal static byte[] Setup(Query query) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        type = "session.update",
        session = new
        {
            modalities = new[] { "text" }, instructions = query.Text,
            input_audio_format = "pcm", input_audio_transcription = (object?)null,
            turn_detection = (object?)null, max_tokens = query.MaxOutput
        }
    });

    // The gateway can reject session.update after a successful WebSocket
    // upgrade. Its error has no event type. Never propagate the raw message.
    internal static string EventType(JsonElement item)
    {
        static bool Denied(JsonElement value) => value.ValueKind == JsonValueKind.Object &&
            value.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
            code.ValueEquals("AccessDenied.Unpurchased");

        if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (Denied(item) || item.TryGetProperty("error", out var error) && Denied(error))
            throw new OmniAccessException();
        if (!item.TryGetProperty("type", out var name) || name.ValueKind != JsonValueKind.String ||
            name.GetString() is not { Length: > 0 } type) throw new InvalidDataException();
        return type;
    }

    internal async Task<Reply> Exchange(WebSocket socket, Query query, CancellationToken token)
    {
        if (Interlocked.Exchange(ref connected, 1) != 0) throw new InvalidOperationException();
        async Task Send(byte[] packet)
        {
            try
            {
                Check(token);
                await socket.SendAsync(packet.AsMemory(), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            }
            finally { CryptographicOperations.ZeroMemory(packet); }
        }

        byte[] buffer = new byte[16384];
        async Task<JsonElement> Receive(string expected)
        {
            for (int i = 0; i < 2048; i++)
            {
                Check(token);
                using var message = new MemoryStream();
                while (true)
                {
                    var part = await socket.ReceiveAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (part.MessageType != WebSocketMessageType.Text || message.Length + part.Count > 512_000)
                        throw new InvalidDataException();
                    message.Write(buffer.AsSpan(0, part.Count));
                    if (part.EndOfMessage) break;
                }
                var item = JsonElement.Parse(message.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false });
                var type = EventType(item);
                if (type == expected) return item;
                if (type is "error" or "response.done" or "response.audio.delta") throw new InvalidDataException();
            }
            throw new InvalidDataException();
        }

        await Receive("session.created").ConfigureAwait(false);
        await Send(Setup(query)).ConfigureAwait(false);
        var settings = (await Receive("session.updated").ConfigureAwait(false)).GetProperty("session");
        if (settings.GetProperty("modalities").EnumerateArray().Select(x => x.GetString()).ToArray() is not ["text"] ||
            settings.TryGetProperty("turn_detection", out var vad) && vad.ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("Сервер не подтвердил режим ввода.");

        await foreach (var (image, bytes) in queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            try
            {
                if (image)
                {
                    await Send(JsonSerializer.SerializeToUtf8Bytes(new { type = "input_image_buffer.append", image = bytes })).ConfigureAwait(false);
                    Interlocked.CompareExchange(ref firstImage, Environment.TickCount64, 0);
                    Interlocked.Increment(ref imagesSent);
                }
                else
                    for (int offset = 0; offset < bytes.Length; offset += 6400)
                    {
                        ReadOnlyMemory<byte> chunk = bytes.AsMemory(offset, Math.Min(6400, bytes.Length - offset));
                        await Send(JsonSerializer.SerializeToUtf8Bytes(new { type = "input_audio_buffer.append", audio = chunk })).ConfigureAwait(false);
                        Interlocked.CompareExchange(ref firstAudio, Environment.TickCount64, 0);
                    }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        await Send(JsonSerializer.SerializeToUtf8Bytes(new { type = "input_audio_buffer.commit" })).ConfigureAwait(false);
        await Receive("input_audio_buffer.committed").ConfigureAwait(false);
        await Send(JsonSerializer.SerializeToUtf8Bytes(new { type = "response.create" })).ConfigureAwait(false);
        var done = await Receive("response.done").ConfigureAwait(false);
        Check(token);
        return Result(done.GetProperty("response"));
    }

    internal static Reply Result(JsonElement response)
    {
        if (response.GetProperty("status").GetString() != "completed" ||
            response.GetProperty("output").EnumerateArray().ToArray() is not [var item] ||
            item.GetProperty("type").GetString() != "message" || item.GetProperty("role").GetString() != "assistant" ||
            item.GetProperty("content").EnumerateArray().ToArray() is not [var part] ||
            part.GetProperty("type").GetString() != "text" ||
            part.GetProperty("text").GetString() is not { Length: > 0 and <= 8192 } text)
            throw new InvalidDataException();
        return new(text, Counts(response));
    }

    // Audio carries a different tariff. Without its breakdown keep the full reserve.
    static Usage? Counts(JsonElement response)
    {
        static int Count(JsonElement root, string key) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var item) &&
            item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out int n) ? n : -1;
        if (!response.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object ||
            !usage.TryGetProperty("input_tokens_details", out var input) ||
            !usage.TryGetProperty("output_tokens_details", out var output)) return null;
        var stats = new Usage(Count(usage, "input_tokens"), Count(usage, "output_tokens"),
            AudioInput: Count(input, "audio_tokens"));
        if (!stats.Valid || stats.AudioInput == 0 || Count(usage, "total_tokens") != stats.Input + stats.Output ||
            Count(output, "text_tokens") != stats.Output || Count(output, "audio_tokens") > 0) return null;
        return stats;
    }
}
