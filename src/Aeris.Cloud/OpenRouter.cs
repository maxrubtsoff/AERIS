namespace Aeris.Cloud;

public static class OpenRouter
{
    public static ModelProfile Qwen4 { get; } = new("qwen/qwen4-35b-a3b", ModelApi.ChatCompletions,
        "https://openrouter.ai/api/v1/chat/completions", .06m, .36m, Vision: true, JsonMode: true);

    internal static void Configure(Dictionary<string, object> body)
    {
        body["temperature"] = 0;
        body["reasoning"] = new { enabled = false };
        body["provider"] = new
        {
            only = new[] { "coreweave" }, allow_fallbacks = false,
            max_price = new { prompt = Qwen4.InputUsd, completion = Qwen4.OutputUsd, image = 0, request = 0 }
        };
    }
}
