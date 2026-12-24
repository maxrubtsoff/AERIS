using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Aeris.Recording;

// Resolve a short interval of each track as WASAPI requests it. Keep gaps silent even after seeking.
internal sealed class ClipAudio : IWaveProvider, IDisposable
{
    readonly ClipReader reader;
    readonly Packet[] sound;
    readonly Lock sync = new();
    readonly Dictionary<long, byte[]> buffered = [];
    long sample;
    int start;
    public WaveFormat WaveFormat => AudioTaps.Format;
    internal bool Microphone { get; set; } = true;
    internal bool SystemAudio { get; set; } = true;

    internal ClipAudio(Clip file)
    {
        reader = new ClipReader(file);
        sound = reader.Timeline.Where(p => p.Track is Track.Microphone or Track.System).ToArray();
    }

    internal void Seek(long ms)
    {
        lock (sync)
        {
            sample = Math.Clamp(ms, 0, reader.Duration) * 16;
            // Each encoded PCM packet is at most one second.
            start = Array.FindIndex(sound, packet => packet.At + 1000 > ms);
            if (start < 0) start = sound.Length;
            buffered.Clear();
        }
    }

    public int Read(Span<byte> buffer)
    {
        lock (sync)
        {
            var output = MemoryMarshal.Cast<byte, short>(buffer);
            output.Clear();
            int count = (int)Math.Clamp(reader.Duration * 16 - sample, 0, output.Length);
            if (count == 0) return 0;
            while (start < sound.Length && sound[start].At * 16 + 16000 <= sample)
                buffered.Remove(sound[start++].Offset);
            for (int i = start; i < sound.Length && sound[i].At * 16 < sample + count; i++)
            {
                var packet = sound[i];
                if (packet.Track == Track.System ? !SystemAudio : !Microphone) continue;
                if (!buffered.TryGetValue(packet.Offset, out var raw)) buffered[packet.Offset] = raw = reader.Read(packet);
                var pcm = MemoryMarshal.Cast<byte, short>(raw);
                long delta = packet.At * 16 - sample;
                int from = (int)Math.Max(0, -delta), to = (int)Math.Max(0, delta);
                int n = Math.Min(pcm.Length - from, count - to);
                for (int k = 0; k < n; k++)
                {
                    int value = output[to + k] + pcm[from + k];
                    output[to + k] = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
                }
            }
            sample += count;
            return count * 2;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            buffered.Clear();
            reader.Dispose();
        }
    }
}
