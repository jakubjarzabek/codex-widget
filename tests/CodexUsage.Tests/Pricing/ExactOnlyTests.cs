using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/exact_only.rs
public class ExactOnlyTests
{
    private static (PricingMap Primary, PricingMap ModelsDev, PricingMap EmbeddedModelsDev) Fixture()
    {
        var primary = new PricingMap();
        Assert.Equal(1, primary.LoadJson("""
            {
                "claude-opus-5": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000002,
                    "max_input_tokens": 123456
                }
            }
            """));
        var modelsDev = new PricingMap();
        Assert.Equal(2, modelsDev.LoadModelsDevJsonMissing("""
            {
                "claude-opus-5": {
                    "cost": { "input": 3, "output": 4 },
                    "limit": { "context": 234567 }
                },
                "claude-opus-5-fast": {
                    "cost": { "input": 9, "output": 17 },
                    "limit": { "context": 765432 },
                    "exactOnly": true
                }
            }
            """));
        var embedded = new PricingMap();
        Assert.Equal(1, embedded.LoadModelsDevJsonMissing("""
            {
                "claude-opus-5-fast": {
                    "cost": { "input": 5, "output": 10 },
                    "limit": { "context": 765432 },
                    "exactOnly": true
                }
            }
            """));
        return (primary, modelsDev, embedded);
    }

    [Fact]
    public void ExactOnlyFallbackBeatsAFuzzyPrimaryMatch()
    {
        var (primary, modelsDev, embedded) = Fixture();
        PricingMap pricing = Layered(primary, embedded);
        PricingRate baseRate = pricing.Find("claude-opus-5")!.Value;
        PricingRate fast = pricing.FindWithLive("claude-opus-5-fast", () => modelsDev)!.Value;
        Assert.Equal(9e-6, fast.Input);
        Assert.Equal(17e-6, fast.Output);
        Assert.NotEqual(baseRate.Input, fast.Input);
        Assert.Equal(765_432UL, pricing.ContextLimitWithLive("claude-opus-5-fast", () => modelsDev));
    }

    [Fact]
    public void LiveExactOnlyFallbackBeatsAFuzzyPrimaryMatch()
    {
        var primary = new PricingMap();
        Assert.Equal(1, primary.LoadJson("""
            {
                "kimi-k2.7-code": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000002,
                    "max_input_tokens": 123456
                }
            }
            """));
        var modelsDev = new PricingMap();
        Assert.Equal(1, modelsDev.LoadModelsDevJsonMissing("""
            {
                "moonshotai": {
                    "models": {
                        "kimi-k2.7-code-highspeed": {
                            "cost": { "input": 9, "output": 17 },
                            "limit": { "context": 765432 }
                        }
                    }
                }
            }
            """));
        Assert.True(modelsDev.Rows.Entries.Get("kimi-k2.7-code-highspeed")!.ExactOnly);

        PricingMap pricing = Layered(primary, null);
        PricingRate tier = pricing.FindWithLive("kimi-k2.7-code-highspeed", () => modelsDev)!.Value;
        Assert.Equal(9e-6, tier.Input);
        Assert.Equal(17e-6, tier.Output);
        Assert.Equal(765_432UL, pricing.ContextLimitWithLive("kimi-k2.7-code-highspeed", () => modelsDev));

        pricing = Layered(primary, null);
        int liveLookups = 0;
        Func<PricingMap?> live = () =>
        {
            liveLookups++;
            return modelsDev;
        };
        PricingRate baseRate = pricing.FindWithLive("kimi-k2.7-code", live)!.Value;
        Assert.Equal(1e-6, baseRate.Input);
        Assert.Equal(123_456UL, pricing.ContextLimitWithLive("kimi-k2.7-code", live));
        Assert.Equal(0, liveLookups);
    }

    [Fact]
    public void EmbeddedPricingCarriesExactOnlyCatalogEntries()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingMap embedded = PricingMap.EmbeddedModelsDevPricing();
        foreach (string model in new[] { "claude-opus-5-fast", "claude-opus-5@eu" })
        {
            Assert.True(embedded.Rows.Get(model)?.ExactOnly ?? false, model);
            Assert.NotNull(pricing.Find(model));
            Assert.NotNull(pricing.ContextLimit(model));
        }
        PricingRate expectedFast = embedded.ResolveAt(null, [("claude-opus-5-fast", MatchKind.Exact)], null)!.Value.Rates;
        PricingRate actualFast = pricing.Find("claude-opus-5-fast")!.Value;
        Assert.Equal(expectedFast.Input, actualFast.Input);
        Assert.Equal(expectedFast.Output, actualFast.Output);
        Assert.Equal(pricing.ContextLimit("claude-opus-5-fast"), embedded.ContextLimit("claude-opus-5-fast"));
        Assert.NotNull(pricing.Find("claude-opus-5-20260115"));
    }

    [Fact]
    public void ASeparatorSpellingOfAnExactOnlyIdIsPricedAsThatId()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate baseRate = pricing.Find("claude-opus-5")!.Value;
        PricingRate eu = pricing.Find("claude-opus-5@eu")!.Value;
        PricingRate dashed = pricing.Find("claude-opus-5-eu")!.Value;
        Assert.True(dashed.Input > baseRate.Input);
        Assert.True(Math.Abs(dashed.Input - eu.Input) < 1e-12);
        Assert.True(Math.Abs(dashed.Output - eu.Output) < 1e-12);
        Assert.Equal(pricing.ContextLimit("claude-opus-5@eu"), pricing.ContextLimit("claude-opus-5-eu"));
        Assert.Null(pricing.Find("claude-opus-5-eu-preview"));
    }

    [Fact]
    public void ADottedSpellingOfADashSpelledExactOnlyIdIsPricedAsThatId()
    {
        var (primary, modelsDev, embedded) = Fixture();
        PricingMap pricing = Layered(primary, embedded);
        PricingRate baseRate = pricing.Find("claude-opus-5")!.Value;
        PricingRate dotted = pricing.FindWithLive("claude-opus-5.fast", () => modelsDev)!.Value;
        Assert.Equal(9e-6, dotted.Input);
        Assert.Equal(17e-6, dotted.Output);
        Assert.True(dotted.Input > baseRate.Input);
        Assert.Equal(765_432UL, pricing.ContextLimitWithLive("claude-opus-5.fast", () => modelsDev));
    }

    [Fact]
    public void ExactFallbackLookupResolvesSeparatorSpellingsOfExactOnlyIds()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate expected = pricing.ResolveAt(null, [("claude-opus-5@eu", MatchKind.Exact)], null)!.Value.Rates;
        foreach (string spelling in new[] { "claude-opus-5-eu", "claude-opus-5.eu" })
        {
            PricingRate resolved = pricing.ResolveAt(null, [(spelling, MatchKind.Exact)], null)!.Value.Rates;
            Assert.Equal(expected.Input, resolved.Input);
            Assert.Equal(expected.Output, resolved.Output);
        }
        Assert.Null(pricing.ResolveAt(null, [("claude-opus-5-eu-preview", MatchKind.Exact)], null));
    }

    [Fact]
    public void ExactFallbackLookupPrefersPrimaryNormalizedEntries()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        pricing.LoadJson("""{"claude-opus-5.eu": {"input_cost_per_token": 0.000009, "output_cost_per_token": 0.000010}}""");
        PricingRate resolved = pricing.ResolveAt(null, [("claude-opus-5-eu", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal(0.000009, resolved.Input);
        Assert.Equal(0.000010, resolved.Output);
    }

    [Fact]
    public void ExactFallbackPrefersLiteralKeysThenTheSmallestSpelling()
    {
        var pricing = new PricingMap();
        Assert.Equal(2, pricing.LoadJson("""
            {
                "acme-alpha-1.5": {"litellm_provider":"openai","input_cost_per_token":1e-6,"output_cost_per_token":1e-6},
                "acme.alpha@1.5": {"litellm_provider":"openai","input_cost_per_token":2e-6,"output_cost_per_token":2e-6}
            }
            """));
        foreach ((string request, string key, double rate) in new[]
        {
            ("acme-alpha-1.5", "acme-alpha-1.5", 1e-6),
            ("acme.alpha@1.5", "acme.alpha@1.5", 2e-6),
            ("acme-alpha-1-5", "acme-alpha-1.5", 1e-6),
        })
        {
            (string, MatchKind)[] candidates = [(request, MatchKind.Exact)];
            Assert.Equal(key, pricing.Explain(null, candidates)!.Value.RowKey);
            PricingRate price = pricing.ResolveAt(null, candidates, null)!.Value.Rates;
            Assert.Equal((rate, rate), (price.Input, price.Output));
        }
    }

    [Fact]
    public void ExactFallbackLookupSeesACollidingEntryAddedAfterALookup()
    {
        var pricing = new PricingMap();
        pricing.SupplementPricing("acme-alpha-1.5", PricingRate.Empty with { Input = 1e-6 }, null, "");
        Assert.Equal(1e-6, pricing.ResolveAt(null, [("acme-alpha-1-5", MatchKind.Exact)], null)!.Value.Rates.Input);
        pricing.SupplementPricing("acme.alpha@1.5", PricingRate.Empty with { Input = 2e-6 }, null, "");
        Assert.Equal(1e-6, pricing.ResolveAt(null, [("acme-alpha-1-5", MatchKind.Exact)], null)!.Value.Rates.Input);
        Assert.Equal(2e-6, pricing.ResolveAt(null, [("acme.alpha@1.5", MatchKind.Exact)], null)!.Value.Rates.Input);
    }

    [Fact]
    public void ExactFallbackLookupSeesRatesPatchedAfterALookup()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""{"zai/glm-test.5": {"input_cost_per_token": 0.2, "output_cost_per_token": 1.1}}""");
        PricingRate before = pricing.ResolveAt(null, [("zai/glm-test-5", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Null(before.CacheRead);
        pricing.SupplementPricing("zai/glm-test.5", PricingRate.Empty with { CacheRead = 0.03 }, null, "");
        PricingRate after = pricing.ResolveAt(null, [("zai/glm-test-5", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal(0.03, after.CacheRead);
    }

    [Fact]
    public void ConfiguredAliasOfAnExactOnlyTierBeatsAFuzzyMatchOnTheAlias()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("claude-opus-5-turbo", "claude-opus-5-fast"));
        var (primary, modelsDev, embedded) = Fixture();
        PricingMap pricing = Layered(primary, embedded);
        PricingRate turbo = pricing.FindWithLive("claude-opus-5-turbo", () => modelsDev)!.Value;
        Assert.Equal(9e-6, turbo.Input);
        Assert.Equal(17e-6, turbo.Output);
        Assert.Equal(765_432UL, pricing.ContextLimitWithLive("claude-opus-5-turbo", () => modelsDev));

        var builtin = new PricingMap();
        builtin.InsertTestLimit("claude-opus-5", 123_456);
        var exactOnlyWithoutContext = new PricingMap();
        Assert.Equal(1, exactOnlyWithoutContext.LoadModelsDevJsonMissing("""
            {"claude-opus-5-fast": {"cost": { "input": 9, "output": 17 }, "exactOnly": true}}
            """));
        Assert.Null(Layered(builtin, exactOnlyWithoutContext).ContextLimitWithLive("claude-opus-5-fast", () => null));
    }

    [Fact]
    public void ASpellingThatNamesAnExactOnlyTierIsBilledAtThatTier()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate tier = pricing.Find("gemini-3.5-flash-lite")!.Value;
        Assert.Equal((0.3e-6, 2.5e-6), (tier.Input, tier.Output));
        foreach (string model in new[]
        {
            "github_copilot/gemini-3.5-flash-lite", "models/gemini-3.5-flash-lite", "gemini-3.5-flash-lite[1m]",
            "gemini-3.5-flash-lite-high", "gemini-3.5-flash-lite-20261101",
        })
        {
            Assert.Equal(tier, pricing.Find(model));
        }
    }
}
