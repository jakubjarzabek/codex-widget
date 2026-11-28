using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;

namespace CodexUsage.Tests.Pricing;

// Sanity tests for rates.rs / data.rs / row.rs ports (no direct Rust counterpart; the Rust covers them through PricingMap).
public class RatesTests
{
    [Fact]
    public void DefaultCacheRatesFollowCacheDefaults()
    {
        PricingRate pricing = PricingRate.Empty with { Input = 1e-6, Output = 2e-6, CacheDefaults = PricingData.WritesSurcharged };
        Assert.Equal(1e-6 * 1.25, pricing.CacheCreationRate());
        Assert.Equal(1e-6 * 0.1, pricing.CacheReadRateAt(1e-6));
        Assert.Equal(PricingConstants.DefaultLongContextThresholdTokens, pricing.LongContextSplitThreshold());
    }

    [Fact]
    public void WholeRequestRatesFillMissingCacheRatesFromTheTierInput()
    {
        PricingRate pricing = PricingRate.Rates(1.25e-6, 10e-6, 1.25e-6, 0.125e-6);
        var context = new LongContext
        {
            Threshold = 200_000,
            Mode = LongContextMode.WholeRequest,
            Rates = new LongContextRates { Input = 2.5e-6, Output = 15e-6 },
        };
        LongContextRates rates = pricing.WholeRequestRates(context);
        Assert.Equal(Math.Max(2.5e-6 * 1.25, 1.25e-6), rates.CacheCreate);
        Assert.Equal(Math.Max(2.5e-6 * 0.1, 0.125e-6), rates.CacheRead);
    }

    [Fact]
    public void ScheduleBeforeAndAfterCutoffUtc()
    {
        PricingSchedule flash = RowFunctions.ScheduleFor("gemini-2-5-flash")!;
        Assert.Equal(0.3e-6, flash.RatesAt(flash.CutoffMs - 1).Input);
        PricingSchedule argon = RowFunctions.ScheduleFor("gemini.4@argon")!;
        Assert.Equal(2.0e-6, argon.RatesAt(argon.CutoffMs - 1).Input);
        Assert.Equal(4.0e-6, argon.RatesAt(argon.CutoffMs).Input);
    }

    [Fact]
    public void DeepseekV4FlashHandsOffToFlashSchedule()
    {
        PricingSchedule v4 = RowFunctions.ScheduleFor("deepseek-v4-flash")!;
        PricingSchedule flash = RowFunctions.ScheduleFor("deepseek-flash")!;
        Assert.Equal(flash.RatesAt(v4.Successor!.FromMs), v4.RatesAt(v4.Successor.FromMs));
        // Before the cutoff the "before" rates apply.
        Assert.Equal(0.14e-6, v4.RatesAt(v4.CutoffMs - 1).Input);
    }

    [Fact]
    public void PricingAtAppliesScheduleWithoutOverrides()
    {
        PricingSchedule argon = RowFunctions.ScheduleFor("gemini-4-argon")!;
        PricingRate at = PricingRate.Empty.At(argon, argon.CutoffMs);
        Assert.Equal(4.0e-6, at.Input);
        Assert.Equal(20.0e-6, at.Output);
        Assert.Equal(4.0e-6, at.CacheCreate);
        Assert.Equal(0.2e-6, at.CacheRead);
        Assert.NotNull(at.LongContext);
        Assert.Equal(LongContextMode.Marginal, at.LongContext!.Value.Mode);
    }

    [Fact]
    public void CacheDefaultsPickTheCheapestWriteThenLongestKey()
    {
        Assert.Same(PricingData.WritesSurcharged, RowFunctions.ModelCacheDefaults("claude-opus-4-1"));
        Assert.Same(PricingData.WritesAtInputRate, RowFunctions.ModelCacheDefaults("gpt-5.4"));
        Assert.Same(PricingData.OpenAiGpt6ReducedRead, RowFunctions.ModelCacheDefaults("gpt-6.1-sol"));
        Assert.Null(RowFunctions.ModelCacheDefaults("unknown-model"));
        Assert.Same(PricingData.WritesSurcharged, RowFunctions.ProviderCacheDefaults(null));
        Assert.Same(PricingData.WritesAtInputRate, RowFunctions.ProviderCacheDefaults("openai"));
    }

    [Fact]
    public void WholeRequestThresholds()
    {
        Assert.Equal(200_000UL, RowFunctions.WholeRequestThreshold("claude-sonnet-4"));
        Assert.Equal(199_999UL, RowFunctions.WholeRequestThreshold("grok-4.3"));
        Assert.Equal(200_000UL, RowFunctions.WholeRequestThreshold("bedrock/us.anthropic.claude-sonnet-4"));
        Assert.Null(RowFunctions.WholeRequestThreshold("gpt-5.4"));
        Assert.True(RowFunctions.WholeRequestOverrideModel("anthropic/foo"));
    }

    [Fact]
    public void HostListingsAndEntries()
    {
        Assert.Equal((byte)0, RowFunctions.HostListing("Amazon-Bedrock")!.Value.Index);
        Assert.Null(RowFunctions.HostListing("openai"));
        Assert.Equal((byte)0, RowFunctions.HostOfModelId("us.anthropic.claude")!.Value.Index);
        Assert.Equal((byte?)0, RowFunctions.BareHost("claude-x", "bedrock"));
        Assert.Null(RowFunctions.BareHost("a/claude-x", "bedrock"));

        var entries = new Entries();
        entries.Insert("a", new Row());
        entries.Insert("b", new Row());
        entries.Insert("c", new Row());
        entries.Remove("a");
        Assert.Equal(["c", "b"], entries.Rows.Select(r => r.Key).ToArray());
        Assert.Equal(0, entries.Id("c"));
        Assert.Equal(1, entries.Id("b"));
        Assert.Null(entries.Get("a"));
    }

    [Fact]
    public void BuiltinTablesArePopulatedAndEmbeddedSourcesLoad()
    {
        Assert.Equal(51, BuiltinPricingTable.BuiltinPricing.Length);
        Assert.Equal(5, BuiltinPricingTable.CuratedListPrices.Length);
        Assert.Contains("anthropic", EmbeddedSources.LiteLlmSources()!.DirectProviders);
        Assert.False(RowFunctions.IsHostSegment("openai"));
        Assert.True(RowFunctions.IsHostSegment("openrouter"));
    }
}
