using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public sealed class OpenRouterTests
{
    [Fact]
    public void RoutingConstraintsOnlyApplyToThePreset()
    {
        var adapter = new ChatCompletionsAdapter();
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "request", Image: [1, 2], Structured: true)
            { Profile = OpenRouter.Qwen4 };
        query.Validate();
        using var remote = JsonDocument.Parse(adapter.Encode(query));
        var root = remote.RootElement;
        Assert.False(root.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
        var routing = root.GetProperty("provider");
        Assert.False(routing.GetProperty("allow_fallbacks").GetBoolean());
        Assert.Equal(OpenRouter.Qwen4.InputUsd, routing.GetProperty("max_price").GetProperty("prompt").GetDecimal());
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        var local = query with { Profile = OpenRouter.Qwen4 with { Url = "http://localhost:9000/v1/chat/completions" } };
        using var other = JsonDocument.Parse(adapter.Encode(local));
        Assert.False(other.RootElement.TryGetProperty("provider", out _));
        Assert.False(other.RootElement.TryGetProperty("reasoning", out _));
    }

    [Fact]
    public void QwenPlannerConstrainsAccessAndKeepsLocalModelsIndependent()
    {
        var tools = AccessPlan.InitialTools(false);
        var request = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "request", Structured: true)
            { Profile = OpenRouter.Qwen4, ResponseSchema = Plan.ResponseSchema(tools, bounded: true) };
        request.Validate();
        using var remote = JsonDocument.Parse(new ChatCompletionsAdapter().Encode(request));
        var format = remote.RootElement.GetProperty("response_format");
        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        var steps = format.GetProperty("json_schema").GetProperty("schema").GetProperty("properties").GetProperty("steps");
        Assert.Equal(1, steps.GetProperty("maxItems").GetInt32());
        var variants = steps.GetProperty("items").GetProperty("anyOf").EnumerateArray();
        var read = variants.Select(v => v.GetProperty("properties")).Single(p => p.TryGetProperty("launch", out _));
        var modes = read.GetProperty("target").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).ToArray();
        Assert.Contains("act", modes);
        Assert.Contains("view+tools", modes);
        Assert.All(modes, mode => Assert.NotEqual(TaskAccess.None, AccessPlan.Parse(mode)));
        var local = request with { Profile = OpenRouter.Qwen4 with { Url = "http://localhost:9000/v1/chat/completions" } };
        Assert.Throws<ArgumentException>(() => local.Validate());
    }

    [Theory]
    [InlineData(401, false)]
    [InlineData(402, false)]
    [InlineData(403, false)]
    [InlineData(429, false)]
    [InlineData(503, true)]
    public async Task DeniedPlannerReportsOnlyProviderAndStatus(int code, bool temporary)
    {
        var route = new Route<Model>([Model.Custom]);
        var failure = await Assert.ThrowsAsync<OfflineException>(() => route.AskAsync(
            (_, _) => throw new HttpRequestException("private response", null, (System.Net.HttpStatusCode)code),
            null, default));
        Assert.Equal(temporary, failure.Temporary);
        var message = failure.Describe("OpenRouter");
        Assert.Contains("OpenRouter", message);
        Assert.Contains($"HTTP {code}", message);
        Assert.DoesNotContain("private", message);
    }

    [Fact]
    public void AudioAndPlanningShareOneSessionLimit()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Directory.CreateTempSubdirectory("aeris-stt-");
        try
        {
            var book = new Spending(path.FullName);
            var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "request") { Profile = OpenRouter.Qwen4 };
            book.Limits = new(Session: .001m);
            var speech = book.ReserveSpeech(query.Session, query.TaskId);
            Assert.Throws<LimitException>(() => book.Reserve(query));
            book.CompleteSpeech(speech, ChargeStatus.Received, 1000, 3600);
            var plan = book.Reserve(query);
            book.Complete(plan, ChargeStatus.Received, new Usage(100, 100), 200);
            var report = book.Read(Period.Session, query.Session);
            Assert.Equal(2, report.Requests);
            Assert.Equal(.000142m, report.Estimate);
            Assert.Equal(0m, report.Held);
            Assert.Contains(report.Items, i => i.Label == Inworld.Label && i.Estimated == .0001m);
            var cancelled = book.ReserveSpeech(query.Session, Guid.NewGuid());
            book.CompleteSpeech(cancelled, ChargeStatus.Cancelled, 100, null);
            Assert.True(book.Read(Period.Session, query.Session).Held > 0);
        }
        finally { path.Delete(recursive: true); }
    }
}
