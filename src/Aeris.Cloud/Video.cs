using System.Text.Json;

namespace Aeris.Cloud;

// One accounting unit is one short Live session, including the model's description.
// The frame source is pulled only after the request passes the shared cost check.
public sealed class Video(Func<CancellationToken, Task<byte[]?>> capture, Func<bool> current)
{
    public const int Frames = 12;
    internal void Check(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!current()) throw new VideoChangedException();
    }

    internal async Task Stream(Func<byte[], CancellationToken, Task> send, CancellationToken ct)
    {
        for (int i = 0; i < Frames; i++)
        {
            Check(ct);
            var jpeg = await capture(ct).ConfigureAwait(false);
            if (jpeg == null && i != 0) break;
            if (jpeg is not [0xff, 0xd8, .., 0xff, 0xd9] || jpeg.Length > 4_194_304) throw new InvalidDataException("Нет кадра JPEG.");
            var packet = JsonSerializer.SerializeToUtf8Bytes(new
            {
                realtimeInput = new { video = new { mimeType = "image/jpeg", data = jpeg } }
            });
            Check(ct);
            await send(packet, ct).ConfigureAwait(false);
            if (i + 1 < Frames) await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
        }
        Check(ct);
    }
}

public sealed class VideoChangedException : Exception;
