using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aeris.ModelLab;

sealed partial class Comparison
{
    internal async Task<long> Prepare(CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(Endpoint, "/api/v1/models/" + model.Id + "/endpoints"))
            { Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var entry = doc.RootElement.GetProperty("data").GetProperty("endpoints").EnumerateArray()
            .Single(e => e.GetProperty("tag").GetString() == model.Route);
        var prices = entry.GetProperty("pricing");
        decimal Rate(string key) => prices.TryGetProperty(key, out var value)
            ? decimal.Parse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture) * 1_000_000m : 0;
        if (entry.GetProperty("model_id").GetString() != model.Id ||
            Rate("prompt") != model.Input || Rate("completion") != model.Output ||
            Rate("input_cache_write") > model.Profile.InputUsd || Rate("request") > 0 || Rate("image") > model.Image)
            throw new InvalidDataException("route price changed");
        return watch.ElapsedMilliseconds;
    }

    static byte[] StreamBody(byte[] body)
    {
        var root = JsonNode.Parse(body)!;
        root["stream"] = true;
        root["stream_options"] = new JsonObject { ["include_usage"] = true };
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    internal sealed class StreamReply(StreamPlan plan, Action<Move> ready)
    {
        internal long? FirstMs, ReadyMs;
        internal Exception? Error;
        internal Move[]? Moves;

        internal async Task<JsonElement> Read(Stream stream, string modelId, Stopwatch clock, CancellationToken token)
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            string? id = null, provider = null, finish = null;
            JsonElement usage = default;
            for (int i = 0; ; i++)
            {
                if (i > 4096) throw new InvalidDataException("too many stream events");
                string line = await reader.ReadLineAsync(token) ?? throw new InvalidDataException("stream interrupted");
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                string data = line[5..].Trim();
                if (data == "[DONE]") break;
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out _) || root.GetProperty("model").GetString() != modelId)
                    throw new InvalidDataException("stream error");
                string? current = root.GetProperty("id").GetString();
                id ??= current;
                if (string.IsNullOrEmpty(id) || current != id) throw new InvalidDataException("stream identity");
                if (root.TryGetProperty("provider", out var name)) provider ??= name.GetString();
                if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                {
                    if (usage.ValueKind != JsonValueKind.Undefined) throw new InvalidDataException("duplicate receipt");
                    usage = u.Clone();
                }
                foreach (var choice in root.GetProperty("choices").EnumerateArray())
                {
                    if (choice.GetProperty("index").GetInt32() != 0) throw new InvalidDataException("extra choice");
                    if (choice.TryGetProperty("finish_reason", out var end)) finish ??= end.GetString();
                    if (!choice.TryGetProperty("delta", out var delta) || !delta.TryGetProperty("content", out var c) ||
                        c.GetString() is not { Length: > 0 } chunk) continue;
                    FirstMs ??= clock.ElapsedMilliseconds;
                    if (Error != null) continue;
                    // Invalid tool output must not prevent collecting the final receipt.
                    try
                    {
                        if (plan.Append(chunk) is { } move)
                        {
                            ReadyMs = clock.ElapsedMilliseconds;
                            if (move.action is not ("done" or "stop" or "wait") && finish is null or "stop")
                                ready(move);
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex; }
                }
            }
            if (usage.ValueKind != JsonValueKind.Object || string.IsNullOrEmpty(provider))
                throw new InvalidDataException("missing receipt");
            if (Error == null && finish == "stop")
            {
                try { Moves = plan.Finish(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Error = ex; }
            }
            // Both transports go through the same receipt validation and billing.
            return JsonSerializer.SerializeToElement(new { model = modelId, provider, usage,
                choices = new[] { new { finish_reason = finish } } });
        }
    }
}
