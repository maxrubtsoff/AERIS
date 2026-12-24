using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace Aeris;

// Private local helper. Only one request is in flight, with one fixed-size
// numerical reply. Neither a prompt nor text for the planner can come back.
internal sealed class SentenceEncoder : IDisposable
{
    const int Dimensions = 384;
    readonly Process worker;
    readonly byte[] buffer = new byte[Dimensions * sizeof(float)];

    internal SentenceEncoder(string? script = null)
    {
        worker = PythonProcess.Start(script ?? Path.Combine(AppContext.BaseDirectory, "Context", "encode.py"));
        _ = worker.StandardError.BaseStream.CopyToAsync(Stream.Null);
    }

    internal async Task Start()
    {
        var hello = new byte[6];
        await worker.StandardOutput.BaseStream.ReadExactlyAsync(hello);
        if (!hello.AsSpan().SequenceEqual("ready\n"u8)) throw new InvalidDataException();
    }

    internal async Task<float[]> Encode(string text)
    {
        // The helper truncates to its tokenizer limit as well.
        int length = Math.Min(1024, text.Length);
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
        await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(text[..length]));
        await worker.StandardOutput.BaseStream.ReadExactlyAsync(buffer);
        var vector = new float[Dimensions];
        Buffer.BlockCopy(buffer, 0, vector, 0, buffer.Length);
        float squared = 0;
        foreach (float component in vector) squared += component * component;
        if (!(squared is > 0.99f and < 1.01f)) throw new InvalidDataException();
        return vector;
    }

    public void Dispose()
    {
        try { if (!worker.HasExited) worker.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        finally { worker.Dispose(); }
    }
}
