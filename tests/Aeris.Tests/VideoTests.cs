using System.IO.Pipes;
using System.Net.WebSockets;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public class VideoTests
{
    static Query Request(Video source) => new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Live, "Опиши экран", 256) { Video = source };
    static byte[] Frame => [255, 216, 1, 2, 255, 217];

    [Fact]
    public void RestrictedToCompatibleRequests()
    {
        var request = Request(new Video(_ => Task.FromResult<byte[]?>(Frame), () => true));
        request.Validate();
        var profile = new ModelProfile("another-live-id", ModelApi.GeminiLive, "", 3, 12, true);
        var custom = request with { Model = Model.Custom, Profile = profile };
        custom.Validate();
        using var setup = JsonDocument.Parse(ArchivedLive.Setup(custom));
        Assert.Equal("models/another-live-id", setup.RootElement.Child("setup").Field("model"));
        Assert.Throws<ArgumentException>(() => (custom with { Video = null }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Model = Model.Luna }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Image = Frame }).Validate());
        Assert.Throws<ArgumentException>(() => (request with { Structured = true }).Validate());
        Assert.True(Spending.Forecast(request) > Spending.Forecast(request with { Video = null }));
    }

    [Fact]
    public async Task RechecksScopeAfterEachCapture()
    {
        bool valid = true;
        int sent = 0;
        var source = new Video(_ =>
        {
            valid = false;
            return Task.FromResult<byte[]?>(Frame);
        }, () => valid);
        await Assert.ThrowsAsync<VideoChangedException>(() => source.Stream((_, _) =>
        {
            sent++;
            return Task.CompletedTask;
        }, default));
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task LocalWebSocketReceivesVideoAndReturnsObservationAndCost()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = limit.Token;
        string name = $"AERIS-local-{Guid.NewGuid():N}";
        await using var a = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var b = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(a.WaitForConnectionAsync(ct), b.ConnectAsync(ct));
        using var receiver = WebSocket.CreateFromStream(a, true, null, Timeout.InfiniteTimeSpan);
        using var sender = WebSocket.CreateFromStream(b, false, null, Timeout.InfiniteTimeSpan);
        int shots = 0;
        var query = Request(new(_ => Task.FromResult<byte[]?>(++shots <= 2 ? Frame : null), () => true));
        async Task<JsonElement> Get()
        {
            byte[] data = new byte[8192];
            var result = await receiver.ReceiveAsync(data.AsMemory(), ct);
            Assert.True(result.EndOfMessage);
            return JsonSerializer.Deserialize<JsonElement>(data.AsSpan(0, result.Count));
        }
        async Task Put(object o) => await receiver.SendAsync(JsonSerializer.SerializeToUtf8Bytes(o).AsMemory(),
            WebSocketMessageType.Text, true, ct);

        var answer = ArchivedLive.Exchange(sender, query, ct);
        var setup = (await Get()).Child("setup");
        Assert.True(setup.TryGetProperty("outputAudioTranscription", out _));
        Assert.False(setup.TryGetProperty("tools", out _));
        await Put(new { setupComplete = new { } });
        for (int i = 0; i < 2; i++)
        {
            var blob = (await Get()).Child("realtimeInput").Child("video");
            Assert.Equal("image/jpeg", blob.Field("mimeType"));
            Assert.Equal(Frame, blob.Child("data").GetBytesFromBase64());
        }
        Assert.True((await Get()).Child("clientContent").Child("turnComplete").GetBoolean());
        await Put(new { serverContent = new { outputTranscription = new { text = "Открыт " } } });
        await Put(new { serverContent = new { outputTranscription = new { text = "список" }, turnComplete = true },
            usageMetadata = new { promptTokenCount = 520, responseTokenCount = 30, totalTokenCount = 550,
                promptTokensDetails = new[] { new { modality = "VIDEO", tokenCount = 512 } } } });
        Assert.Equal(new Reply("Открыт список", new Usage(520, 30, ImageInput: 512, AudioOutput: 30)), await answer);
    }
}
