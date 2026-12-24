using System.Net;
using System.Text;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.Tests;

public sealed class OpenConfigTests
{
    sealed class MockHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(ct) : "";
            return respond(request, LastBody);
        }
    }

    sealed class FakeAccounting : IAccounting
    {
        public ChargeStatus LastStatus { get; private set; }
        public Usage? LastUsage { get; private set; }
        public Ticket Reserve(Query query) =>
            new(Guid.NewGuid(), query.Model, DateTimeOffset.UtcNow, 0.01m) { Profile = query.Profile };
        public void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds)
        {
            LastStatus = result;
            LastUsage = usage;
        }
    }

    [Fact]
    public async Task AnthropicAdapterEncodesToolsImagesHeadersAndDecodesUsage()
    {
        var handler = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "id": "msg_01ABC",
                  "type": "message",
                  "content": [
                    { "type": "text", "text": "Проверяю окно." },
                    { "type": "tool_use", "id": "toolu_42", "name": "click", "input": { "x": 500, "y": 300 } }
                  ],
                  "usage": {
                    "input_tokens": 120,
                    "cache_read_input_tokens": 80,
                    "cache_creation_input_tokens": 20,
                    "output_tokens": 45
                  }
                }
                """, Encoding.UTF8, "application/json")
        });

        var profile = new ModelProfile("claude-sonnet-4-5", ModelApi.Anthropic,
            "https://api.anthropic.com/v1/messages", 3m, 15m, Vision: true);
        profile.Validate();

        var accounting = new FakeAccounting();
        using var client = new ProviderConnection(accounting, _ => "unused", handler, _ => "sk-ant-test-key");

        using var schemaDoc = JsonDocument.Parse("""{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}}}""");
        var jpegMagic = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var turn = new AgentTurn(
            [
                AgentMessage.User("Открой окно", jpegMagic),
                AgentMessage.Assistant("", [new("toolu_1", "observe", "{}")]),
                AgentMessage.Tool("toolu_1", "Активное окно: тест", jpegMagic)
            ],
            [new AgentToolDef("click", "Нажать", schemaDoc.RootElement.Clone())]);

        var reply = await client.AskAsync(new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 1024)
        {
            Profile = profile,
            Instructions = "Системные правила",
            Agent = turn
        }, CancellationToken.None);

        Assert.NotNull(handler.LastRequest);
        Assert.Equal("sk-ant-test-key", handler.LastRequest!.Headers.GetValues("x-api-key").Single());
        Assert.Equal("2023-06-01", handler.LastRequest.Headers.GetValues("anthropic-version").Single());
        Assert.Contains("\"input_schema\"", handler.LastBody);
        Assert.Contains("\"tool_use\"", handler.LastBody);
        Assert.Contains("\"tool_result\"", handler.LastBody);
        Assert.Contains("\"image/jpeg\"", handler.LastBody);

        Assert.Equal("msg_01ABC", reply.ResponseId);
        Assert.Equal("Проверяю окно.", reply.Text);
        Assert.NotNull(reply.ToolCalls);
        Assert.Single(reply.ToolCalls!);
        Assert.Equal("toolu_42", reply.ToolCalls[0].CallId);
        Assert.Equal("click", reply.ToolCalls[0].Name);
        Assert.NotNull(reply.Usage);
        Assert.Equal(220, reply.Usage!.Input);
        Assert.Equal(80, reply.Usage.Cached);
        Assert.Equal(20, reply.Usage.Written);
        Assert.Equal(45, reply.Usage.Output);
        Assert.Equal(ChargeStatus.Received, accounting.LastStatus);
        Assert.Equal(reply.Usage, accounting.LastUsage);
    }

    [Fact]
    public async Task ProviderCatalogParsesOpenRouterPricingAndVisionAndHandles401()
    {
        Assert.Equal("https://openrouter.ai/api/v1/models",
            ProviderCatalog.ModelsEndpoint(new("https://openrouter.ai/api/v1/chat/completions")).AbsoluteUri);
        Assert.Equal("https://api.openai.com/v1/models",
            ProviderCatalog.ModelsEndpoint(new("https://api.openai.com/v1/responses")).AbsoluteUri);
        Assert.Equal("https://api.anthropic.com/v1/models",
            ProviderCatalog.ModelsEndpoint(new("https://api.anthropic.com/v1/messages")).AbsoluteUri);

        var okHandler = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "data": [
                    {
                      "id": "anthropic/claude-sonnet-4.5",
                      "name": "Claude Sonnet 4.5",
                      "pricing": { "prompt": "0.000003", "completion": "0.000015" },
                      "architecture": { "input_modalities": ["text", "image"] }
                    },
                    {
                      "id": "deepseek/deepseek-chat",
                      "name": "DeepSeek Chat",
                      "pricing": { "prompt": "0.00000027", "completion": "0.0000011" },
                      "architecture": { "input_modalities": ["text"] }
                    }
                  ]
                }
                """, Encoding.UTF8, "application/json")
        });

        var res = await ProviderCatalog.FetchModelsAsync(
            new("https://openrouter.ai/api/v1/chat/completions"),
            ModelApi.ChatCompletions, "sk-or-test", okHandler, CancellationToken.None);

        Assert.True(res.Ok);
        Assert.Equal(2, res.Models.Count);
        var claude = res.Models.Single(m => m.Id == "anthropic/claude-sonnet-4.5");
        Assert.True(claude.Vision);
        Assert.Equal(3.0m, claude.InputUsd);
        Assert.Equal(15.0m, claude.OutputUsd);
        var ds = res.Models.Single(m => m.Id == "deepseek/deepseek-chat");
        Assert.False(ds.Vision);
        Assert.Equal(0.27m, ds.InputUsd);
        Assert.Equal(1.10m, ds.OutputUsd);

        var authFail = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var bad = await ProviderCatalog.FetchModelsAsync(
            new("https://api.anthropic.com/v1/messages"),
            ModelApi.Anthropic, "bad-key", authFail, CancellationToken.None);
        Assert.False(bad.Ok);
        Assert.Contains("401", bad.Message);
        Assert.Equal("bad-key", authFail.LastRequest!.Headers.GetValues("x-api-key").Single());
    }

    [Fact]
    public async Task OpenAiTranscriberWrapsWavAndSendsMultipartRequest()
    {
        var wav = OpenAiTranscriber.BuildWav16kMono(new byte[3200]);
        Assert.Equal(3244, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));

        var handler = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"text":"  открой калькулятор  "}""", Encoding.UTF8, "application/json")
        });
        var stt = new OpenAiTranscriber(
            new("https://api.openai.com/v1/audio/transcriptions"),
            "gpt-4o-mini-transcribe", "ru",
            () => "sk-stt-test", () => handler);

        static async IAsyncEnumerable<byte[]> AudioChunks()
        {
            yield return new byte[1600];
            await Task.Yield();
            yield return new byte[1600];
        }

        var text = await stt.Recognize(Guid.NewGuid(), Guid.NewGuid(), AudioChunks(), CancellationToken.None);
        Assert.Equal("открой калькулятор", text);
        Assert.Equal("Bearer", handler.LastRequest!.Headers.Authorization!.Scheme);
        Assert.Equal("sk-stt-test", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.Contains("gpt-4o-mini-transcribe", handler.LastBody);

        // SpeechConfig validation
        new SpeechConfig(SpeechProvider.Local).Validate();
        new SpeechConfig(SpeechProvider.OpenAiCompatible, "http://127.0.0.1:8000/v1/audio/transcriptions", "whisper-large-v3").Validate();
        Assert.Throws<FormatException>(() => new SpeechConfig(SpeechProvider.OpenAiCompatible, "http://example.com/stt", "whisper-1").Validate());
        Assert.Throws<FormatException>(() => new SpeechConfig(SpeechProvider.OpenAiCompatible, "https://api.openai.com/v1/audio/transcriptions", "").Validate());
    }

    [Fact]
    public void ModelProfileValidatesServiceTierAndLocalZeroPricing()
    {
        new ModelProfile("qwen2.5:14b", ModelApi.ChatCompletions, "http://127.0.0.1:11434/v1/chat/completions", 0m, 0m).Validate();
        new ModelProfile("gpt-5.4-mini", ModelApi.Responses, "https://api.openai.com/v1/responses", 0.25m, 2.0m, true, false, "fast").Validate();
        Assert.Throws<FormatException>(() =>
            new ModelProfile("gpt-5.4-mini", ModelApi.Responses, "https://api.openai.com/v1/responses", 0.25m, 2.0m, true, false, "invalid_tier").Validate());
    }

    [Fact]
    public void SpotEyesVisionQueryWithInstructionsValidatesCleanly()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10 };
        var turn = new AgentTurn([AgentMessage.User("Что на экране?", jpeg)], [], WebSearch: false, ReasoningEffort: "none", Stateful: false);
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Terra, "", 900)
        {
            Instructions = "Ты модуль визуального анализа.",
            Agent = turn
        };
        query.Validate();
    }

    [Fact]
    public async Task ChatGptOAuthPkceUrlExchangeRefreshAndSseResponsesWorkEndToEnd()
    {
        var (verifier, challenge) = ChatGptOAuth.CreatePkce();
        Assert.True(verifier.Length >= 40 && challenge.Length >= 40);
        Assert.DoesNotContain("+", challenge);
        Assert.DoesNotContain("/", challenge);
        Assert.DoesNotContain("=", challenge);

        var url = ChatGptOAuth.BuildAuthorizeUrl(
            ChatGptOAuth.DynamicClientId, "f81d4fae-7dec-11d0-a765-00a0c91e6bf6", "http://127.0.0.1:45678/auth/callback",
            "st-1", "nc-1", challenge);
        Assert.StartsWith("https://auth.openai.com/api/accounts/authorize?", url);
        Assert.Contains("client_id=dynamic_agent_client", url);
        Assert.Contains("127.0.0.1%3A45678", url);
        Assert.Contains("chatgpt.tokens.use.direct", url);
        Assert.Contains("offline_access", url);
        Assert.Contains("code_challenge_method=S256", url);
        Assert.Contains("ext_agent_host_id=urn%3Auuid%3Af81d4fae-7dec-11d0-a765-00a0c91e6bf6", url);
        Assert.Contains("agent_name_hint=AERIS", url);

        // Issued client_id must preserve urn:uuid: host_id and omit agent_name_hint on re-auth
        var reauthUrl = ChatGptOAuth.BuildAuthorizeUrl(
            "oaiapp_issued_99", "urn:uuid:f81d4fae-7dec-11d0-a765-00a0c91e6bf6", "http://127.0.0.1:45678/auth/callback",
            "st-2", "nc-2", challenge);
        Assert.Contains("client_id=oaiapp_issued_99", reauthUrl);
        Assert.Contains("ext_agent_host_id=urn%3Auuid%3Af81d4fae-7dec-11d0-a765-00a0c91e6bf6", reauthUrl);
        Assert.DoesNotContain("agent_name_hint", reauthUrl);

        // Mock JWT id_token payload: {"email":"max@example.com","name":"Maxim"}
        var jwtPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"email":"max@example.com","name":"Maxim"}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var fakeIdToken = $"eyJhbGciOiJSUzI1NiJ9.{jwtPayload}.sig";

        var exchangeHandler = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
                {
                  "access_token": "oauth-acc-1",
                  "refresh_token": "oauth-ref-1",
                  "client_id": "oaiapp_issued_99",
                  "expires_in": 3600,
                  "id_token": "{{fakeIdToken}}"
                }
                """, Encoding.UTF8, "application/json")
        });

        var session = await ChatGptOAuth.ExchangeCodeAsync(
            "auth-code-77", verifier, "http://127.0.0.1:45678/auth/callback",
            ChatGptOAuth.DynamicClientId, "host-123", exchangeHandler, CancellationToken.None);
        Assert.Equal("oaiapp_issued_99", session.ClientId);
        Assert.Equal("oauth-acc-1", session.AccessToken);
        Assert.Equal("oauth-ref-1", session.RefreshToken);
        Assert.Equal("max@example.com", session.Email);
        Assert.Equal("Maxim", session.Name);
        Assert.Contains("grant_type=authorization_code", exchangeHandler.LastBody);
        Assert.Contains("resource=https%3A%2F%2Fapi.openai.com%2Fv1", exchangeHandler.LastBody);

        var refreshHandler = new MockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"access_token":"oauth-acc-2","refresh_token":"oauth-ref-2","expires_in":3600}
                """, Encoding.UTF8, "application/json")
        });
        var refreshed = await ChatGptOAuth.RefreshSessionAsync(session, refreshHandler, CancellationToken.None);
        Assert.Equal("oauth-acc-2", refreshed.AccessToken);
        Assert.Equal("oauth-ref-2", refreshed.RefreshToken);
        Assert.Equal("max@example.com", refreshed.Email);
        Assert.Contains("grant_type=refresh_token", refreshHandler.LastBody);
        Assert.Contains("client_id=oaiapp_issued_99", refreshHandler.LastBody);
        Assert.Contains("resource=https%3A%2F%2Fapi.openai.com%2Fv1", refreshHandler.LastBody);

        // Verify UseChatGptOAuth profile validates with $0/$0, forces store=false & stream=true, and decodes SSE tool_calls
        var profile = new ModelProfile("gpt-5.4-mini", ModelApi.Responses, ChatGptOAuth.InferenceUrl,
            0m, 0m, Vision: true, JsonMode: false, ServiceTier: null, UseChatGptOAuth: true);
        profile.Validate();

        var sseBody =
            "event: response.created\n" +
            "data: {\"type\":\"response.created\",\"response\":{\"id\":\"resp_oauth_1\"}}\n\n" +
            "event: response.output_text.delta\n" +
            "data: {\"type\":\"response.output_text.delta\",\"delta\":\"Готово \"}\n\n" +
            "event: response.output_item.done\n" +
            "data: {\"type\":\"response.output_item.done\",\"item\":{\"type\":\"function_call\",\"call_id\":\"call_9\",\"name\":\"launch_app\",\"arguments\":\"{\\\"query\\\":\\\"chrome\\\"}\"}}\n\n" +
            "event: response.completed\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"id\":\"resp_oauth_1\",\"status\":\"completed\",\"output\":[],\"usage\":{\"input_tokens\":50,\"output_tokens\":20,\"total_tokens\":70}}}\n\n" +
            "data: [DONE]\n\n";

        // Verify SSE works even when a direct ChatGPT/Codex gateway returns text/plain or omits text/event-stream
        var sseHandler = new MockHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(sseBody, Encoding.UTF8, "text/plain")
            };
            return resp;
        });

        var accounting = new FakeAccounting();
        using var client = new ProviderConnection(accounting, _ => "unused", sseHandler,
            _ => throw new InvalidOperationException("should not read custom key"),
            _ => Task.FromResult("oauth-acc-2"));

        var turn = new AgentTurn([AgentMessage.User("Открой Chrome")], [], ReasoningEffort: "low", Stateful: true, PreviousResponseId: "resp_prev");
        var reply = await client.AskAsync(new Query(Guid.NewGuid(), Guid.NewGuid(), Model.Custom, "", 1024)
        {
            Profile = profile,
            Instructions = "Ты AERIS",
            Agent = turn
        }, CancellationToken.None);

        Assert.Equal("Bearer", sseHandler.LastRequest!.Headers.Authorization!.Scheme);
        Assert.Equal("oauth-acc-2", sseHandler.LastRequest.Headers.Authorization.Parameter);
        Assert.Contains("\"store\":false", sseHandler.LastBody);
        Assert.Contains("\"stream\":true", sseHandler.LastBody);
        Assert.Contains("\"reasoning\":{\"effort\":\"low\"}", sseHandler.LastBody);
        Assert.DoesNotContain("max_output_tokens", sseHandler.LastBody);
        Assert.DoesNotContain("previous_response_id", sseHandler.LastBody);

        Assert.Equal("Готово", reply.Text);
        Assert.NotNull(reply.ToolCalls);
        Assert.Single(reply.ToolCalls!);
        Assert.Equal("launch_app", reply.ToolCalls[0].Name);
        Assert.Equal(70, reply.Usage!.Input + reply.Usage.Output);

        // Verify ChatGPT Plan /v1/models catalog format (models[].slug + visibility=="list")
        var planCatalog = """
            {
              "models": [
                { "slug": "gpt-6-luna", "display_name": "GPT-6 Luna", "visibility": "list" },
                { "slug": "gpt-6.1-terra", "display_name": "GPT-6.1 Terra", "visibility": "list" },
                { "slug": "internal-hidden-model", "display_name": "Hidden", "visibility": "hide" }
              ]
            }
            """;
        var parsedPlan = ProviderCatalog.ParseModelsPayload(planCatalog);
        Assert.Equal(2, parsedPlan.Count);
        Assert.Equal("gpt-6-luna", parsedPlan[0].Id);
        Assert.Equal("gpt-6.1-terra", parsedPlan[1].Id);
    }
}
