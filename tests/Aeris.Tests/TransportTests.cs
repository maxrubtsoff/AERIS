using System.Net;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public class TransportTests
{
    sealed class Book : IAccounting
    {
        public int Count;
        public ChargeStatus Status;
        public Ticket Reserve(Query q)
        {
            Count++;
            Status = ChargeStatus.Reserved;
            return new Ticket(Guid.NewGuid(), q.Model, DateTimeOffset.UtcNow, .10m);
        }

        public void Complete(Ticket t, ChargeStatus result, Usage? usage, long ms) => Status = result;
    }

    sealed class Receiver(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            return send(request);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResponsesDeltasPrecedeReceiptAndNeverReplay(bool completed)
    {
        var book = new Book();
        var chunks = new List<string>();
        var handler = new Receiver(async request =>
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri!.AbsoluteUri);
            const string data = """
                event: response.created
                data: {"type":"response.created","response":{"id":"a"}}

                data: {"type":"response.output_text.delta","delta":"привет"}

                """;
            const string receipt = """
                data: {"type":"response.completed","response":{"id":"a","status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"привет"}]}],"usage":{"input_tokens":10,"output_tokens":2,"total_tokens":12}}}
                """;
            return new(HttpStatusCode.OK) { Content = new StringContent(data + "\n" +
                (completed ? receipt + "\n\n" : ""), System.Text.Encoding.UTF8, "text/event-stream") };
        });
        using var provider = new ProviderConnection(book, _ => "token", handler);
        var q = TestQuery(Model.Terra) with
        {
            TextDelta = chunk => { Assert.Equal(ChargeStatus.Reserved, book.Status); chunks.Add(chunk); }
        };
        if (completed) Assert.Equal("привет", (await provider.AskAsync(q, default)).Text);
        else await Assert.ThrowsAsync<InvalidDataException>(() => provider.AskAsync(q, default));
        Assert.Equal(completed ? ChargeStatus.Received : ChargeStatus.Failed, book.Status);
        Assert.Equal("привет", Assert.Single(chunks));
        Assert.Equal(1, handler.Count);
    }

    [Fact]
    public async Task ChatReceivesUsageAfterLastChoice()
    {
        var book = new Book();
        var chunks = new List<string>();
        var handler = new Receiver(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                data: {"id":"r","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{"content":"часть"}}]}
                data: {"id":"r","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}
                data: {"id":"r","model":"qwen/qwen4-35b-a3b","choices":[],"usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}
                data: [DONE]

                """, System.Text.Encoding.UTF8, "text/event-stream")
        }));
        using var provider = new ProviderConnection(book, _ => "", handler, _ => "token");
        var q = TestQuery(Model.Custom) with { Profile = OpenRouter.Qwen4, TextDelta = chunks.Add };
        Assert.Equal("часть", (await provider.AskAsync(q, default)).Text);
        Assert.Equal("часть", Assert.Single(chunks));
        Assert.Equal(ChargeStatus.Received, book.Status);
    }

    [Fact]
    public async Task ChatAcceptsTrailingEmptyChoiceUsageChunkAndEmptyFinishReason()
    {
        var book = new Book();
        var chunks = new List<string>();
        var handler = new Receiver(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                data: {"id":"r2","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{"content":"при"},"finish_reason":""}]}
                data: {"id":"r2","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{"content":"вет"},"finish_reason":"stop"}]}
                data: {"id":"r2","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{},"finish_reason":null}],"usage":{"prompt_tokens":4,"completion_tokens":3,"total_tokens":7}}
                data: [DONE]

                """, System.Text.Encoding.UTF8, "text/event-stream")
        }));
        using var provider = new ProviderConnection(book, _ => "", handler, _ => "token");
        var q = TestQuery(Model.Custom) with { Profile = OpenRouter.Qwen4, TextDelta = chunks.Add };
        Assert.Equal("привет", (await provider.AskAsync(q, default)).Text);
        Assert.Equal(["при", "вет"], chunks);
        Assert.Equal(ChargeStatus.Received, book.Status);
    }

    [Fact]
    public async Task ChatRejectsNonEmptyContentAfterFinishReason()
    {
        var book = new Book();
        var handler = new Receiver(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                data: {"id":"r3","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{"content":"раз"},"finish_reason":"stop"}]}
                data: {"id":"r3","model":"qwen/qwen4-35b-a3b","choices":[{"index":0,"delta":{"content":"два"},"finish_reason":null}]}
                data: [DONE]

                """, System.Text.Encoding.UTF8, "text/event-stream")
        }));
        using var provider = new ProviderConnection(book, _ => "", handler, _ => "token");
        var q = TestQuery(Model.Custom) with { Profile = OpenRouter.Qwen4, TextDelta = _ => { } };
        await Assert.ThrowsAsync<InvalidDataException>(() => provider.AskAsync(q, default));
        Assert.Equal(ChargeStatus.Failed, book.Status);
    }

    [Fact]
    public async Task WarmUsesNoCredentialOrMeteredRequest()
    {
        var book = new Book();
        var handler = new Receiver(request =>
        {
            Assert.Equal(HttpMethod.Head, request.Method);
            Assert.Equal("https://api.openai.com/", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var provider = new ProviderConnection(book, _ => throw new InvalidOperationException(), handler);
        await provider.Warm(Model.Terra, default);
        await provider.Warm(Model.Custom, default);
        Assert.Equal(1, handler.Count);
        Assert.Equal(0, book.Count);
    }

    static Query TestQuery(Model model) => new(Guid.NewGuid(), Guid.NewGuid(), model, "2+2? Reply 4.", 32);

    [Theory]
    [InlineData(Model.Luna)]
    [InlineData(Model.Nano)]
    public void SchemaUsesTheProviderEnvelopeAndCountsTowardsTheLimit(Model model)
    {
        var query = TestQuery(model) with { Structured = true };
        var shape = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            properties = new { value = new { type = "string" } },
            required = new[] { "value" },
            additionalProperties = false
        });
        var constrained = query with { ResponseSchema = shape };
        constrained.Validate();
        Assert.True(Spending.Forecast(constrained) > Spending.Forecast(query));

        JsonElement Format(JsonDocument doc) => model == Model.Luna
            ? doc.RootElement.GetProperty("text").GetProperty("format") : doc.RootElement.GetProperty("response_format");
        using var plain = JsonDocument.Parse(((JsonAdapter)Adapters.For(query)).Encode(query));
        using var result = JsonDocument.Parse(((JsonAdapter)Adapters.For(constrained)).Encode(constrained));
        Assert.Equal("json_object", Format(plain).Field("type"));
        var format = Format(result);
        Assert.Equal("json_schema", format.Field("type"));
        var definition = model == Model.Luna ? format : format.GetProperty("json_schema");
        Assert.Equal("aeris_plan", definition.Field("name"));
        Assert.True(definition.GetProperty("strict").GetBoolean());
        Assert.True(JsonElement.DeepEquals(shape, definition.GetProperty("schema")));
        Assert.False(result.RootElement.TryGetProperty("tools", out _));
    }

    [Theory]
    [InlineData(ModelApi.ChatCompletions)]
    [InlineData(ModelApi.Responses)]
    public async Task CustomModelKeepsItsOwnEndpointKeyAndDialect(ModelApi api)
    {
        var profile = new ModelProfile("vendor/model:version", api, "https://example.org/v1/infer", 1, 2, true);
        var receiver = new Receiver(async request =>
        {
            Assert.Equal(profile.Endpoint, request.RequestUri);
            Assert.Equal("profile-only", request.Headers.Authorization?.Parameter);
            using var json = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync());
            var root = json.RootElement;
            Assert.Equal(profile.Id, root.Field("model"));
            Assert.False(root.TryGetProperty("reasoning", out _));
            Assert.False(root.TryGetProperty("response_format", out _));
            bool responses = api == ModelApi.Responses;
            var image = root.GetProperty(responses ? "input" : "messages")[0].GetProperty("content")[1];
            Assert.StartsWith("data:image/png;", responses ? image.Field("image_url") : image.Child("image_url").Field("url"));
            return new HttpResponseMessage { Content = new StringContent(responses
                ? """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}"""
                : """{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}]}""") };
        });
        using var provider = new ProviderConnection(new Book(), _ => throw new InvalidOperationException(),
            receiver, p => p == profile ? "profile-only" : throw new InvalidOperationException());
        var query = TestQuery(Model.Custom) with { Profile = profile, Image = [1], Structured = true };
        Assert.Equal("ok", (await provider.AskAsync(query, default)).Text);
        Assert.Throws<ArgumentException>(() => (query with { Profile = profile with { Vision = false } }).Validate());
        Assert.Throws<ArgumentException>(() => (query with { Model = Model.Luna }).Validate());
        Assert.Throws<ArgumentException>(() => (query with { Profile = null }).Validate());
    }

    [Fact]
    public void LocalProfileSupportsPlainTextWithoutCloudRates()
    {
        var profile = new ModelProfile("model:7b", ModelApi.ChatCompletions, "http://127.0.0.1:8000/v1/chat/completions", 0, 0);
        var query = TestQuery(Model.Custom) with { Profile = profile };
        query.Validate();
        using var json = JsonDocument.Parse(((JsonAdapter)Adapters.For(query)).Encode(query));
        Assert.Equal(query.Text, json.RootElement.GetProperty("messages")[0].Field("content"));
        Assert.Equal(0m, Spending.Forecast(query));
        foreach (var url in new[] { "https://example.org", "http://example.org", "https://a:b@example.org", "https://example.org/?key=x" })
            Assert.Throws<FormatException>(() => (profile with { Url = url }).Validate());
    }

    [Fact]
    public async Task RetiredProviderCannotReadCredentialsReserveOrSend()
    {
        var book = new Book();
        using var rest = new Receiver(_ => throw new InvalidOperationException());
        using var client = new ProviderConnection(book, _ => throw new InvalidOperationException(), rest);
        using var input = new OmniInput(() => true);
        var query = TestQuery(Model.Qwen) with { Omni = input };
        await Assert.ThrowsAsync<NotSupportedException>(() => client.AskAsync(query, default));
        Assert.False(await ProviderConnection.Reachable(Model.Qwen, default));
        await Assert.ThrowsAsync<NotSupportedException>(() => client.AskAsync(TestQuery(Model.Live), default));
        Assert.False(await ProviderConnection.Reachable(Model.Live, default));
        Assert.Throws<NotSupportedException>(() => Adapters.For(TestQuery(Model.Live)));
        foreach (var profile in new[]
        {
            new ModelProfile("legacy", ModelApi.GeminiLive, "", 1, 1, true),
            new ModelProfile("models/gemini-live-1", ModelApi.Responses, "https://example.org/v1/responses", 1, 1)
        })
        {
            var retired = TestQuery(Model.Custom) with { Profile = profile };
            await Assert.ThrowsAsync<NotSupportedException>(() => client.AskAsync(retired, default));
            Assert.False(await ProviderConnection.Reachable(Model.Custom, default, profile));
            Assert.Throws<NotSupportedException>(() => Adapters.For(retired));
        }
        Assert.Equal(0, book.Count);
        Assert.Equal(0, rest.Count);
        Assert.Equal("qwen3.8-omni-flash-realtime", Model.Qwen.Id());
    }

    [Fact]
    public async Task InvalidResponseSchemaIsRejectedBeforeReservation()
    {
        var book = new Book();
        var client = new MeteredClient(book, (_, _) => throw new InvalidOperationException());
        var query = TestQuery(Model.Luna) with
        {
            Structured = true, ResponseSchema = JsonSerializer.SerializeToElement(new { type = "object" })
        };
        foreach (var invalid in new[]
        {
            query with { Structured = false },
            query with { Model = Model.Live },
            query with { Model = Model.Flash },
            query with { ResponseSchema = JsonSerializer.SerializeToElement(4) },
            query with { ResponseSchema = JsonSerializer.SerializeToElement(new { text = new string('a', 16_384) }) }
        })
            await Assert.ThrowsAsync<ArgumentException>(() => client.AskAsync(invalid, default));
        Assert.Equal(0, book.Count);
    }

    [Theory]
    [InlineData(Model.Luna)]
    [InlineData(Model.Flash)]
    [InlineData(Model.Nano)]
    public async Task PostIsBoundedAndNeverReplayed(Model model)
    {
        var book = new Book();
        var receiver = new Receiver(async request =>
        {
            Assert.Equal(ChargeStatus.Reserved, book.Status);
            Assert.Equal(1, book.Count);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Equal("", request.RequestUri.Query);
            using var buffer = new MemoryStream();
            await request.Content!.CopyToAsync(buffer);
            await Assert.ThrowsAsync<InvalidOperationException>(() => request.Content.CopyToAsync(buffer));
            using var json = JsonDocument.Parse(buffer.ToArray());
            var root = json.RootElement;
            Assert.Equal(model.Id(), root.Field("model"));
            Assert.Equal(32, root.GetProperty(model == Model.Luna ? "max_output_tokens" : "max_tokens").GetInt32());
            Assert.False(root.TryGetProperty("tools", out _));
            if (model == Model.Nano) Assert.Equal("low", root.Field("reasoning_effort"));
            const string responses = """
                {"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"4"}]}],
                "usage":{"input_tokens":8,"input_tokens_details":{"cached_tokens":2},"output_tokens":1,"total_tokens":9}}
                """;
            const string chat = """
                {"choices":[{"finish_reason":"stop","message":{"content":"4"}}],
                "usage":{"prompt_tokens":8,"prompt_cache_hit_tokens":2,"completion_tokens":1,"total_tokens":9}}
                """;
            return new HttpResponseMessage { Content = new StringContent(model == Model.Luna ? responses : chat) };
        });
        using var provider = new ProviderConnection(book, _ => "simulation", receiver);
        var reply = await provider.AskAsync(TestQuery(model), default);
        Assert.Equal("4", reply.Text);
        Assert.Equal(new Usage(8, 1, 2), reply.Usage);
        Assert.Equal(1, receiver.Count);
        Assert.Equal(ChargeStatus.Received, book.Status);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task NoRetryOnError(int status)
    {
        var book = new Book();
        var receiver = new Receiver(_ => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));
        using var provider = new ProviderConnection(book, _ => "simulation", receiver);
        await Assert.ThrowsAsync<HttpRequestException>(() => provider.AskAsync(TestQuery(Model.Luna), default));
        Assert.Equal(1, receiver.Count);
        Assert.Equal(1, book.Count);
        Assert.Equal(ChargeStatus.Failed, book.Status);
    }

    [Fact]
    public void LiveTurnIsSingleTextInputAndAudioIsNotPlayed()
    {
        var q = TestQuery(Model.Live) with { MaxOutput = 64 };
        using var setup = JsonDocument.Parse(ArchivedLive.Setup(q));
        using var turn = JsonDocument.Parse(ArchivedLive.Turn(q));
        var config = setup.RootElement.GetProperty("setup");
        Assert.False(config.TryGetProperty("tools", out _));
        Assert.Equal(64, config.Child("generationConfig").Child("maxOutputTokens").GetInt32());
        var input = turn.RootElement.Child("clientContent");
        Assert.True(input.GetProperty("turnComplete").GetBoolean());
        var message = Assert.Single(input.Child("turns").EnumerateArray());
        var part = Assert.Single(message.Child("parts").EnumerateArray());
        Assert.Equal(q.Text, part.Field("text"));
        Assert.Single(part.EnumerateObject());
        var read = new LiveTurn(false);
        var first = JsonSerializer.SerializeToElement(new
        {
            serverContent = new { modelTurn = new { parts = new[] { new { inlineData = new { data = "AA==" } } } } }
        });
        Assert.Null(read.Read(first));
        var last = JsonSerializer.SerializeToElement(new
        {
            serverContent = new { turnComplete = true },
            usageMetadata = new { promptTokenCount = 8, responseTokenCount = 21, totalTokenCount = 32, thoughtsTokenCount = 3 }
        });
        Assert.Equal(new Reply("[audio]", new Usage(8, 24, AudioOutput: 21)), read.Read(last));
    }

    [Fact]
    public void PartialStepsAreNeverUsed()
    {
        using var doc = JsonDocument.Parse("""
            {"status":"incomplete","output":[{"type":"message","content":[{"type":"output_text","text":"go"}]}],
            "usage":{"input_tokens":10,"output_tokens":2,"total_tokens":15}}
            """);
        Assert.Equal(new Reply("", null), new ResponsesAdapter().Decode(doc.RootElement));
        using var other = JsonDocument.Parse("""
            {"choices":[{"finish_reason":"length","message":{"content":"go"}}]}
            """);
        Assert.Equal(new Reply("", null), new ChatCompletionsAdapter().Decode(other.RootElement));
    }
}
