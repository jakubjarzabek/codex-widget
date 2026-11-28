using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/context_limits.rs
public class ContextLimitTests
{
    [Fact]
    public void ReadsEmbeddedModelContextLimits()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(200_000UL, pricing.ContextLimitEntry("anthropic.claude-3-5-sonnet-20240620-v1:0", MatchKind.Exact));
    }

    [Fact]
    public void ContextLimitPrefersThePaidHostListingOverTheFreeVendorRow()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, ulong limit) in new[]
        {
            ("@cf/zai-org/glm-4.7-flash", 131_072UL),
            ("cloudflare/@cf/zai-org/glm-4.7-flash", 131_072UL),
            ("z-ai/glm-4.7-flash", 202_752UL),
        })
        {
            PricingRate rates = pricing.Find(model)!.Value;
            Assert.True(rates.Input > 0.0 && rates.Output > 0.0, model);
            Assert.Equal(limit, pricing.ContextLimit(model));
        }
    }

    [Fact]
    public void AliasedTierIdDoesNotTakeTheBaseModelsLimit()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("claude-opus-5-turbo", "claude-opus-5-fast"));
        var secondary = new PricingMap();
        Assert.Equal(2, secondary.LoadModelsDevJsonMissing("""
            {
                "claude-opus-5":{"cost":{"input":3,"output":4},"limit":{"context":1000000}},
                "claude-opus-5-fast":{"cost":{"input":6,"output":8},"exactOnly":true}
            }
            """));
        PricingMap pricing = Layered(new PricingMap(), secondary);
        Assert.Equal(1_000_000UL, pricing.ContextLimitEntry("claude-opus-5", MatchKind.Fuzzy));
        Assert.Null(pricing.ContextLimitEntry("claude-opus-5-turbo", MatchKind.Fuzzy));
        Assert.Equal(6e-6, pricing.FindWithLive("claude-opus-5-turbo", () => null)!.Value.Input);
    }

    [Fact]
    public void ARouterPathToAnExactOnlyTierDoesNotTakeTheBaseModelsLimit()
    {
        var secondary = new PricingMap();
        Assert.Equal(4, secondary.LoadModelsDevJsonMissing("""
            {
                "sample-1":{"cost":{"input":3,"output":4},"limit":{"context":123456}},
                "sample-1-fast":{"cost":{"input":6,"output":8},"exactOnly":true},
                "sample-2":{"cost":{"input":3,"output":4},"limit":{"context":123456}},
                "sample-2-fast":{"cost":{"input":6,"output":8},"exactOnly":true,"limit":{"context":654321}}
            }
            """));
        PricingMap pricing = Layered(new PricingMap(), secondary);
        Assert.Equal(6e-6, pricing.FindWithLive("router/sample-1-fast", () => null)!.Value.Input);
        Assert.Null(pricing.ContextLimitEntry("router/sample-1-fast", MatchKind.Fuzzy));
        Assert.Equal(654_321UL, pricing.ContextLimitEntry("router/sample-2-fast", MatchKind.Fuzzy));
    }

    [Fact]
    public void ContextLimitsKeepTheirPreWaveExactOnlyBoundaries()
    {
        PricingMap map = PricingMap.LoadEmbedded();
        Assert.Equal(200_000UL, map.ContextLimit("qwen_ai_platform/glm-5.1"));
        Assert.Equal(200_000UL, map.ContextLimit("novita/zai-org/glm-5-turbo"));
    }

    [Fact]
    public void LiveExactOnlyRowsWithoutLimitsKeepEmbeddedTiersOutOfFuzzyLimits()
    {
        var embedded = new PricingMap();
        embedded.LoadModelsDevJsonMissing("""{"sample-fast":{"exactOnly":true,"cost":{"input":1,"output":2},"limit":{"context":123456}}}""");
        PricingMap pricing = Layered(new PricingMap(), embedded);
        var live = new PricingMap();
        live.LoadModelsDevJsonMissing("""{"sample-fast":{"exactOnly":true,"cost":{"input":3,"output":4}}}""");
        pricing = pricing.WithLiveLayer("sample-fast-extra", Lookup.Context, () => live);
        Assert.Null(pricing.Find("sample-fast-extra"));
        Assert.Null(pricing.ContextLimit("sample-fast-extra"));
        Assert.Null(pricing.ContextLimit("sample-fast"));
    }
}
