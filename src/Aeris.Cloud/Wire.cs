using System.Text.Json;

namespace Aeris.Cloud;

internal static class Wire
{
    internal static Uri Endpoint(Model model) => new(model switch
    {
        Model.Luna or Model.LunaFast or Model.Terra => "https://api.openai.com/v1/responses",
        Model.Flash => "https://api.deepseek.com/chat/completions",
        Model.Nano => "https://api.mistral.ai/v1/chat/completions",
        _ => throw new ArgumentOutOfRangeException(nameof(model))
    });

    internal static JsonElement Child(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) ? item : default;
    internal static string? Field(this JsonElement value, string name) =>
        value.Child(name) is { ValueKind: JsonValueKind.String } item ? item.GetString() : null;
    internal static int? Number(this JsonElement value, string name) =>
        value.Child(name) is { ValueKind: JsonValueKind.Number } item && item.TryGetInt32(out int n) ? n : null;
    internal static IEnumerable<JsonElement> ArrayOf(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
