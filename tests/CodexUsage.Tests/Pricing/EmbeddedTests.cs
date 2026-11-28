using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/embedded.rs (the behavioural tests; the tests about the binary table encoding are skipped).
public class EmbeddedTests
{
    private const string TableSkip = "Tests the binary pricing-table decode / cold-table internals of embedded.rs/table.rs, which the port replaces by building the same rows at runtime (embedded.rs";

    [Fact(Skip = TableSkip + ":40 lookup_decodes_only_matching_embedded_rows)")]
    public void LookupDecodesOnlyMatchingEmbeddedRows() { }

    [Fact(Skip = TableSkip + ":71 a_primary_hit_and_unlisted_synthetic_model_leave_the_secondary_table_cold)")]
    public void APrimaryHitAndUnlistedSyntheticModelLeaveTheSecondaryTableCold() { }

    [Fact(Skip = TableSkip + ":90 unknown_override_keeps_embedded_catalogues_cold)")]
    public void UnknownOverrideKeepsEmbeddedCataloguesCold() { }

    [Fact(Skip = TableSkip + ":122 embedded_table_matches_the_rows_loaded_from_its_snapshots)")]
    public void EmbeddedTableMatchesTheRowsLoadedFromItsSnapshots() { }

    [Fact(Skip = TableSkip + ":234 embedded_query_variants_match_eager_exact_and_fuzzy_lookups)")]
    public void EmbeddedQueryVariantsMatchEagerExactAndFuzzyLookups() { }

    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    // Port of embedded.rs: expected_cache_multipliers
    private static double?[] ExpectedCacheMultipliers(string model)
    {
        model = model.Substring(model.LastIndexOf('/') + 1).ToLowerInvariant();
        int claude = model.IndexOf(".claude-", StringComparison.Ordinal);
        if (claude >= 0)
        {
            model = model.Substring(claude + 1);
        }
        model = model.Replace('.', '-');
        if (model.StartsWith("openai-", StringComparison.Ordinal))
        {
            model = model.Substring("openai-".Length);
        }
        if (model.StartsWith("gemini-4", StringComparison.Ordinal)) return [0.05, null, null];
        if (model.StartsWith("gemini-", StringComparison.Ordinal)) return [0.1, null, null];
        if (model.StartsWith("grok-4-5", StringComparison.Ordinal)) return [0.15, null, null];
        if (model.StartsWith("grok-", StringComparison.Ordinal)) return [0.25, null, null];
        if (new[] { "gpt-6-1-sol", "gpt-6-1-terra", "gpt-6-2-sol", "gpt-6-2-astra" }.Any(p => model.StartsWith(p, StringComparison.Ordinal)))
        {
            return [0.05, 1.25, null];
        }
        if (new[] { "gpt-5-6", "gpt-5-7", "gpt-5-8", "gpt-5-9", "gpt-6" }.Any(p => model.StartsWith(p, StringComparison.Ordinal)))
        {
            return [0.1, 1.25, null];
        }
        if (model.StartsWith("gpt-", StringComparison.Ordinal)) return [0.1, 1.0, null];
        if (model.StartsWith("claude-", StringComparison.Ordinal))
        {
            if (model.StartsWith("claude-sonnet-5-5", StringComparison.Ordinal) || model.StartsWith("claude-opus-5-5", StringComparison.Ordinal))
            {
                return [0.05, 1.25, 2.0];
            }
            if (new[] { "claude-fable-5-1", "claude-fable-5-2", "claude-mythos-5-1", "claude-mythos-5-2" }.Any(p => model.StartsWith(p, StringComparison.Ordinal)))
            {
                return [0.025, 1.25, 2.0];
            }
            return [0.1, 1.25, 2.0];
        }
        return [null, null, null];
    }

    [Fact]
    public void WholeRequestCatalogueRowsBillCacheAtTheLongContextRates()
    {
        PricingMap primary = PricingMap.LoadEmbedded();
        foreach (PricingMap catalogue in new[] { primary, PricingMap.EmbeddedModelsDevPricing() })
        {
            foreach (RowMatch found in catalogue.Rows.Matches())
            {
                PricingRate pricing = found.Row.Rates();
                if (pricing.LongContext is not { Mode: LongContextMode.WholeRequest } tier)
                {
                    continue;
                }
                string model = found.Key;
                LongContextRates resolved = pricing.WholeRequestRates(tier);
                double?[] multipliers = ExpectedCacheMultipliers(model);
                foreach ((string bucket, double? actual, double? published, double baseRate, double? multiplier) in new[]
                {
                    ("read", resolved.CacheRead, tier.Rates.CacheRead, pricing.CacheReadRateAt(pricing.Input), multipliers[0]),
                    ("five-minute write", resolved.CacheCreate, tier.Rates.CacheCreate, pricing.CacheCreationRate(), multipliers[1]),
                    ("one-hour write", resolved.CacheCreate1h, tier.Rates.CacheCreate1h, pricing.OneHourCacheCreationRate(), multipliers[2]),
                })
                {
                    if (!(tier.Rates.Input is { } input && published is null))
                    {
                        Assert.Equal(published, actual);
                        continue;
                    }
                    Assert.True(actual.HasValue, model + " " + bucket + " has no rate");
                    Assert.True(actual!.Value >= baseRate, model + " " + bucket);
                    if (multiplier is { } m)
                    {
                        double expected = PricingConstants.RustMax(input * m, baseRate);
                        Assert.True(Math.Abs(actual.Value - expected) < 1e-15, model + " " + bucket + ": " + actual + " != " + expected);
                    }
                }
            }
        }
    }

    [Fact]
    public void LoadsEmbeddedClaudePricing()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.True(pricing.Len() > 0);
        Assert.NotNull(pricing.Find("claude-sonnet-4-20250514"));
    }

    [Fact]
    public void AModelsDevLoadPreservesAnExistingEmbeddedRow()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate before = F(pricing, "gpt-5.5");
        Assert.Equal(0, pricing.LoadModelsDevJsonMissing("""{"gpt-5.5":{"cost":{"input":100,"output":200}}}"""));
        Assert.Equal(before, pricing.Find("gpt-5.5"));
    }

    [Fact]
    public void EmbeddedPricingIncludesHermesFrontierModels()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.NotNull(pricing.Find("gpt-5.5"));
        Assert.NotNull(pricing.Find("grok-4.3"));
        Assert.Equal(1_000_000UL, pricing.ContextLimit("grok-4.3"));
    }

    [Fact]
    public void EmbeddedPricingIncludesMoonshotKimiForOfflineReports()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate k25 = F(pricing, "moonshot/kimi-k2.5");
        PricingRate k26 = F(pricing, "moonshot/kimi-k2.6");
        Assert.Equal(0.6e-6, k25.Input);
        Assert.Equal(3e-6, k25.Output);
        Assert.Equal(0.1e-6, k25.CacheRead);
        Assert.Equal(0.95e-6, k26.Input);
        Assert.Equal(4e-6, k26.Output);
        Assert.Equal(0.16e-6, k26.CacheRead);
        Assert.Equal(262_144UL, pricing.ContextLimit("moonshot/kimi-k2.5"));
        Assert.Equal(262_144UL, pricing.ContextLimit("moonshot/kimi-k2.6"));
    }

    [Fact]
    public void OfflinePricesModelsOutsideTheClaudeAndMoonshotFamilies()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate grokBuild = pricing.Find("grok-build-0.1") ?? throw new Xunit.Sdk.XunitException("embedded models.dev should include xAI pricing");
        Assert.True(Math.Abs(grokBuild.Input * 1e6 - 1.0) < 1e-9);
        Assert.True(Math.Abs(grokBuild.Output * 1e6 - 2.0) < 1e-9);
        Assert.Equal(256_000UL, pricing.ContextLimit("grok-build-0.1"));
    }

    [Fact]
    public void OfflinePricesGrok47FastAtXaiListRatesWithItsLongContextTier()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate fast = F(pricing, "grok-4.7-fast");
        Assert.Equal((4e-6, 12e-6, (double?)4e-6, (double?)1e-6), (fast.Input, fast.Output, fast.CacheCreate, fast.CacheRead));
        LongContext tier = fast.LongContext!.Value;
        Assert.Equal(199_999UL, tier.Threshold);
        Assert.Equal(LongContextMode.WholeRequest, tier.Mode);
        Assert.Equal(((double?)6e-6, (double?)18e-6, (double?)6e-6, (double?)1.5e-6),
            (tier.Rates.Input, tier.Rates.Output, tier.Rates.CacheCreate, tier.Rates.CacheRead));
        Assert.Equal(500_000UL, pricing.ContextLimit("grok-4.7-fast"));
    }

    [Fact]
    public void EmbeddedPricingIncludesZAiGlmModelsForOfflineReports()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, double input, double output, double read) in new[]
        {
            ("glm-5.1", 1.4e-6, 4.4e-6, 0.26e-6), ("glm-5", 1.0e-6, 3.2e-6, 0.2e-6), ("glm-5-turbo", 1.2e-6, 4.0e-6, 0.24e-6),
            ("glm-4.7", 0.6e-6, 2.2e-6, 0.11e-6), ("glm-4.6", 0.6e-6, 2.2e-6, 0.11e-6), ("glm-4.5", 0.6e-6, 2.2e-6, 0.11e-6),
            ("zai/glm-4.5", 0.6e-6, 2.2e-6, 0.11e-6),
        })
        {
            PricingRate rates = F(pricing, model);
            Assert.Equal(((double?)input, (double?)output, (double?)0.0, (double?)read), (rates.Input, rates.Output, rates.CacheCreate, rates.CacheRead));
        }
        Assert.Equal(200_000UL, pricing.ContextLimit("zai/glm-5"));
        Assert.Equal(128_000UL, pricing.ContextLimit("zai/glm-4.5"));
    }

    [Fact]
    public void EmbeddedPricingResolvesOverlappingModelKeysExactly()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate sonnet4 = F(pricing, "claude-sonnet-4-20250514");
        PricingRate sonnet45 = F(pricing, "claude-sonnet-4-5-20250929");
        Assert.Equal(sonnet4.Input, F(pricing, "claude-sonnet-4-20250514").Input);
        Assert.Equal(sonnet45.Input, F(pricing, "claude-sonnet-4-5-20250929").Input);
        Assert.Equal(sonnet4.Input, F(pricing, "anthropic.claude-sonnet-4-20250514-v1:0").Input);
        Assert.Equal(0.8e-6, F(pricing, "claude-3-5-haiku-20241022").Input);
    }

    [Fact]
    public void EmbeddedPricingIncludesGpt55ForOfflineCodexReports()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate gpt55 = F(pricing, "gpt-5.5");
        Assert.Equal(5e-6, gpt55.Input);
        Assert.Equal(30e-6, gpt55.Output);
        Assert.Equal(0.5e-6, gpt55.CacheRead);
        Assert.Equal(2.5, gpt55.FastMultiplier);
        Assert.Equal(1_050_000UL, pricing.ContextLimit("gpt-5.5"));
    }

    [Fact]
    public void EmbeddedPricingPreservesGpt56GeneratedSources()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        var litellmSnapshot = new PricingMap();
        litellmSnapshot.LoadJson(EmbeddedSources.FilteredLiteLlmJson());
        PricingMap modelsDevSnapshot = PricingMap.EmbeddedModelsDevPricing();
        foreach (string model in new[] { "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna" })
        {
            PricingRate entry = F(pricing, model);
            PricingRate? litellmSource = litellmSnapshot.ResolveAt(null, [(model, MatchKind.Exact)], null)?.Rates;
            PricingRate? modelsDevSource = modelsDevSnapshot.ResolveAt(null, [(model, MatchKind.Exact)], null)?.Rates;
            PricingRate baseSource = (litellmSource ?? modelsDevSource)!.Value;
            LongContextRates? litellmTier = litellmSource?.LongContext?.Rates;
            bool litellmHasTier = litellmTier is { } t && (t.Input.HasValue || t.Output.HasValue || t.CacheCreate.HasValue || t.CacheRead.HasValue);
            PricingRate tierSource = (litellmHasTier ? litellmSource : modelsDevSource)!.Value;
            Assert.Equal(baseSource.Input, entry.Input);
            Assert.Equal(baseSource.Output, entry.Output);
            Assert.Equal(baseSource.CacheCreate, entry.CacheCreate);
            Assert.Equal(baseSource.CacheRead, entry.CacheRead);
            Assert.Equal(tierSource.LongContext?.Rates.Input, entry.LongContext?.Rates.Input);
            Assert.Equal(tierSource.LongContext?.Rates.Output, entry.LongContext?.Rates.Output);
            Assert.Equal(tierSource.LongContext?.Rates.CacheCreate, entry.LongContext?.Rates.CacheCreate);
            Assert.Equal(tierSource.LongContext?.Rates.CacheRead, entry.LongContext?.Rates.CacheRead);
            Assert.Equal(tierSource.LongContext?.Threshold, entry.LongContext?.Threshold);
            ulong? expectedLimit = litellmSnapshot.Rows.Get(model)?.ContextLimit
                ?? modelsDevSnapshot.Rows.Get(model)?.ContextLimit
                ?? BuiltinPricingTable.BuiltinPricing.FirstOrDefault(builtin => builtin.Model == model).ContextLimit;
            Assert.Equal(expectedLimit, pricing.ContextLimit(model));
        }
    }

    [Fact]
    public void BuiltinGpt56FallbacksPreserveSourcePrecedence()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gpt-5.6-sol": {
                    "input_cost_per_token": 0.000004123,
                    "output_cost_per_token": 0.000020123,
                    "cache_creation_input_token_cost": 0.000005123,
                    "cache_read_input_token_cost": 0.0000004123,
                    "max_input_tokens": 654321
                }
            }
            """);
        PricingRate loaded = pricing.ResolveAt(null, [("gpt-5.6-sol", MatchKind.Exact)], null)!.Value.Rates;
        ulong? loadedContextLimit = pricing.ContextLimit("gpt-5.6-sol");

        var builtin = new PricingMap();
        builtin.PutBuiltinPricing();
        PricingRate builtinRates = builtin.ResolveAt(null, [("gpt-5.6-sol", MatchKind.Exact)], null)!.Value.Rates;
        Assert.NotEqual(loaded.Input, builtinRates.Input);
        Assert.NotEqual(loaded.Output, builtinRates.Output);

        pricing.PutBuiltinPricing();
        PricingRate resolved = pricing.ResolveAt(null, [("gpt-5.6-sol", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal(loaded.Input, resolved.Input);
        Assert.Equal(loaded.Output, resolved.Output);
        Assert.Equal(loaded.CacheCreate, resolved.CacheCreate);
        Assert.Equal(loaded.CacheRead, resolved.CacheRead);
        Assert.Equal(loaded.FastMultiplier, resolved.FastMultiplier);
        Assert.Equal(loadedContextLimit, pricing.ContextLimit("gpt-5.6-sol"));

        var embeddedModelsDev = new PricingMap();
        embeddedModelsDev.InsertTestLimit("gpt-5.6-sol", 777_777);
        var liveModelsDev = new PricingMap();
        liveModelsDev.InsertTestLimit("gpt-5.6-sol", 888_888);
        Assert.Equal(654_321UL, Layered(pricing, embeddedModelsDev).ContextLimitWithLive("gpt-5.6-sol", () => liveModelsDev));
        Assert.Equal(1_050_000UL, Layered(new PricingMap(), embeddedModelsDev).ContextLimitWithLive("gpt-5.6-sol", () => liveModelsDev));
    }

    [Fact]
    public void Gpt56AliasResolvesToSolWhenTheGenericEntryIsMissing()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gpt-5.6-sol": {
                    "input_cost_per_token": 0.000004,
                    "output_cost_per_token": 0.00002,
                    "cache_creation_input_token_cost": 0.000005,
                    "cache_read_input_token_cost": 0.0000004,
                    "input_cost_per_token_above_200k_tokens": 0.000008,
                    "output_cost_per_token_above_200k_tokens": 0.00003,
                    "cache_creation_input_token_cost_above_200k_tokens": 0.00001,
                    "cache_read_input_token_cost_above_200k_tokens": 0.0000008,
                    "max_input_tokens": 1050000
                }
            }
            """);
        PricingRate alias = F(pricing, "gpt-5.6");
        PricingRate sol = F(pricing, "gpt-5.6-sol");
        Assert.Equal(sol.Input, alias.Input);
        Assert.Equal(sol.Output, alias.Output);
        Assert.Equal(sol.CacheCreate, alias.CacheCreate);
        Assert.Equal(sol.CacheRead, alias.CacheRead);
        Assert.Equal(sol.LongContext?.Rates.Input, alias.LongContext?.Rates.Input);
        Assert.Equal(sol.LongContext?.Rates.Output, alias.LongContext?.Rates.Output);
        Assert.Equal(pricing.ContextLimit("gpt-5.6-sol"), pricing.ContextLimit("gpt-5.6"));
        Assert.Equal(F(PricingMap.LoadEmbedded(), "gpt-5.6-sol").LongContextSplitThreshold(), F(PricingMap.LoadEmbedded(), "gpt-5.6").LongContextSplitThreshold());
    }

    [Fact]
    public void EmbeddedGpt56ExactEntryWinsOverTheSolAlias()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate exact = pricing.ResolveAt(null, [("gpt-5.6", MatchKind.Exact)], null)!.Value.Rates;
        PricingRate resolved = F(pricing, "gpt-5.6");
        Assert.Equal(exact.Input, resolved.Input);
        Assert.Equal(exact.Output, resolved.Output);
        Assert.Equal(exact.CacheCreate, resolved.CacheCreate);
        Assert.Equal(exact.CacheRead, resolved.CacheRead);
        Assert.Equal(exact.LongContext?.Rates.Input, resolved.LongContext?.Rates.Input);
        Assert.Equal(exact.LongContext?.Rates.Output, resolved.LongContext?.Rates.Output);
        Assert.Equal(exact.LongContext?.Threshold, resolved.LongContext?.Threshold);
        Assert.Equal(pricing.Rows.Get("gpt-5.6")?.ContextLimit, pricing.ContextLimit("gpt-5.6"));
    }

    [Fact]
    public void EmbeddedPricingDoesNotResolveUndatedCodexAutoReviewModel()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Null(pricing.Find("codex-auto-review"));
        Assert.Null(pricing.ContextLimit("codex-auto-review"));
    }

    [Fact]
    public void EmbeddedPricingResolvesCodexSparkShortModelAlias()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate shortSpark = F(pricing, "gpt-5.3-spark");
        PricingRate codexSpark = F(pricing, "gpt-5.3-codex-spark");
        Assert.Equal(codexSpark.Input, shortSpark.Input);
        Assert.Equal(codexSpark.Output, shortSpark.Output);
        Assert.Equal(codexSpark.CacheRead, shortSpark.CacheRead);
        Assert.Equal(codexSpark.FastMultiplier, shortSpark.FastMultiplier);
        // Port of the Phase-1 expectation of builtin_alias_applies_to_a_separator_respelling.
        Assert.Equal((1.75e-6, 14e-6), (F(pricing, "gpt-5-3-spark").Input, F(pricing, "gpt-5-3-spark").Output));
        Assert.Equal(128_000UL, pricing.ContextLimit("gpt-5-3-spark"));
    }

    [Fact]
    public void EmbeddedPricingResolvesCodexGptReserveToGpt56Luna()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate reserve = F(pricing, "gpt-reserve");
        PricingRate luna = F(pricing, "gpt-5.6-luna");
        Assert.Equal(luna.Input, reserve.Input);
        Assert.Equal(luna.Output, reserve.Output);
        Assert.Equal(luna.CacheRead, reserve.CacheRead);
        Assert.Equal(luna.FastMultiplier, reserve.FastMultiplier);
        Assert.Equal(luna.LongContextSplitThreshold(), reserve.LongContextSplitThreshold());
    }

    [Fact]
    public void EmbeddedPricingResolvesOpus47DotModelNames()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(F(pricing, "claude-opus-4-7").Input, F(pricing, "claude-opus-4.7-20260416").Input);
        Assert.Equal(pricing.ContextLimit("claude-opus-4-7"), pricing.ContextLimit("claude-opus-4.7"));
    }

    [Fact]
    public void EmbeddedPricingResolvesOpus48DotModelNames()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate canonical = F(pricing, "claude-opus-4-8");
        PricingRate opus48 = F(pricing, "claude-opus-4.8-20260528");
        Assert.Equal(canonical.Input, opus48.Input);
        Assert.Equal(canonical.Output, opus48.Output);
        Assert.Equal(canonical.CacheCreate, opus48.CacheCreate);
        Assert.Equal(canonical.CacheRead, opus48.CacheRead);
        Assert.Equal(pricing.ContextLimit("claude-opus-4-8"), pricing.ContextLimit("claude-opus-4.8"));
    }

    [Fact]
    public void EmbeddedPricingResolvesSeparatorAliasesForOtherClaudeModels()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(F(pricing, "claude-sonnet-4-6").Input, F(pricing, "claude-sonnet-4.6-20260416").Input);
        Assert.Equal(F(pricing, "claude-haiku-4-5").Input, F(pricing, "claude-haiku-4.5").Input);
        Assert.Equal(pricing.ContextLimit("claude-sonnet-4-6"), pricing.ContextLimit("claude-sonnet-4.6"));
        Assert.Equal(pricing.ContextLimit("claude-haiku-4-5"), pricing.ContextLimit("claude-haiku-4.5"));
    }

    [Fact]
    public void OfflineRunsBillXaiIdsFromXaisOwnRowsLikeOnlineRuns()
    {
        PricingMap offline = PricingMap.LoadEmbedded();
        PricingMap online = PricingMap.LoadEmbedded();
        online.RefreshLiteLlm(load => Assert.True(load(EmbeddedSources.FilteredLiteLlmJson())));
        foreach ((string model, double[] expected) in new[]
        {
            ("grok-code-fast-1", new[] { 1e-6, 2e-6, 0.2e-6, 2e-6 }),
            ("grok-4.20", new[] { 1.25e-6, 2.5e-6, 0.2e-6, 2.5e-6 }),
            ("grok-4.20-0309-reasoning", new[] { 1.25e-6, 2.5e-6, 0.2e-6, 2.5e-6 }),
            ("grok-4.7", new[] { 2e-6, 6e-6, 0.5e-6, 4e-6 }),
        })
        {
            foreach (PricingMap pricing in new[] { offline, online })
            {
                PricingRate rates = pricing.ResolveAt(model, [(model, MatchKind.Fuzzy)], null)!.Value.Rates;
                Assert.Equal(expected, new[] { rates.Input, rates.Output, rates.CacheReadRateAt(rates.Input), rates.LongContext?.Rates.Input ?? rates.Input });
                Assert.Equal(LongContextMode.WholeRequest, rates.LongContext?.Mode);
            }
        }
    }

    [Fact]
    public void XaiBillsTheLongContextRateFromA200kTokenPrompt()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((ulong input, double expected) in new[]
        {
            (199_999UL, 199_999.0 * 1.25e-6 + 1_000.0 * 2.5e-6),
            (200_000UL, 200_000.0 * 2.5e-6 + 1_000.0 * 5e-6),
        })
        {
            double cost = RequestCostFor(pricing, "grok-4.20", input);
            Assert.True(Math.Abs(cost - expected) < 1e-9, input + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void GrokCodeFast1BillsItsOwnRatesUntilXaiAliasedItToGrokBuild()
    {
        PricingMap offline = PricingMap.LoadEmbedded();
        PricingMap online = PricingMap.LoadEmbedded();
        online.RefreshLiteLlm(load => Assert.True(load(EmbeddedSources.FilteredLiteLlmJson())));
        long before = Timestamp("2026-05-15T14:59:11Z");
        long after = Timestamp("2026-05-15T14:59:12Z");
        foreach (PricingMap pricing in new[] { offline, online })
        {
            foreach (string model in new[] { "grok-code-fast-1", "grok-code-fast", "grok-code-fast-1-0825" })
            {
                foreach ((long instant, ulong input, double expected) in new[]
                {
                    (before, 1_000UL, 1_000.0 * 0.2e-6 + 1_000.0 * 1.5e-6),
                    (before, 250_000UL, 250_000.0 * 0.2e-6 + 1_000.0 * 1.5e-6),
                    (after, 1_000UL, 1_000.0 * 1e-6 + 1_000.0 * 2e-6),
                    (after, 250_000UL, 250_000.0 * 2e-6 + 1_000.0 * 4e-6),
                })
                {
                    double cost = RequestCostFor(pricing, model, input, timestamp: instant);
                    Assert.True(Math.Abs(cost - expected) < 1e-9, model + " " + input + ": " + cost + " != " + expected);
                }
            }
        }
    }
}
