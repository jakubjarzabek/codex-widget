using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/overrides.rs. The assertions about the lazily built folded indexes being cold
// (`rows.folded_indexes.get().is_none()`) are Rust implementation details with no counterpart here and are dropped.
public class OverridesTests
{
    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    private static void Apply(PricingMap map, params (string Key, PricingOverride Value)[] items) =>
        map.ApplyOverrides(items.Select(item => new KeyValuePair<string, PricingOverride>(item.Key, item.Value)));

    private static PricingMap Json(string json, int? expected = null)
    {
        var map = new PricingMap();
        int loaded = map.LoadJson(json);
        if (expected is { } count)
        {
            Assert.Equal(count, loaded);
        }
        return map;
    }

    private static PricingRate Base(double input, double output, double? create = null, double? read = null, LongContext? longContext = null, double fast = 1.0) =>
        PricingRate.Empty with { Input = input, Output = output, CacheCreate = create, CacheRead = read, LongContext = longContext, FastMultiplier = fast };

    [Fact]
    public void UserOverrideDetectionResolvesConfiguredModelAliases()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-model", "custom-model"));
        var pricing = new PricingMap();
        Apply(pricing, ("custom-model", new PricingOverride { InputCostPerToken = 0.001 }));
        Assert.True(pricing.HasUserOverride("custom-model"));
        Assert.True(pricing.HasUserOverride("private-model"));
        Assert.False(pricing.HasUserOverride("unrelated-model"));
    }

    [Fact]
    public void FullOverrideCreatesNewModel()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("custom-model", new PricingOverride
        {
            InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6, CacheCreationInputTokenCost = 3e-6,
            CacheReadInputTokenCost = 4e-7, FastMultiplier = 2.0, MaxInputTokens = 123_456,
        }));
        PricingRate entry = F(pricing, "custom-model");
        Assert.Equal(1e-6, entry.Input);
        Assert.Equal(2e-6, entry.Output);
        Assert.Equal(3e-6, entry.CacheCreate);
        Assert.Equal(4e-7, entry.CacheRead);
        Assert.Equal(2.0, entry.FastMultiplier);
        Assert.Equal(123_456UL, pricing.ContextLimit("custom-model"));
    }

    [Fact]
    public void CaseInsensitiveOverridePricesACustomModel()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("GLM-Custom", new PricingOverride { InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6 }));
        PricingRate entry = F(pricing, "glm-custom");
        Assert.Equal((1e-6, 2e-6), (entry.Input, entry.Output));
    }

    [Fact]
    public void CaseInsensitiveOverrideWinsOverAnExactCatalogueMatch()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("claude-sonnet-4-5", Base(3e-6, 15e-6));
        Apply(pricing, ("Claude-Sonnet-4-5", new PricingOverride { InputCostPerToken = 2e-6, OutputCostPerToken = 10e-6 }));
        PricingRate entry = F(pricing, "claude-sonnet-4-5");
        Assert.Equal((2e-6, 10e-6), (entry.Input, entry.Output));
    }

    [Fact]
    public void CaseInsensitivePartialOverrideInheritsCatalogueRates()
    {
        foreach ((string catalogue, string key) in new[] { ("claude-sonnet-4-5", "Claude-Sonnet-4-5"), ("Claude-Sonnet-4-5", "claude-sonnet-4-5") })
        {
            var pricing = new PricingMap();
            pricing.InsertTestPricing(catalogue, Base(3e-6, 15e-6));
            Apply(pricing, (key, new PricingOverride { InputCostPerToken = 2e-6 }));
            PricingRate entry = F(pricing, "claude-sonnet-4-5");
            Assert.Equal((2e-6, 15e-6), (entry.Input, entry.Output));
        }
    }

    [Fact]
    public void ExactCaseWinsWhenOverridesDifferOnlyByCase()
    {
        var pricing = new PricingMap();
        Apply(pricing,
            ("GLM-Custom", new PricingOverride { InputCostPerToken = 1e-6, OutputCostPerToken = 3e-6 }),
            ("glm-custom", new PricingOverride { InputCostPerToken = 2e-6, OutputCostPerToken = 4e-6 }));
        foreach ((string model, double input, double output) in new[] { ("Glm-Custom", 1e-6, 3e-6), ("GLM-Custom", 1e-6, 3e-6), ("glm-custom", 2e-6, 4e-6) })
        {
            PricingRate entry = F(pricing, model);
            Assert.Equal((input, output), (entry.Input, entry.Output));
        }
    }

    [Fact]
    public void UnknownOverrideKeepsLiveFoldedIndexesCold()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("Existing", PricingRate.Empty);
        var secondary = new PricingMap();
        secondary.InsertTestPricing("Different", PricingRate.Empty);
        pricing.ModelsDev = secondary.Rows;
        Apply(pricing, ("brand-new-model", new PricingOverride { InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6 }));
        PricingRate entry = F(pricing, "brand-new-model");
        Assert.Equal((1e-6, 2e-6), (entry.Input, entry.Output));
    }

    [Fact]
    public void PiLabeledOverrideMatchesAcrossCase()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("[pi] GLM-Custom", new PricingOverride { InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6 }));
        var model = AgentModel.New("pi", "glm-custom");
        PricingRate entry = pricing.ResolveAt(model.Display, model.Candidates(), null)!.Value.Rates;
        Assert.Equal((1e-6, 2e-6), (entry.Input, entry.Output));
        Assert.Null(pricing.Find("glm-custom"));
    }

    [Fact]
    public void PiExactBareOverrideBeatsFoldedLabeledOverride()
    {
        var pricing = new PricingMap();
        Apply(pricing,
            ("GLM-Custom", new PricingOverride { InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6 }),
            ("[pi] glm-custom", new PricingOverride { InputCostPerToken = 3e-6, OutputCostPerToken = 4e-6 }));
        var model = AgentModel.New("pi", "GLM-Custom");
        PricingRate entry = pricing.ResolveAt(model.Display, model.Candidates(), null)!.Value.Rates;
        Assert.Equal((1e-6, 2e-6), (entry.Input, entry.Output));
    }

    [Fact]
    public void OverrideOnlyOpenAiModelsChargeCacheWritesAtInputRate()
    {
        foreach (string model in new[] { "gpt-5.5-private", "[pi] gpt-5.5-private" })
        {
            var pricing = new PricingMap();
            Apply(pricing, (model, new PricingOverride { InputCostPerToken = 1e-6 }));
            PricingRate entry = F(pricing, model);
            Assert.Equal(1e-6, entry.CacheCreationRate());
            Assert.Equal(1e-6, entry.OneHourCacheCreationRate());
        }
    }

    [Fact]
    public void ExactOverrideWinsOverGpt56Alias()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate sol = F(pricing, "gpt-5.6-sol");
        Apply(pricing, ("gpt-5.6", new PricingOverride { InputCostPerToken = 42e-6, MaxInputTokens = 654_321 }));
        PricingRate entry = F(pricing, "gpt-5.6");
        Assert.Equal(42e-6, entry.Input);
        Assert.Equal(sol.Output, entry.Output);
        Assert.Equal(sol.CacheCreate, entry.CacheCreate);
        Assert.Equal(sol.CacheRead, entry.CacheRead);
        Assert.Null(entry.LongContext);
        Assert.Equal(sol.FastMultiplier, entry.FastMultiplier);
        Assert.Equal(654_321UL, pricing.ContextLimit("gpt-5.6"));
    }

    [Fact]
    public void PartialOverridePreservesExistingFields()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("existing", Base(10e-6, 20e-6, 30e-6, 40e-6,
            new LongContextRates { Input = 15e-6 }.Marginal(), 1.5));
        Apply(pricing, ("existing", new PricingOverride { InputCostPerToken = 99e-6, FlexMultiplier = 0.5 }));
        PricingRate entry = F(pricing, "existing");
        Assert.Equal(99e-6, entry.Input);
        Assert.Equal(20e-6, entry.Output);
        Assert.Equal(30e-6, entry.CacheCreate);
        Assert.Equal(40e-6, entry.CacheRead);
        Assert.Null(entry.LongContext);
        Assert.Equal(1.5, entry.FastMultiplier);
        Assert.Equal(0.5, entry.FlexMultiplier);
    }

    [Fact]
    public void OverrideWithoutCacheReadKeepsItAbsent()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("new-model", new PricingOverride { InputCostPerToken = 1e-6 }));
        Assert.Null(F(pricing, "new-model").CacheRead);
    }

    [Fact]
    public void OverrideWithZeroCacheReadPreservesZero()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("new-model", new PricingOverride { CacheReadInputTokenCost = 0.0 }));
        Assert.Equal(0.0, F(pricing, "new-model").CacheRead);
    }

    [Fact]
    public void MaxInputTokensWritesContextLimits()
    {
        var pricing = new PricingMap();
        Apply(pricing, ("with-limit", new PricingOverride { MaxInputTokens = 2_000_000 }));
        Assert.Equal(2_000_000UL, pricing.ContextLimit("with-limit"));
    }

    [Fact]
    public void MissingMaxInputTokensDoesNotClobberExistingLimit()
    {
        var pricing = new PricingMap();
        pricing.InsertTestLimit("model", 500_000);
        Apply(pricing, ("model", new PricingOverride { InputCostPerToken = 1e-6 }));
        Assert.Equal(500_000UL, pricing.ContextLimit("model"));
    }

    [Fact]
    public void InputOverrideRecomputesAbsentCacheRatesAndDropsPublishedTiers()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("claude-model", Base(3e-6, 15e-6, longContext:
            new LongContextRates { CacheCreate = 4.6875e-6, CacheRead = 3.75e-7 }.Marginal()));
        Apply(pricing, ("claude-model", new PricingOverride { InputCostPerToken = 2e-6 }));
        PricingRate entry = F(pricing, "claude-model");
        Assert.Equal(2e-6, entry.Input);
        Assert.Equal(15e-6, entry.Output);
        Assert.Null(entry.CacheCreate);
        Assert.True(Math.Abs(entry.CacheCreationRate() - 2.5e-6) < 1e-15);
        Assert.Null(entry.CacheRead);
        Assert.True(Math.Abs(entry.CacheReadRateAt(entry.Input) - 2e-7) < 1e-15);
        Assert.Null(entry.LongContext);
    }

    [Fact]
    public void InputOverrideDoesNotScaleZeroCache()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("no-cache-model", Base(5e-6, 10e-6, 0.0, 0.0));
        Apply(pricing, ("no-cache-model", new PricingOverride { InputCostPerToken = 2e-6 }));
        PricingRate entry = F(pricing, "no-cache-model");
        Assert.Equal(0.0, entry.CacheCreate);
        Assert.Equal(0.0, entry.CacheRead);
    }

    [Fact]
    public void ExplicitCacheOverrideReplacesTheDefault()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("model", Base(3e-6, 15e-6));
        Apply(pricing, ("model", new PricingOverride { InputCostPerToken = 2e-6, CacheReadInputTokenCost = 5e-7 }));
        PricingRate entry = F(pricing, "model");
        Assert.Equal(2e-6, entry.Input);
        Assert.Equal(5e-7, entry.CacheRead);
        Assert.Null(entry.CacheCreate);
        Assert.True(Math.Abs(entry.CacheCreationRate() - 2.5e-6) < 1e-15);
    }

    [Fact]
    public void OverrideAnswersTheModelIdBehindALabelPath()
    {
        PricingMap embedded = PricingMap.LoadEmbedded();
        PricingMap live = PricingMap.LoadEmbedded();
        live.RefreshLiteLlm(load => load("""
            {
                "xai/grok-4.3": {"litellm_provider":"xai","input_cost_per_token":1.25e-6,"output_cost_per_token":2.5e-6},
                "gemini/gemini-2.5-pro": {"litellm_provider":"gemini","input_cost_per_token":1.25e-6,"output_cost_per_token":1e-5},
                "hostx/acme-1": {"litellm_provider":"hostx","input_cost_per_token":3e-6,"output_cost_per_token":4e-6}
            }
            """));
        PricingOverride At(double rate) => new() { InputCostPerToken = rate, OutputCostPerToken = rate };
        (string, PricingOverride)[] overrides = new[] { "grok-4.3", "gemini-2.5-pro", "acme-1" }.Select(key => (key, At(50e-6))).ToArray();
        foreach (PricingMap baseMap in new[] { embedded, live })
        {
            PricingMap pricing = baseMap.WithOverrides(overrides);
            foreach (string label in new[] { "xai/grok-4.3", "openrouter/xai/grok-4.3", "gemini/gemini-2.5-pro", "hostx/acme-1" })
            {
                var found = pricing.Explain(label, [(label, MatchKind.Fuzzy)])!.Value;
                Assert.Equal(HitKind.ReportedOverride, found.Step);
                PricingRate rate = F(pricing, label);
                Assert.Equal((50e-6, 50e-6), (rate.Input, rate.Output));
                Assert.True(pricing.HasUserOverride(label), label);
            }
            Assert.False(pricing.HasUserOverride("hostx/acme-1-flash"));
            PricingMap specific = baseMap.WithOverrides(overrides.Append(("hostx/acme-1", At(7e-6))).ToArray());
            PricingRate specificRate = F(specific, "hostx/acme-1");
            Assert.Equal((7e-6, 7e-6), (specificRate.Input, specificRate.Output));
        }
    }

    [Fact]
    public void OverrideCompetesInTheFuzzyPoolUnderTheShadowedKey()
    {
        PricingMap primary = Json("""
            {
                "openai/acme-9": {"litellm_provider":"openai","input_cost_per_token":1e-6,"output_cost_per_token":1e-6},
                "acme-9-low": {"litellm_provider":"host","input_cost_per_token":2e-6,"output_cost_per_token":2e-6}
            }
            """, 2);
        PricingMap pricing = primary.WithOverrides(("acme-9", new PricingOverride { InputCostPerToken = 50e-6, OutputCostPerToken = 50e-6 }));
        string label = "openai/acme-9-low-high";
        var found = pricing.Explain(label, [(label, MatchKind.Fuzzy)])!.Value;
        Assert.Equal((HitKind.AuthoritativeFuzzy, "acme-9"), (found.Step, found.RowKey));
        PricingRate rate = F(pricing, label);
        Assert.Equal((50e-6, 50e-6), (rate.Input, rate.Output));
    }

    [Fact]
    public void ProviderCandidatesCannotBypassAReportedOverride()
    {
        PricingMap primary = Json("""{"vendor/sample-4.7": {"input_cost_per_token": 2, "output_cost_per_token": 3}}""");
        PricingMap pricing = primary.WithOverrides(("sample.4-7", new PricingOverride { InputCostPerToken = 5.0, OutputCostPerToken = 6.0 }));
        PricingRate entry = pricing.ResolveAt("sample-4.7",
            [("vendor/sample-4.7", MatchKind.Exact), ("sample-4.7", MatchKind.Fuzzy)], null)!.Value.Rates;
        Assert.Equal((5.0, 6.0), (entry.Input, entry.Output));
    }

    [Fact]
    public void InputOverrideMovesDefaultWritesOnCuratedLoadedModels()
    {
        foreach ((string model, double expected) in new[] { ("gpt-5", 2e-6), ("moonshot/kimi-k2.5", 2.5e-6) })
        {
            var pricing = new PricingMap();
            pricing.LoadJson("{\"" + model + "\": {\"input_cost_per_token\": 0.00000125, \"output_cost_per_token\": 0.00001, \"litellm_provider\": \""
                + (model.StartsWith("gpt-", StringComparison.Ordinal) ? "openai" : "moonshot") + "\"}}");
            pricing.PutBuiltinPricing();
            PricingMap overridden = pricing.WithOverrides((model, new PricingOverride { InputCostPerToken = 2e-6 }));
            PricingRate price = F(overridden, model);
            Assert.Null(price.CacheCreate);
            Assert.True(Math.Abs(price.CacheCreationRate() - expected) < 1e-15, model);
        }
    }

    [Fact]
    public void ResolverTableOverrideInheritsFromTheSelectedLiveCatalogue()
    {
        var embedded = new PricingMap();
        embedded.LoadModelsDevJsonMissing("""{"sample-only":{"cost":{"input":1,"output":2},"limit":{"context":120000}}}""");
        var live = new PricingMap();
        live.LoadModelsDevJsonMissing("""{"sample-only":{"cost":{"input":8,"output":13,"tiers":[{"input":17,"tier":{"type":"context","size":200000}}]},"limit":{"context":300000}}}""");
        PricingMap map = Layered(new PricingMap(), embedded).WithOverrides(("sample-only", new PricingOverride { InputCostPerToken = 5e-6 }));
        int attempts = 0;
        Func<PricingMap?> load = () =>
        {
            attempts++;
            return live;
        };
        Assert.Equal(0, attempts);
        PricingRate rate = map.FindWithLive("sample-only", load)!.Value;
        Assert.Equal(5e-6, rate.Input);
        Assert.True(Math.Abs(rate.Output - 13e-6) < 1e-12);
        Assert.Null(rate.LongContext);
        Assert.Equal(300_000UL, map.ContextLimit("sample-only"));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void FuzzyOverrideUsesTheLiveExactOnlyFlag()
    {
        PricingMap primary = Json("""{"host/sample": {"litellm_provider":"openai","input_cost_per_token":1,"output_cost_per_token":2}}""", 1);
        var embedded = new PricingMap();
        var live = new PricingMap();
        Assert.Equal(1, embedded.LoadModelsDevJsonMissing("""{"host/sample":{"cost":{"input":3,"output":4}}}"""));
        Assert.Equal(1, live.LoadModelsDevJsonMissing("""{"host/sample":{"cost":{"input":5,"output":6},"exactOnly":true}}"""));
        PricingMap map = Layered(primary, embedded).WithOverrides(("host/sample", new PricingOverride { InputCostPerToken = 8.0 }));
        int attempts = 0;
        Func<PricingMap?> load = () =>
        {
            attempts++;
            return live;
        };
        Assert.Equal(8.0, map.FindWithLive("host/sample", load)!.Value.Input);
        Assert.Equal(0, attempts);
        Assert.Null(map.FindWithLive("sample", load));
        Assert.Equal(1, attempts);
        Assert.True(map.Overrides.Resolved(0)!.Value.Row.ExactOnly);
        Assert.Equal(8.0, map.FindWithLive("host/sample", load)!.Value.Input);
    }

    [Fact]
    public void ResolverTableOverrideStandsInForTheQualifiedVendorRow()
    {
        PricingMap baseMap = Json("""
            {
                "sample-4.7": {"litellm_provider":"zai","input_cost_per_token":1,"output_cost_per_token":2,"max_input_tokens":120000,"input_cost_per_token_above_200k_tokens":5},
                "zai/sample-4.7": {"litellm_provider":"zai","input_cost_per_token":3,"output_cost_per_token":4,"max_input_tokens":90000}
            }
            """);
        PricingMap map = baseMap.WithOverrides(("sample-4-7", new PricingOverride { InputCostPerToken = 50.0 }));
        foreach (string model in new[] { "sample-4.7", "sample@4-7", "zai/sample-4.7", "reseller/zai/sample-4.7" })
        {
            PricingRate rate = map.Find(model) ?? throw new Xunit.Sdk.XunitException(model);
            Assert.Equal((50.0, 2.0), (rate.Input, rate.Output));
            Assert.Null(rate.LongContext);
            Assert.Equal(120_000UL, map.ContextLimit(model));
        }
    }

    [Fact]
    public void OverridesRetainTheModelsDevExactOnlyBoundary()
    {
        PricingMap primary = Json("""{"sample": {"input_cost_per_token": 1, "output_cost_per_token": 2}}""");
        var embedded = new PricingMap();
        embedded.LoadModelsDevJsonMissing("""{"sample-premium": {"exactOnly": true, "cost": {"input": 3000000, "output": 4000000}}}""");
        PricingMap pricing = Layered(primary, embedded);
        pricing.EnableModelsDevFallback = false;
        PricingMap overridden = pricing.WithOverrides(("sample-premium", new PricingOverride { InputCostPerToken = 5.0 }));
        Assert.Equal(5.0, F(overridden, "sample-premium").Input);
        Assert.Equal(5.0, F(overridden, "sample-premium-20260101").Input);
    }

    [Fact]
    public void LoadingWithOverridesKeepsTheSharedBaseUnchanged()
    {
        PricingMap pricing = OfflineWithOverrides(("gpt-5", new PricingOverride { InputCostPerToken = 42e-6 }));
        PricingMap baseMap = PricingMap.Load(CodexUsage.PricingMode.Offline);
        Assert.Equal(42e-6, F(pricing, "gpt-5").Input);
        Assert.NotEqual(42e-6, F(baseMap, "gpt-5").Input);
    }

    [Fact]
    public void OneHourCacheOverrideReplacesThePublishedRate()
    {
        string model = "claude-sonnet-4-20250514";
        foreach (double rate in new[] { 0.0, 7e-6 })
        {
            PricingMap pricing = OfflineWithOverrides((model, new PricingOverride { CacheCreationInputTokenCostAbove1hr = rate }));
            Assert.Equal(rate, F(pricing, model).CacheCreate1h);
        }
    }

    [Fact]
    public void KeepsPublishedSpeedMultipliersForUserPriceOverrides()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-sol", "gpt-6.1-sol"), ("private-dated-sol", "gpt-6.1-sol-2026-09-24"));
        var overrideValue = new PricingOverride { InputCostPerToken = 3e-6 };
        PricingRate sol = F(PricingMap.LoadEmbedded(), "gpt-6.1-sol");
        foreach (string model in new[] { "gpt-6.1-sol-2026-09-24", "private-dated-sol", "private-sol" })
        {
            PricingRate overridden = F(OfflineWithOverrides((model, overrideValue)), model);
            Assert.Equal(3e-6, overridden.Input);
            Assert.Equal(2.0, overridden.FastMultiplier);
            Assert.Equal(6.0, overridden.UltrafastMultiplier);
            Assert.Equal(0.5, overridden.FlexMultiplier);
        }
        Assert.Equal(sol.Output, F(OfflineWithOverrides(("private-sol", overrideValue)), "private-sol").Output);
    }

    [Fact]
    public void AliasCycleOverridesBuildOnTheSnapshotNotOnEachOther()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("cycle-a", "cycle-b"), ("cycle-b", "cycle-a"), ("into-cycle", "cycle-b"));
        PricingMap pricing = OfflineWithOverrides(
            ("cycle-a", new PricingOverride { InputCostPerToken = 4e-6 }),
            ("cycle-b", new PricingOverride { OutputCostPerToken = 9e-6 }),
            ("into-cycle", new PricingOverride { CacheReadInputTokenCost = 1e-7 }));
        PricingRate cycleA = pricing.ResolveAt(null, [("cycle-a", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((4e-6, 0.0), (cycleA.Input, cycleA.Output));
        PricingRate cycleB = pricing.ResolveAt(null, [("cycle-b", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((0.0, 9e-6), (cycleB.Input, cycleB.Output));
        PricingRate intoCycle = pricing.ResolveAt(null, [("into-cycle", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((0.0, 9e-6, (double?)1e-7), (intoCycle.Input, intoCycle.Output, intoCycle.CacheRead));
    }

    [Fact]
    public void AppliesTargetOverridesBeforeAliasesThatSortFirst()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(
            ("a-private-sol", "gpt-6.1-sol"), ("cycle-a", "cycle-b"), ("cycle-b", "cycle-a"), ("a-into-cycle", "cycle-a"));
        var target = new PricingOverride { InputCostPerToken = 3e-6, OutputCostPerToken = 7e-6 };
        var alias = new PricingOverride { InputCostPerToken = 5e-6 };
        var cycle = new PricingOverride { InputCostPerToken = 4e-6, OutputCostPerToken = 9e-6 };
        PricingMap pricing = OfflineWithOverrides(("a-private-sol", alias), ("gpt-6.1-sol", target), ("cycle-a", cycle), ("cycle-b", cycle), ("a-into-cycle", alias));
        PricingRate aliasRates = F(pricing, "a-private-sol");
        Assert.Equal(5e-6, aliasRates.Input);
        Assert.Equal(7e-6, aliasRates.Output);
        Assert.Equal(4e-6, F(pricing, "cycle-a").Input);
        Assert.Equal(4e-6, F(pricing, "cycle-b").Input);
        PricingRate intoCycle = F(pricing, "a-into-cycle");
        Assert.Equal(5e-6, intoCycle.Input);
        Assert.Equal(9e-6, intoCycle.Output);
    }

    [Fact]
    public void LayeredOverrideInheritsFoldedParentBeforeExactCatalogue()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("child-x", "existing"));
        var pricing = new PricingMap();
        pricing.InsertTestPricing("existing", PricingRate.Empty with { Output = 20e-6 });
        Apply(pricing,
            ("Existing", new PricingOverride { OutputCostPerToken = 99e-6 }),
            ("child-x", new PricingOverride { InputCostPerToken = 5e-6 }));
        PricingRate child = F(pricing, "child-x");
        Assert.Equal((5e-6, 99e-6), (child.Input, child.Output));
    }

    [Fact]
    public void OverridesWithTheSameIdentityMergeFields()
    {
        PricingMap pricing = new PricingMap().WithOverrides(
            ("k-1.5", new PricingOverride { InputCostPerToken = 10e-6 }),
            ("k-1-5", new PricingOverride { OutputCostPerToken = 20e-6 }));
        foreach (string model in new[] { "k-1.5", "k-1-5" })
        {
            PricingRate p = F(pricing, model);
            Assert.Equal((10e-6, 20e-6), (p.Input, p.Output));
        }
    }

    [Fact]
    public void RespelledOverrideAppliesToTheModelsDevExactOnlyRow()
    {
        string original = "kimi-k2.7-code-highspeed";
        string key = "kimi-k2-7-code-highspeed";
        PricingRate baseline = PricingMap.LoadEmbedded().ResolveAt(null, [(original, MatchKind.Exact)], null)!.Value.Rates;
        PricingMap pricing = OfflineWithOverrides((key, new PricingOverride { InputCostPerToken = 7e-6 }));
        foreach (PricingRate? resolved in new[] { pricing.Find(original), pricing.ResolveAt(null, [(original, MatchKind.Exact)], null)?.Rates })
        {
            Assert.Equal(7e-6, resolved!.Value.Input);
            Assert.Equal(baseline.Output, resolved.Value.Output);
            Assert.Equal(baseline.CacheRead, resolved.Value.CacheRead);
        }
        Assert.Equal(7e-6, pricing.ResolveAt(null, [(key, MatchKind.Exact)], null)!.Value.Rates.Input);
    }

    [Fact]
    public void AFamilyThinkingRuleMatchesAnOverrideSpelledWithEitherSeparator()
    {
        foreach (string key in new[] { "proxy/qwen3.5-plus", "proxy/qwen3-5-plus" })
        {
            var pricing = new PricingMap();
            Apply(pricing, (key, new PricingOverride { InputCostPerToken = 7e-6, OutputCostPerToken = 8e-6 }));
            foreach (string model in new[] { "proxy/qwen3.5-plus-thinking", "proxy/qwen3-5-plus-thinking" })
            {
                PricingRate found = pricing.Find(model) ?? throw new Xunit.Sdk.XunitException(key + ": " + model);
                Assert.Equal((7e-6, 8e-6), (found.Input, found.Output));
            }
        }
    }

    [Fact]
    public void AGoogleSpelledOverrideInheritsTheGeminiRowLikeItsVendorSpelling()
    {
        PricingMap baseMap = PricingMap.LoadEmbedded();
        (double, double) Inherited(string key)
        {
            PricingRate found = F(baseMap.WithOverrides((key, new PricingOverride { InputCostPerToken = 50e-6 })), key);
            return (found.Output, found.CacheReadRateAt(found.Input));
        }
        (double, double) vendor = Inherited("gemini/gemini-2.5-pro");
        Assert.Equal(10e-6, vendor.Item1);
        Assert.Equal(vendor, Inherited("google/gemini-2.5-pro"));
    }

    private static PricingMap TieredTestPricing()
    {
        var pricing = new PricingMap();
        LongContext? tier = new LongContextRates { Input = 0.5e-6, Output = 1e-6, CacheRead = 0.1e-6 }.Marginal();
        pricing.InsertTestPricing("tiered", Base(1e-6, 2e-6, longContext: tier!.Value with { Threshold = 32_000 }));
        return pricing;
    }

    [Fact]
    public void ABaseRateOnlyOverrideIsThePriceAtEveryContextSize()
    {
        PricingMap pricing = TieredTestPricing();
        Apply(pricing, ("tiered", new PricingOverride { InputCostPerToken = 50e-6, OutputCostPerToken = 50e-6 }));
        PricingRate entry = F(pricing, "tiered");
        Assert.Equal((50e-6, 50e-6), (entry.Input, entry.Output));
        Assert.Null(entry.LongContext);
    }

    [Fact]
    public void AnOverrideTierHoldsOnlyTheAboveThresholdRatesItSpellsOut()
    {
        PricingMap pricing = TieredTestPricing();
        Apply(pricing, ("tiered", new PricingOverride { InputCostPerToken = 50e-6, OutputCostPerToken = 50e-6, InputCostPerTokenAbove200kTokens = 80e-6 }));
        LongContext tier = F(pricing, "tiered").LongContext!.Value;
        Assert.Equal(32_000UL, tier.Threshold);
        Assert.Equal(((double?)80e-6, (double?)null, (double?)null), (tier.Rates.Input, tier.Rates.Output, tier.Rates.CacheRead));
    }

    [Fact]
    public void AnOverrideTierBillsOmittedOneHourWritesAtTheBaseOneHourRate()
    {
        PricingMap pricing = TieredTestPricing();
        Apply(pricing, ("tiered", new PricingOverride { CacheCreationInputTokenCostAbove1hr = 0.0, InputCostPerTokenAbove200kTokens = 2e-6 }));
        Assert.Equal(0.0, F(pricing, "tiered").OneHourCacheCreationRateAbove200k());
    }

    [Fact]
    public void AnOverrideWithoutTokenRatesKeepsThePublishedTier()
    {
        PricingMap pricing = TieredTestPricing();
        Apply(pricing, ("tiered", new PricingOverride { MaxInputTokens = 500_000 }));
        LongContextRates rates = F(pricing, "tiered").LongContext!.Value.Rates;
        Assert.Equal(((double?)0.5e-6, (double?)1e-6), (rates.Input, rates.Output));
    }

    [Fact]
    public void ABareOverrideCoversHostQualifiedLabelsWithTheirOwnCatalogueRate()
    {
        PricingMap embedded = PricingMap.LoadEmbedded();
        var rates = new PricingOverride { InputCostPerToken = 50e-6, OutputCostPerToken = 50e-6 };
        foreach ((string key, string label) in new[] { ("gpt-5.5", "azure/gpt-5.5"), ("glm-4.7", "zai/glm-4.7") })
        {
            PricingRate published = F(embedded, label);
            Assert.NotEqual((50e-6, 50e-6), (published.Input, published.Output));
            PricingRate rate = F(embedded.WithOverrides((key, rates)), label);
            Assert.Equal((50e-6, 50e-6), (rate.Input, rate.Output));
        }
    }

    [Fact]
    public void ALayeredOverrideKeepsTheAboveThresholdRatesItsParentSpellsOut()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("tiered-child", "tiered"));
        PricingMap pricing = TieredTestPricing();
        Apply(pricing,
            ("tiered", new PricingOverride { InputCostPerToken = 50e-6, InputCostPerTokenAbove200kTokens = 80e-6 }),
            ("tiered-child", new PricingOverride { InputCostPerToken = 60e-6 }));
        PricingRate entry = F(pricing, "tiered-child");
        Assert.Equal(60e-6, entry.Input);
        LongContext tier = entry.LongContext!.Value;
        Assert.Equal((32_000UL, (double?)80e-6), (tier.Threshold, tier.Rates.Input));
    }

    [Fact]
    public void ALayeredOverrideTierOnAnUntieredParentUsesThePublishedThreshold()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("tiered-child", "tiered"));
        PricingMap pricing = TieredTestPricing();
        Apply(pricing,
            ("tiered", new PricingOverride { InputCostPerToken = 50e-6 }),
            ("tiered-child", new PricingOverride { InputCostPerToken = 60e-6, InputCostPerTokenAbove200kTokens = 80e-6 }));
        Assert.Null(F(pricing, "tiered").LongContext);
        PricingRate entry = F(pricing, "tiered-child");
        Assert.Equal(60e-6, entry.Input);
        LongContext tier = entry.LongContext!.Value;
        Assert.Equal((32_000UL, (double?)80e-6), (tier.Threshold, tier.Rates.Input));
    }

    [Fact]
    public void AFullLabelOverrideWinsOverTheBareKey()
    {
        PricingMap embedded = PricingMap.LoadEmbedded();
        PricingOverride At(double rate) => new() { InputCostPerToken = rate, OutputCostPerToken = rate };
        PricingMap pricing = embedded.WithOverrides(("gpt-5.5", At(50e-6)), ("azure/gpt-5.5", At(7e-6)));
        PricingRate host = F(pricing, "azure/gpt-5.5");
        Assert.Equal((7e-6, 7e-6), (host.Input, host.Output));
        PricingRate direct = F(pricing, "gpt-5.5");
        Assert.Equal((50e-6, 50e-6), (direct.Input, direct.Output));
    }

    // ---- additions for Phase 4 ----

    [Fact]
    public void AgentScopedCodexKeysNeverAffectTheCodexAdapterLookups()
    {
        // The Codex adapter calls pricing_identity / find_handle with the unlabeled logged id (adapters/codex/src/aggregate/accumulate.rs:34,
        // report.rs:86). AgentModel / overriding_candidate (resolve.rs:42-77) build the "[agent] model" display label and are used only by
        // the pi and openclaw adapters; a label key matches only the exact label (or its case-fold), which Codex never logs.
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides(("[codex] gpt-5.5", new PricingOverride { InputCostPerToken = 99e-6 }));
        Assert.Equal(5e-6, pricing.FindHandle("gpt-5.5")!.Value.WithRatesAt(null).Input);
        Assert.Equal("gpt-5.5", pricing.PricingIdentity("gpt-5.5").Name);
        Assert.False(pricing.HasUserOverride("gpt-5.5"));
        // ...whereas the labelled string itself resolves to the override (this is how pi / openclaw reach it).
        Assert.Equal(99e-6, pricing.FindHandle("[codex] gpt-5.5")!.Value.WithRatesAt(null).Input);
    }
}
