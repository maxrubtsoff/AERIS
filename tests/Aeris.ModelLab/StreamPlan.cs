using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aeris.ModelLab;

// Only fields supported by this observation. Retain cross-window memory for
// information that will no longer be present after a switch.
sealed class StreamPlan(InterfaceMode mode, bool memory)
{
    bool Tree => mode == InterfaceMode.Tree;
    bool Direct => mode != InterfaceMode.Pixels;
    readonly HashSet<string> verbs = [];
    internal StreamPlan NewResponse()
    {
        var next = new StreamPlan(mode, memory);
        next.verbs.UnionWith(verbs);
        return next;
    }

    string content = "";
    Move? first;
    internal JsonElement Schema()
    {
        var source = Direct ? Plan.WithElements(Tree) : Plan.Schema;
        var schema = JsonNode.Parse(source.GetRawText())!;
        var item = schema["properties"]!["moves"]!["items"]!;
        var props = item["properties"]!.AsObject();
        foreach (var verb in props["action"]!["enum"]!.AsArray()) verbs.Add(verb!.GetValue<string>());
        foreach (string k in new[] { "x", "y", "x2", "y2" }) props.Remove(k);
        if (!Tree) props["points"] = new JsonObject
        {
            ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["maxItems"] = 4
        };
        if (!memory) props.Remove("memory");
        item["required"] = JsonSerializer.SerializeToNode(props.Select(x => x.Key));
        return JsonSerializer.SerializeToElement(schema);
    }

    internal string Instructions => (Tree ? "" :
        "\nКоординаты передавай только массивом points: [x,y] для click и move, [x,y,x2,y2] для drag, иначе [].") +
        (memory ? "\nВ memory кратко сохраняй только сведения, нужные после смены окна." : "");

    Move ParseMove(JsonElement obj)
    {
        string action = obj.GetProperty("action").GetString() ?? throw new JsonException();
        string text = obj.GetProperty("text").GetString() ?? throw new JsonException();
        string note = memory ? obj.GetProperty("memory").GetString() ?? throw new JsonException() : "";
        int id = Direct ? obj.GetProperty("id").GetInt32() : 0;
        int[] p = Tree ? [] : obj.GetProperty("points").Deserialize<int[]>() ?? throw new JsonException();
        int count = action switch { "click" or "move" => 2, "drag" => 4, _ => 0 };
        if (!verbs.Contains(action) || p.Length != count || p.Any(n => n < 0) ||
            (Elements.Direct(action) ? id <= 0 : id != 0) ||
            obj.EnumerateObject().Count() != 2 + (Direct ? 1 : 0) + (Tree ? 0 : 1) + (memory ? 1 : 0))
            throw new InvalidDataException("invalid compact action");
        return new Move(action, p.ElementAtOrDefault(0), p.ElementAtOrDefault(1),
            p.ElementAtOrDefault(2), p.ElementAtOrDefault(3), text, note) { id = id };
    }

    // The parser sees decoded SSE content, never a partial UTF-8 code point.
    // Wait for a complete JSON object, including escaped strings and arrays.
    internal Move? Append(string chunk)
    {
        content += chunk;
        if (content.Length > 16384) throw new InvalidDataException("oversized plan");
        if (first != null || !chunk.Contains('}')) return null;
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(content), false, default);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
            !reader.Read() || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("moves") ||
            !reader.Read() || reader.TokenType != JsonTokenType.StartArray ||
            !reader.Read() || reader.TokenType != JsonTokenType.StartObject ||
            !JsonDocument.TryParseValue(ref reader, out var item)) return null;
        using (item) first = ParseMove(item.RootElement);
        return first;
    }

    internal Move[] Finish()
    {
        using var doc = JsonDocument.Parse(content, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        var moves = root.GetProperty("moves").EnumerateArray().Select(ParseMove).ToArray();
        if (root.EnumerateObject().Count() != 1 || moves.Length is < 1 or > 4 || moves[0] != first ||
            moves.Length > 1 && moves.Any(m => m.action is "stop" or "done"))
            throw new InvalidDataException("invalid streamed plan");
        return moves;
    }
}
