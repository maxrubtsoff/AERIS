namespace Aeris.Cloud;

public enum Model { Luna, Flash, Nano, Live, Qwen, Custom, LunaFast, Terra }

public static class Models
{
    public static IEnumerable<Model> Planners => [Model.LunaFast, Model.Terra, Model.Luna, Model.Flash, Model.Nano];
    public static bool SupportsSchema(this Model model, ModelProfile? profile = null) =>
        model is Model.Luna or Model.LunaFast or Model.Terra or Model.Nano ||
        model == Model.Custom && profile == OpenRouter.Qwen4;

    // Neutral model names without subjective tier labels.
    public static string Label(this Model model) => model switch
    {
        Model.LunaFast => "gpt-6-luna (fast)",
        Model.Terra => "gpt-6.1-terra",
        _ => model.Id()
    };

    public static string Id(this Model model) => model switch
    {
        Model.Luna or Model.LunaFast => "gpt-6-luna",
        Model.Terra => "gpt-6.1-terra",
        Model.Flash => "deepseek-flash",
        Model.Nano => "mistral-5-nano",
        Model.Live => "gemini-live-1",
        Model.Custom => "Своя модель",
        Model.Qwen => "qwen3.8-omni-flash-realtime",
        _ => throw new ArgumentOutOfRangeException(nameof(model))
    };

    // USD for the entire call. Rates and assumptions are dated in docs/CLOUD.md.
    // These are estimates. Provider invoices, discounts and taxes are not implied.
    public static decimal Estimate(this Model model, Usage usage, DateTimeOffset sent)
    {
        if (!usage.Valid) throw new InvalidDataException("Нет полного отчёта о токенах.");
        int fresh = usage.Input - usage.Cached - usage.Written;
        int hour = sent.UtcDateTime.Hour;
        bool peak = sent.UtcDateTime.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)
                    && hour is >= 1 and < 4 or >= 6 and < 10;
        bool longInput = usage.Input > 272_000;
        decimal total = model switch
        {
            Model.Terra => (fresh + usage.Cached * .05m + usage.Written * 1.25m) * (longInput ? 2 : 1)
                         + usage.Output * (longInput ? 7.5m : 5m),
            Model.Luna or Model.LunaFast => ((fresh * .10m + usage.Cached * .01m + usage.Written * .125m) * (longInput ? 2 : 1)
                        + usage.Output * (longInput ? .75m : .50m)) * (model == Model.LunaFast ? 2 : 1),
            Model.Flash => ((usage.Input - usage.Cached) * .15m + usage.Cached * .003m + usage.Output * .60m)
                          * (peak ? 2 : 1),
            Model.Nano => (usage.Input - usage.Cached) * .105m + usage.Cached * .0125m + usage.Output * .30m,
            Model.Qwen => usage.Input * .23m + usage.AudioInput * .70m +
                          usage.Output * .70m + usage.AudioOutput * 1.17m,
            Model.Live => usage.Input * .75m + usage.AudioInput * 2.25m + usage.ImageInput * .25m
                        - usage.Cached * .75m * .95m + usage.Output * 4.5m + usage.AudioOutput * 7.5m,
            _ => throw new ArgumentOutOfRangeException(nameof(model))
        };
        return total / 1_000_000;
    }
}

// Input and Output are totals, including cached, thinking and media tokens.
public sealed record Usage(int Input, int Output, int Cached = 0, int Written = 0,
    int AudioInput = 0, int ImageInput = 0, int AudioOutput = 0)
{
    public bool Valid => Input is > 0 and <= 2_000_000 && Output is >= 0 and <= 2_000_000
                         && Cached >= 0 && Written >= 0 && (long)Cached + Written <= Input
                         && AudioInput >= 0 && ImageInput >= 0 && (long)AudioInput + ImageInput <= Input
                         && AudioOutput >= 0 && AudioOutput <= Output;
}
