using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public class InworldTests
{
    [Theory]
    [InlineData(true, "Покажи левую панель")]
    [InlineData(false, "")]
    public async Task InterimIsNeverAnExecutableTranscript(bool finalized, string expected)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = limit.Token;
        string name = $"AERIS-inworld-{Guid.NewGuid():N}";
        await using var a = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var b = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(a.WaitForConnectionAsync(ct), b.ConnectAsync(ct));
        using var receiver = WebSocket.CreateFromStream(a, true, null, Timeout.InfiniteTimeSpan);
        using var sender = WebSocket.CreateFromStream(b, false, null, Timeout.InfiniteTimeSpan);
        async Task Put(object result) => await sender.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { result }).AsMemory(),
            WebSocketMessageType.Text, true, ct);
        List<string> partials = [];
        var read = Inworld.Receive(receiver, ct, partials.Add);
        await Put(new { transcription = new { transcript = "Покажи", isFinal = true } });
        await Put(new { transcription = new { transcript = "правую панель", isFinal = false } });
        if (finalized) await Put(new { transcription = new { transcript = "левую панель", isFinal = true } });
        await Put(new { usage = new { transcribedAudioMs = 1200 } });
        var result = await read;
        Assert.Equal(["Покажи правую панель"], partials);
        Assert.Equal(expected, result.Text);
        Assert.Equal(1200, result.AudioMs);
    }
}
