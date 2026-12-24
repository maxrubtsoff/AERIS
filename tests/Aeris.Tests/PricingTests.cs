using Aeris.Cloud;

namespace Aeris.Tests;

public class PricingTests
{
    private static readonly DateTimeOffset Sunday = new(2026, 12, 20, 2, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(Model.LunaFast, "gpt-6-luna", "fast", 700)]
    [InlineData(Model.Terra, "gpt-6.1-terra", "default", 3500)]
    public void DesktopModeUsesItsOwnRateAndTier(Model model, string id, string tier, int millionths)
    {
        var query = new Query(Guid.NewGuid(), Guid.NewGuid(), model, "Покажи", Structured: true);
        using var wire = System.Text.Json.JsonDocument.Parse(((JsonAdapter)Adapters.For(query)).Encode(query));
        Assert.Equal(id, wire.RootElement.GetProperty("model").GetString());
        Assert.Equal(tier, wire.RootElement.GetProperty("service_tier").GetString());
        Assert.True(model.SupportsSchema());
        Assert.Equal(millionths / 1_000_000m, model.Estimate(new Usage(3000, 100), Sunday));
        Assert.DoesNotContain(Model.Live, Models.Planners);
    }

    [Fact]
    public void StandardRatesIncludeCachedTokensAndReasoning()
    {
        Assert.Equal(.0000975m, Model.Luna.Estimate(new Usage(1000, 8, 100, 100), Sunday));
        Assert.Equal(.0001413m, Model.Flash.Estimate(new Usage(1000, 10, 100), Sunday));
        Assert.Equal(.0002826m, Model.Flash.Estimate(new Usage(1000, 10, 100), Sunday.AddDays(1)));
        Assert.Equal(.00009875m, Model.Nano.Estimate(new Usage(1000, 10, 100), Sunday));
        Assert.Equal(.000885m, Model.Live.Estimate(new Usage(1000, 20, AudioOutput: 6), Sunday));
    }

    [Fact]
    public void FullContextAndOutputAllowancesRemainWithinProbeReservations()
    {
        Assert.True(Model.Luna.Estimate(new Usage(1_050_000, 128_000, Written: 1_050_000), Sunday) * 2.2m < .90m);
        Assert.True(Model.Flash.Estimate(new Usage(1_048_576, 393_216), Sunday.AddDays(1)) < .90m);
        Assert.True(Model.Nano.Estimate(new Usage(1_048_576, 1_048_576), Sunday) < .55m);
        Assert.True(Model.Nano.Estimate(new Usage(1, 1_048_575), Sunday) * 1.20m < .38m);
        Assert.True(Model.Live.Estimate(new Usage(131_072, 65_536, AudioOutput: 65_536), Sunday) < .98m);
    }

    [Fact]
    public void InvalidUsageHasNoEstimate()
    {
        Assert.Throws<InvalidDataException>(() => Model.Luna.Estimate(new Usage(1, 0, 2), Sunday));
        Assert.Throws<InvalidDataException>(() => Model.Live.Estimate(new Usage(0, 0), Sunday));
        Assert.Throws<InvalidDataException>(() => Model.Nano.Estimate(new Usage(100, 0, int.MaxValue, 5), Sunday));
    }
}
