using System.Text.Json;
using Aeris.Cloud;
using Aeris.Core;

namespace Aeris.Tests;

public class OmniTests
{
    [Theory]
    [InlineData("""{"code":"AccessDenied.Unpurchased","message":"private","request_id":"private"}""")]
    [InlineData("""{"type":"error","error":{"code":"AccessDenied.Unpurchased","message":"private"}}""")]
    public void ApiAccessDeniedDoesNotLeakServerDetails(string json)
    {
        var error = Assert.Throws<OmniAccessException>(() => OmniInput.EventType(JsonElement.Parse(json)));
        Assert.DoesNotContain("private", error.Message);
        Assert.Contains("AccessDenied.Unpurchased", error.Message);
    }

    [Fact]
    public void ApiRequiresAnEventType()
    {
        Assert.Equal("session.created", OmniInput.EventType(JsonElement.Parse("""{"type":"session.created"}""")));
        Assert.Throws<InvalidDataException>(() => OmniInput.EventType(JsonElement.Parse("""{"code":"unknown"}""")));
    }

    [Fact]
    public void SingleManualTextTurnOnly()
    {
        bool authorized = true;
        using var input = new OmniInput(() => authorized);
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Qwen, "Observe", 512) { Omni = input };
        query.Validate();
        Assert.DoesNotContain(Model.Qwen, Models.Planners);
        Assert.Throws<ArgumentException>(() => (query with { Omni = null }).Validate());
        Assert.Throws<ArgumentException>(() => (query with { Model = Model.Luna }).Validate());
        Assert.Throws<ArgumentException>(() => (query with { Structured = true }).Validate());
        using var setup = JsonDocument.Parse(OmniInput.Setup(query));
        var session = setup.RootElement.GetProperty("session");
        Assert.Equal("text", Assert.Single(session.GetProperty("modalities").EnumerateArray()).GetString());
        Assert.Equal(JsonValueKind.Null, session.GetProperty("turn_detection").ValueKind);
        Assert.False(input.Append([255, 216, 255, 217], true));
        Assert.False(input.Append([1]));
        Assert.True(input.Append([1, 0]));
        Assert.True(input.Append([255, 216, 255, 217], true));
        authorized = false;
        Assert.False(input.Append([1, 0]));
        Assert.False(input.Finish());
        Assert.Throws<VideoChangedException>(() => input.Check(default));
    }


    [Fact]
    public void CompletedTextAndFullUsageAreSeparate()
    {
        const string data = """
            {"status":"completed","output":[{"type":"message","role":"assistant",
              "content":[{"type":"text","text":"delegate"}]}],
             "usage":{"input_tokens":1000,"output_tokens":10,"total_tokens":1010,
              "input_tokens_details":{"audio_tokens":100},"output_tokens_details":{"text_tokens":10}}}
            """;
        var reply = OmniInput.Result(JsonElement.Parse(data));
        Assert.Equal("delegate", reply.Text);
        Assert.Equal(.000307m, Model.Qwen.Estimate(reply.Usage!, DateTimeOffset.UnixEpoch));
        Assert.Null(OmniInput.Result(JsonElement.Parse(data.Replace("audio_tokens", "unknown"))).Usage);
        Assert.Throws<InvalidDataException>(() => OmniInput.Result(JsonElement.Parse(data.Replace("completed", "incomplete"))));
    }
}
