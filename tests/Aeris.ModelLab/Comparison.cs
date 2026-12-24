using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Aeris.Cloud;

namespace Aeris.ModelLab;

// Test-only routes. The production client has one fixed OpenRouter schema route.
// All candidates including the control use this same wire format and spending ledger.
sealed record Candidate(string Name, string Id, string Route, decimal Input, decimal Output, decimal Image = 0)
{
    internal static readonly Candidate[] List =
    [
        new("base", "qwen/qwen4-35b-a3b", "coreweave/bf16", .06m, .36m),
        new("max", "qwen/qwen4-max", "alibaba", 1.425m, 4.275m),
        new("luna", "openai/gpt-6-luna", "openai", .10m, .50m),
        new("haiku", "anthropic/claude-haiku-5.5", "anthropic", .10m, .50m),
        new("terra", "openai/gpt-6.1-terra", "openai", 1m, 5m),
        new("deep", "deepseek/deepseek-v4.1-flash-1214", "coreweave/fp8", .15m, .60m),
        new("flash", "google/gemini-3.8-flash", "google-ai-studio", .75m, 3.75m, .75m)
    ];

    // Reserve cache writes at their ceiling for routes that bill them.
    internal ModelProfile Profile => OpenRouter.Qwen4 with
    {
        Id = this.Id, InputUsd = Name is "luna" or "max" or "haiku" or "terra" ? Input * 1.25m : Input, OutputUsd = Output
    };
}

sealed partial class Comparison(Candidate model, Spending book, IWebProxy? proxy, string folder) : IModelClient, IDisposable
{
    static readonly Uri Endpoint = OpenRouter.Qwen4.Endpoint;
    readonly HttpClient http = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = proxy != null, Proxy = proxy,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 2097152 };
    internal decimal Reported { get; private set; }
    readonly Lock receiptLock = new();
    internal int Receipts { get; private set; }

    internal static byte[] Encode(Query q, Candidate c)
    {
        q.Validate();
        if (q.ResponseSchema == null || q.Instructions == null || q.MaxOutput != 320)
            throw new InvalidDataException();
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            model = c.Id, max_tokens = q.MaxOutput,
            messages = new object[] {
                new { role = "system", content = q.Instructions },
                new { role = "user", content = q.Image == null ? (object)q.Text : new object[] {
                    new { type = "text", text = q.Text },
                    new { type = "image_url", image_url = new { url = "data:image/png;base64," + Convert.ToBase64String(q.Image) } }
                }}
            },
            response_format = new { type = "json_schema", json_schema = new { name = "aeris_plan", strict = true, schema = q.ResponseSchema } },
            reasoning = c.Name == "flash" ? (object)new { effort = "minimal" } : new { enabled = false },
            provider = new {
                only = new[] { c.Route }, allow_fallbacks = false,
                max_price = new { prompt = c.Input, completion = c.Output, image = c.Image, request = 0 }
            }
        });
    }

    sealed class SinglePost(byte[] body) : HttpContent
    {
        int sent;
        protected override bool TryComputeLength(out long length) { length = body.Length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token) =>
            Interlocked.Exchange(ref sent, 1) == 0 ? stream.WriteAsync(body, 0, body.Length, token)
                : throw new InvalidOperationException("repeated POST");
    }

    public Task<Reply> AskAsync(Query query, CancellationToken token) => Send(query, token, null);

    internal async Task<Reply> Send(Query query, CancellationToken token, StreamReply? stream)
    {
        byte[] body = Encode(query, model);
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new SinglePost(stream == null ? body : StreamBody(body))
        };
        request.Content.Headers.ContentType = new("application/json");
        byte[] key = ProtectedData.Unprotect(File.ReadAllBytes(Credentials.CustomPath(Endpoint)), null, DataProtectionScope.CurrentUser);
        try { request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Encoding.ASCII.GetString(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }

        // Include schema bytes in the preflight estimate for every custom profile.
        // This accounting copy never goes on the wire.
        var charge = query with { Profile = model.Profile, ResponseSchema = null,
            Text = query.Text + query.ResponseSchema!.Value.GetRawText() };
        token.ThrowIfCancellationRequested();
        var ticket = book.Reserve(charge);
        Usage? usage = null;
        var timer = Stopwatch.StartNew();
        try
        {
            using var response = await http.SendAsync(request, stream == null
                ? HttpCompletionOption.ResponseContentRead : HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
            {
                string error = await response.Content.ReadAsStringAsync(token);
                foreach (string field in new[] { "reasoning", "temperature", "response_format", "max_price", "max_tokens", "region" })
                    if (error.Contains(field, StringComparison.OrdinalIgnoreCase)) Console.WriteLine($"error mentions {field}");
                response.EnsureSuccessStatusCode();
            }
            using var json = stream == null ? JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token)) : null;
            var root = json?.RootElement ?? await stream!.Read(await response.Content.ReadAsStreamAsync(token), model.Id, timer, token);
            var u = root.GetProperty("usage");
            var tokens = new Usage(u.GetProperty("prompt_tokens").GetInt32(), u.GetProperty("completion_tokens").GetInt32());
            decimal cost = u.GetProperty("cost").GetDecimal();
            string provider = root.GetProperty("provider").GetString()!;
            decimal estimate = (model.Profile.InputUsd * tokens.Input + model.Output * tokens.Output) / 1_000_000m;
            if (!tokens.Valid || cost > estimate || tokens.Input + tokens.Output != u.GetProperty("total_tokens").GetInt32() ||
                cost < 0 || cost > ticket.Reserve || root.GetProperty("model").GetString() != model.Id)
                throw new InvalidDataException("unexpected receipt");
            usage = tokens;
            var choice = root.GetProperty("choices")[0];
            string? finish = choice.GetProperty("finish_reason").GetString();
            var receipt = new { provider, model = model.Id, tokens.Input, tokens.Output, cost, finish, ms = timer.ElapsedMilliseconds, firstMs = stream?.FirstMs, readyMs = stream?.ReadyMs };
            lock (receiptLock)
            {
                File.AppendAllText(Path.Combine(folder, "receipts.jsonl"), JsonSerializer.Serialize(receipt) + "\n");
                Receipts++;
                Reported += cost;
            }
            if (stream != null)
            {
                if (stream.Error != null) throw new InvalidDataException("invalid stream action", stream.Error);
                return new Reply(stream.Moves == null ? "" : JsonSerializer.Serialize(new Plan(stream.Moves)), usage);
            }
            return new Reply(finish == "stop" ? choice.GetProperty("message").GetProperty("content").GetString() ?? "" : "", usage);
        }
        finally
        {
            book.Complete(ticket, usage == null ? ChargeStatus.Incomplete : ChargeStatus.Received, usage, timer.ElapsedMilliseconds);
        }
    }

    public void Dispose() => http.Dispose();
}
