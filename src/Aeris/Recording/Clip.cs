using System.Security.Cryptography;

namespace Aeris.Recording;

// Interleaved independently decodable frames. Video is a protected view of the desktop.
// Both PCM tracks are mono 16 kHz, signed 16-bit. No external player or plaintext staging file.
internal readonly record struct Packet(Track Track, long At, long Offset, int Size);

internal sealed class ClipWriter : IDisposable
{
    readonly BinaryWriter output;
    readonly Clip clip;
    readonly Lock sync = new();
    long last;
    bool closed;

    internal ClipWriter(Clip file)
    {
        clip = file;
        output = new BinaryWriter(new FileStream(clip.Path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536));
        try { clip.WriteHeader(output); }
        catch { output.Dispose(); throw; }
    }

    internal void Write(Track type, long ms, byte[] payload)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (!clip.Allows(type) || type == Track.End || ms < 0 || payload.Length is 0 or > 16 * 1024 * 1024)
                throw new InvalidDataException("Проверьте дорожку записи.");
            if (type != Track.Video && (payload.Length % 2 != 0 || payload.Length > 32000)) throw new InvalidDataException();
            Append(type, ms, payload);
        }
    }

    void Append(Track type, long ms, byte[] payload)
    {
        var offset = output.BaseStream.Position;
        byte[] data = clip.Encrypted ? ProtectedData.Protect(payload, clip.Entropy(type, ms, offset),
            DataProtectionScope.CurrentUser) : payload;
        output.Write((byte)type);
        output.Write(ms);
        output.Write(data.Length);
        output.Write(data);
        last = Math.Max(last, ms);
    }

    internal Clip Finish(long durationMs)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            try
            {
                Append(Track.End, Math.Max(last, durationMs), [0]);
                output.Flush();
                return clip with { Bytes = output.BaseStream.Length };
            }
            finally { Dispose(); }
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (closed) return;
            closed = true;
            output.Dispose();
        }
    }
}

internal sealed class ClipReader : IDisposable
{
    readonly BinaryReader input;
    readonly Clip clip;
    const int Prefix = sizeof(byte) + sizeof(long) + sizeof(int);
    internal List<Packet> Timeline { get; } = [];
    internal long Duration { get; }

    internal ClipReader(Clip file)
    {
        clip = file;
        input = new(File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read));
        try
        {
            if (Clip.Header(input, file.Path) != file) throw new InvalidDataException();
            var stream = input.BaseStream;
            while (true)
            {
                long offset = stream.Position;
                var type = (Track)input.ReadByte();
                long ms = input.ReadInt64();
                int size = input.ReadInt32();
                if (ms < 0 || ms > TimeSpan.MaxValue.TotalMilliseconds || !file.Allows(type) ||
                    size is <= 0 or > 17 * 1024 * 1024 || size > stream.Length - stream.Position) throw new InvalidDataException();
                var packet = new Packet(type, ms, offset, size);
                if (type == Track.End)
                {
                    if (Read(packet) is not [0] || stream.Position != stream.Length) throw new InvalidDataException();
                    Duration = ms;
                    break;
                }
                Timeline.Add(packet);
                stream.Position += size;
            }
            Timeline.Sort((a, b) => a.At == b.At ? a.Offset.CompareTo(b.Offset) : a.At.CompareTo(b.At));
            if (Timeline.Count > 0 && Timeline[^1].At > Duration) throw new InvalidDataException();
        }
        catch { input.Dispose(); throw; }
    }

    internal byte[] Read(Packet packet)
    {
        input.BaseStream.Position = packet.Offset + Prefix;
        byte[] data = input.ReadBytes(packet.Size);
        if (data.Length != packet.Size) throw new InvalidDataException();
        return clip.Encrypted ? ProtectedData.Unprotect(data, clip.Entropy(packet.Track, packet.At, packet.Offset),
            DataProtectionScope.CurrentUser) : data;
    }

    public void Dispose() => input.Dispose();
}
