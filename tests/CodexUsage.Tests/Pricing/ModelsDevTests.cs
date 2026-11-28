using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/models_dev.rs (the live-catalogue and loader tests; the ones already covered in
// MapBuildingTests / OnlineLoadTests are not repeated).
public class ModelsDevTests
{
    private static PricingMap Json(string json)
    {
        var map = new PricingMap();
        map.LoadJson(json);
        return map;
    }

    private static PricingMap ModelsDev(string json, int? expected = null)
    {
        var map = new PricingMap();
        int? loaded = map.LoadModelsDevJsonMissing(json);
        if (expected is { } count)
        {
            Assert.Equal(count, loaded);
        }
        return map;
    }

    private static PricingRate Exact(PricingMap map, string model) =>
        map.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;

    private static bool IsPriced(PricingMap map, string model) =>
        map.ResolveAt(null, [(model, MatchKind.Exact)], null).HasValue;

    [Fact]
    public void LiveCatalogueIsSelectedOnceAfterAuthoritativeMisses()
    {
        PricingMap pricing = Json("""{"sample": {"input_cost_per_token": 1, "output_cost_per_token": 2}}""");
        Assert.Equal(1.0, pricing.Find("sample-20260101")!.Value.Input);
        Assert.Null(pricing.Find("other-model"));
        PricingMap live = Json("""
            {
                "sample-20260101": {"input_cost_per_token": 3, "output_cost_per_token": 4},
                "other-model": {"input_cost_per_token": 5, "output_cost_per_token": 6}
            }
            """);
        live.MarkTestExactOnly("sample-20260101");
        PricingMap online = Online(pricing);
        int attempts = 0;
        Func<PricingMap?> fetch = () =>
        {
            attempts++;
            return live;
        };
        Assert.Equal(1.0, online.WithLiveLayer("sample", Lookup.Pricing, fetch).ResolveAt(null, [("sample", MatchKind.Exact)], null)!.Value.Rates.Input);
        Assert.Equal(0, attempts);
        PricingMap merged = online.WithLiveLayer("trigger", Lookup.Pricing, fetch);
        Assert.Equal(3.0, merged.ResolveAt(null, [("sample-20260101", MatchKind.Exact)], null)!.Value.Rates.Input);
        Assert.Equal(3.0, online.Find("sample-20260101")!.Value.Input);
        Assert.Equal(5.0, online.Find("other-model")!.Value.Input);
        online.WithLiveLayer("trigger-again", Lookup.Pricing, fetch);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void AMapDerivedAfterTheLiveMergeDoesNotMergeItAgain()
    {
        PricingMap live = ModelsDev("""{"md-only-1": { "cost": { "input": 3000000, "output": 4000000 } }}""");
        PricingMap baseMap = Layered(new PricingMap(), null);
        Assert.Equal(3.0, baseMap.FindWithLive("md-only-1", () => live)!.Value.Input);
        PricingMap derived = baseMap.WithUserOverrides();
        int lookups = 0;
        Assert.Equal(3.0, derived.FindWithLive("md-only-1", () =>
        {
            lookups++;
            return live;
        })!.Value.Input);
        Assert.Equal(0, lookups);
    }

    [Fact]
    public void LiveModelsDevReplacesTheEmbeddedSnapshotForAModelsDevOnlyId()
    {
        PricingMap embedded = ModelsDev("""{"md-only-1": { "cost": { "input": 1000000, "output": 2000000 }, "limit": { "context": 1000 } }}""");
        PricingMap live = ModelsDev("""{"md-only-1": { "cost": { "input": 3000000, "output": 4000000 }, "limit": { "context": 3000 } }}""");
        PricingMap pricing = Layered(new PricingMap(), embedded);
        int lookups = 0;
        Func<PricingMap?> fetch = () =>
        {
            lookups++;
            return live;
        };
        Assert.Equal(3.0, pricing.FindWithLive("md-only-1", fetch)!.Value.Input);
        Assert.Equal(3000UL, pricing.ContextLimitWithLive("md-only-1", fetch));
        Assert.Equal(1, lookups);
        PricingMap offline = Layered(new PricingMap(), embedded);
        Assert.Equal(1.0, offline.FindWithLive("md-only-1", () => null)!.Value.Input);
    }

    [Fact]
    public void ExactFallbackUsesLiveModelsDevBeforeTheEmbeddedSnapshot()
    {
        PricingMap embedded = ModelsDev("""{"md-only-1": {"cost": {"input": 1000000, "output": 2000000}}}""");
        PricingMap live = ModelsDev("""{"md-only-1": {"cost": {"input": 3000000, "output": 4000000}}}""");
        PricingMap pricing = Layered(new PricingMap(), embedded);
        int lookups = 0;
        Func<PricingMap?> fetch = () =>
        {
            lookups++;
            return live;
        };
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(3.0, pricing.WithLiveLayer("md-only-1", Lookup.Pricing, fetch).ResolveAt(null, [("md-only-1", MatchKind.Exact)], null)!.Value.Rates.Input);
        }
        Assert.Equal(1, lookups);
        PricingMap offline = Layered(new PricingMap(), embedded);
        Assert.Equal(1.0, offline.WithLiveLayer("md-only-1", Lookup.Pricing, () => null).ResolveAt(null, [("md-only-1", MatchKind.Exact)], null)!.Value.Rates.Input);
    }

    [Fact]
    public void ModelsDevLayersShareRowsWithoutCopyingThemIntoPrimary()
    {
        PricingMap embedded = ModelsDev("""{"md-only-1": {"cost": {"input": 1000000, "output": 2000000}}}""");
        PricingMap pricing = Layered(new PricingMap(), embedded);
        Assert.Null(pricing.Rows.Get("md-only-1"));
        Assert.Same(embedded.Rows, pricing.ModelsDev);
        PricingMap live = ModelsDev("""{"md-only-1": {"cost": {"input": 3000000, "output": 4000000}}}""");
        PricingMap merged = pricing.WithLiveLayer("md-only-1", Lookup.Pricing, () => live);
        Assert.Same(pricing.Rows, merged.Rows);
        Assert.True(merged.LiveModelsDev.TryGet(out PricingRows? liveRows));
        Assert.Same(live.Rows, liveRows);
        Assert.Equal(3.0, merged.ResolveAt(null, [("md-only-1", MatchKind.Exact)], null)!.Value.Rates.Input);
    }

    [Fact]
    public void AppliesFastMultiplierOverrideToModelsDevFallback()
    {
        PricingMap pricing = ModelsDev("""
            {"openai": {"id": "openai", "models": {"gpt-6-astra": {"id": "gpt-6-astra", "cost": {"input": 10.0, "output": 50.0}}}}}
            """, 1);
        PricingRate rates = Exact(pricing, "gpt-6-astra");
        Assert.Equal(2.0, rates.FastMultiplier);
        Assert.Equal(0.5, rates.FlexMultiplier);
    }

    [Fact]
    public void LiveModelsDevPricingPrefersTheAuthoringCatalogOverResellers()
    {
        PricingMap pricing = ModelsDev("""
            {
                "302ai": {"models": {"kimi-k2.7-code": {"cost": {"input": 0.6, "output": 3.0}}}},
                "openrouter": {"models": {"kimi-k2.7-code": {"cost": {"input": 0.73, "output": 3.5}}}},
                "moonshotai": {"models": {"kimi-k2.7-code": {"cost": {"input": 0.95, "output": 4.0}}}}
            }
            """, 1);
        PricingRate kimi = Exact(pricing, "kimi-k2.7-code");
        Assert.True(Math.Abs(kimi.Input * 1e6 - 0.95) < 1e-9);
        Assert.True(Math.Abs(kimi.Output * 1e6 - 4.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingSkipsModelsPricedPerAsset()
    {
        PricingMap pricing = ModelsDev("""
            {
                "302ai": {"models": {"gemini-2.5-flash-image": {"modalities": {"input": ["text", "image"], "output": ["text"]}, "cost": {"input": 0.3, "output": 30}}}},
                "scaleway": {"models": {"some-unlisted-transcriber": {"modalities": {"input": ["audio"], "output": ["text"]}, "cost": {"input": 0.003, "output": 0}}}},
                "moonshotai": {"models": {"kimi-k3": {"modalities": {"input": ["text", "image", "video"], "output": ["text"]}, "cost": {"input": 3, "output": 15}}}}
            }
            """, 1);
        Assert.False(IsPriced(pricing, "gemini-2.5-flash-image"));
        Assert.False(IsPriced(pricing, "some-unlisted-transcriber"));
        Assert.True(IsPriced(pricing, "kimi-k3"));
    }

    [Fact]
    public void LiveModelsDevPricingKeysAssetPricingOnTheSourceModelId()
    {
        PricingMap pricing = ModelsDev("""
            {"google": {"models": {"gemini-2.5-flash-image": {"id": "models/gemini-2.5-flash-image", "modalities": {"input": ["text"], "output": ["text"]}, "cost": {"input": 0.3, "output": 30}}}}}
            """, 0);
        Assert.False(IsPriced(pricing, "models/gemini-2.5-flash-image"));
    }

    [Fact]
    public void LiveModelsDevPricingRejectsExplicitlyEmptyModalities()
    {
        PricingMap pricing = ModelsDev("""
            {"moonshotai": {"models": {
                "empty-output-model": {"modalities": {"input": ["text"], "output": []}, "cost": {"input": 1, "output": 2}},
                "empty-input-model": {"modalities": {"input": [], "output": ["text"]}, "cost": {"input": 1, "output": 2}},
                "no-modalities-model": {"cost": {"input": 1, "output": 2}}
            }}}
            """, 1);
        Assert.False(IsPriced(pricing, "empty-output-model"));
        Assert.False(IsPriced(pricing, "empty-input-model"));
        Assert.True(IsPriced(pricing, "no-modalities-model"));
    }

    [Fact]
    public void LiveModelsDevPricingCarriesTheResellerIdsGenerationCarries()
    {
        PricingMap pricing = ModelsDev("""
            {
                "fireworks-ai": {"models": {"accounts/fireworks/models/kimi-k2p6": {"cost": {"input": 0.6, "output": 2.5}}}},
                "venice": {"models": {"claude-opus-5-fast": {"cost": {"input": 12, "output": 60}}}},
                "openrouter": {"models": {"claude-3-haiku-20240307": {"cost": {"input": 0.25, "output": 1.25}}}}
            }
            """, 3);
        Assert.True(IsPriced(pricing, "accounts/fireworks/models/kimi-k2p6"));
        Assert.True(IsPriced(pricing, "claude-opus-5-fast"));
        Assert.True(IsPriced(pricing, "claude-3-haiku-20240307"));
        Assert.True(pricing.Rows.Entries.Get("claude-opus-5-fast")?.ExactOnly);
        Assert.False(pricing.Rows.Entries.Get("claude-3-haiku-20240307")?.ExactOnly ?? false);
    }

    [Fact]
    public void LiveModelsDevPricingPrefersTheMoreDetailedEntryWithinATier()
    {
        PricingMap pricing = ModelsDev("""
            {
                "302ai": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2}}}},
                "openrouter": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2, "cache_read": 0.1}, "limit": {"context": 128000}}}}
            }
            """, 1);
        PricingRate entry = Exact(pricing, "kimi-k2.6-nitro");
        Assert.True(Math.Abs(entry.CacheRead!.Value * 1e6 - 0.1) < 1e-9);
        Assert.Equal(128_000UL, pricing.Rows.Entries.Get("kimi-k2.6-nitro")?.ContextLimit);
    }

    [Fact]
    public void LiveModelsDevPricingKeepsAuthoredTokenModelsACatalogMislabels()
    {
        PricingMap pricing = ModelsDev("""
            {"302ai": {"models": {"claude-opus-5": {"modalities": {"input": ["text"], "output": ["text", "image"]}, "cost": {"input": 5, "output": 25}}}}}
            """, 1);
        Assert.True(IsPriced(pricing, "claude-opus-5"));
    }

    [Fact]
    public void LiveModelsDevPricingRanksByTheCatalogsOwnProviderId()
    {
        PricingMap pricing = ModelsDev("""
            {
                "aaa-filed-under-another-key": {"id": "moonshotai", "models": {"kimi-k2.6-nitro": {"cost": {"input": 3, "output": 4}}}},
                "302ai": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2}}}}
            }
            """, 1);
        Assert.True(Math.Abs(Exact(pricing, "kimi-k2.6-nitro").Input * 1e6 - 3.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingOrdersDetailTheWayGenerationDoes()
    {
        PricingMap pricing = ModelsDev("""
            {
                "302ai": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2, "cache_read": 0.1}}}},
                "openrouter": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2, "cache_write": 1.25}, "limit": {"context": 128000}}}}
            }
            """, 1);
        PricingRate entry = Exact(pricing, "kimi-k2.6-nitro");
        Assert.True(Math.Abs(entry.CacheRead!.Value * 1e6 - 0.1) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingDropsTheContextLimitOfAReplacedCatalog()
    {
        PricingMap pricing = ModelsDev("""
            {
                "302ai": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 1, "output": 2}, "limit": {"context": 128000}}}},
                "moonshotai": {"models": {"kimi-k2.6-nitro": {"cost": {"input": 3, "output": 4}}}}
            }
            """, 1);
        Assert.True(Math.Abs(Exact(pricing, "kimi-k2.6-nitro").Input * 1e6 - 3.0) < 1e-9);
        Assert.Null(pricing.Rows.Entries.Get("kimi-k2.6-nitro")?.ContextLimit);
    }

    [Fact]
    public void LiveModelsDevPricingResolvesDuplicateIdsInsideOneCatalogStably()
    {
        PricingMap pricing = ModelsDev("""
            {"moonshotai": {"models": {
                "b-alias": {"id": "shared-model", "cost": {"input": 9, "output": 9}},
                "a-alias": {"id": "shared-model", "cost": {"input": 1, "output": 2}}
            }}}
            """, 1);
        Assert.True(Math.Abs(Exact(pricing, "shared-model").Input * 1e6 - 1.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingMergesSpellingDuplicatesOntoOneEntry()
    {
        PricingMap pricing = ModelsDev("""
            {
                "llmgateway": {"models": {"grok-9-5": {"cost": {"input": 2, "output": 6}}}},
                "xai": {"models": {"grok-9.5": {"cost": {
                    "input": 2, "output": 6, "cache_read": 0.3,
                    "tiers": [{"input": 4, "output": 12, "cache_read": 0.6, "tier": {"type": "context", "size": 200000}}]
                }}}}
            }
            """, 1);
        Assert.Null(pricing.Rows.Get("grok-9-5"));
        Assert.Equal("grok-9.5", pricing.Explain(null, [("grok-9-5", MatchKind.Exact)])!.Value.RowKey);
        Assert.Equal(200_000UL, Exact(pricing, "grok-9.5").LongContext?.Threshold);
        Assert.Equal(200_000UL, pricing.Find("grok-9-5")!.Value.LongContext?.Threshold);
    }

    [Fact]
    public void LiveModelsDevPricingPrefersATieredCatalogWithinATrustTier()
    {
        PricingMap pricing = ModelsDev("""
            {
                "llmgateway": {"models": {"some-reseller-only-model": {"cost": {"input": 1, "output": 2, "cache_read": 0.1, "cache_write": 1.25}, "limit": {"context": 500000}}}},
                "venice": {"models": {"some-reseller-only-model": {"cost": {
                    "input": 1, "output": 2,
                    "tiers": [{"input": 2, "output": 4, "tier": {"type": "context", "size": 200000}}]
                }}}}
            }
            """, 1);
        Assert.Equal(200_000UL, Exact(pricing, "some-reseller-only-model").LongContext?.Threshold);
    }

    [Fact]
    public void LiveModelsDevPricingStoresAModelWithAnEmptyDeclaredIdByItsKey()
    {
        PricingMap pricing = ModelsDev("""{"moonshotai": {"models": {"kimi-k9": {"id": "", "cost": {"input": 3, "output": 15}}}}}""", 1);
        Assert.True(IsPriced(pricing, "kimi-k9"));
        Assert.False(IsPriced(pricing, ""));
    }

    [Fact]
    public void LiveModelsDevPricingOrdersSameIdCatalogsByTheirMapKey()
    {
        PricingMap pricing = ModelsDev("""
            {
                "zzz-alias": {"id": "some-gateway", "models": {"some-reseller-only-model": {"cost": {"input": 9, "output": 9}}}},
                "aaa-alias": {"id": "some-gateway", "models": {"some-reseller-only-model": {"cost": {"input": 1, "output": 2}}}}
            }
            """, 1);
        Assert.True(Math.Abs(Exact(pricing, "some-reseller-only-model").Input * 1e6 - 1.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingBreaksExactTiesBySourceKeyAcrossSameIdCatalogs()
    {
        PricingMap pricing = ModelsDev("""
            {
                "aaa-key": {"id": "some-gateway", "models": {"zz-spelling": {"id": "some-reseller-only-model", "cost": {"input": 9, "output": 9}}}},
                "zzz-key": {"id": "some-gateway", "models": {"aa-spelling": {"id": "some-reseller-only-model", "cost": {"input": 1, "output": 2}}}}
            }
            """, 1);
        Assert.True(Math.Abs(Exact(pricing, "some-reseller-only-model").Input * 1e6 - 1.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingSkipsFlatFeeCatalogs()
    {
        PricingMap pricing = ModelsDev("""
            {
                "kimi-for-coding": {"models": {"kimi-for-coding": {"cost": {"input": 0, "output": 0}}}},
                "moonshotai": {"models": {"kimi-k3": {"cost": {"input": 0, "output": 0}}}}
            }
            """, 0);
        Assert.False(IsPriced(pricing, "kimi-for-coding"));
        Assert.False(IsPriced(pricing, "kimi-k3"));
    }

    [Fact]
    public void LiveModelsDevPricingKeepsATierOutOfTheFuzzyLookup()
    {
        PricingMap pricing = ModelsDev("""
            {"moonshotai": {"models": {
                "kimi-k2.7-code": {"cost": {"input": 1, "output": 2}},
                "kimi-k2.7-code-highspeed": {"cost": {"input": 9, "output": 9}}
            }}}
            """, 2);
        Assert.True(Math.Abs(pricing.Find("kimi-k2-7-code")!.Value.Input * 1e6 - 1.0) < 1e-9);
        Assert.True(Math.Abs(pricing.Find("kimi-k2.7-code-highspeed")!.Value.Input * 1e6 - 9.0) < 1e-9);
    }

    [Fact]
    public void LiveModelsDevPricingMarksARegionalAliasOfAModelExactOnly()
    {
        PricingMap pricing = ModelsDev("""{"google-vertex-anthropic": {"models": {"claude-opus-5@eu": {"cost": {"input": 9, "output": 9}}}}}""", 1);
        Assert.True(pricing.Rows.Entries.Get("claude-opus-5@eu")?.ExactOnly);
    }

    [Fact]
    public void LiveModelsDevPricingKeepsAnUnversionedIdOutOfTheFuzzyLookup()
    {
        PricingMap pricing = ModelsDev("""{"moonshotai": {"models": {"auto": {"cost": {"input": 1, "output": 2}}}}}""", 1);
        Assert.True(IsPriced(pricing, "auto"));
        Assert.Null(pricing.Find("codex-auto-review"));
        Assert.Null(pricing.ContextLimit("codex-auto-review"));
    }

    [Fact]
    public void OfflineResolvesModelsOnlyInEmbeddedModelsDev()
    {
        PricingMap offline = PricingMap.LoadEmbedded();
        var primary = new PricingMap();
        primary.LoadJson(EmbeddedSources.FilteredLiteLlmJson());
        primary.PutBuiltinPricing();
        string model = PricingMap.EmbeddedModelsDevPricing().Rows.Matches().Select(found => found.Key)
            .First(key => primary.Find(key) == null);
        Assert.NotNull(offline.Find(model));
        Assert.Null(new PricingMap().Find(model));
    }

    [Fact]
    public void OfflinePricesNewAnthropicModelFromEmbeddedModelsDev()
    {
        Assert.NotNull(PricingMap.EmbeddedModelsDevPricing().FindEntry("claude-fable-5-1", MatchKind.Fuzzy));
        Assert.NotNull(PricingMap.LoadEmbedded().Find("claude-fable-5-1"));
    }

    [Fact]
    public void AuthoritativeRowsKeepTheEmbeddedTierAfterALiveModelsDevLoad()
    {
        PricingMap primary = Json("""{"gpt-5.5":{"litellm_provider":"openai","input_cost_per_token":6e-6,"output_cost_per_token":31e-6}}""");
        PricingMap live = ModelsDev("""
            {
                "live-only":{"cost":{"input":7,"output":9}},
                "gpt-5.5":{"cost":{"input":16,"output":31,"tiers":[{"input":20,"tier":{"type":"context","size":240000}}]}}
            }
            """, 2);
        PricingMap pricing = Layered(primary, PricingMap.EmbeddedModelsDevPricing());
        Assert.Equal(7e-6, pricing.FindWithLive("live-only", () => live)!.Value.Input);
        PricingRate found = pricing.Find("gpt-5.5")!.Value;
        Assert.Equal(6e-6, found.Input);
        LongContext tier = found.LongContext!.Value;
        Assert.Equal(272_000UL, tier.Threshold);
        Assert.Equal(10e-6, tier.Rates.Input);
    }
}
