using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/long_context.rs. Tests whose subject is a user pricing override are skipped (out of scope).
public class LongContextTests
{
    private const string OverrideSkip = "User pricing overrides are out of scope (long_context.rs";

    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    private static PricingMap Offline() => PricingMap.LoadEmbedded();

    private static PricingMap Online()
    {
        PricingMap online = PricingMap.LoadEmbedded();
        online.RefreshLiteLlm(load => Assert.True(load(EmbeddedSources.FilteredLiteLlmJson())));
        return online;
    }

    [Fact]
    public void LongContextViewNamesTheExistingSourceBillingModes()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "marginal": {"input_cost_per_token": 1, "output_cost_per_token": 2,
                    "input_cost_per_token_above_200k_tokens": 3},
                "flat": {"input_cost_per_token": 1, "output_cost_per_token": 2}
            }
            """);
        LongContext marginal = F(pricing, "marginal").LongContext!.Value;
        Assert.Equal(LongContextMode.Marginal, marginal.Mode);
        Assert.Equal(200_000UL, marginal.Threshold);
        Assert.Equal(3.0, marginal.Rates.Input);
        Assert.Null(F(pricing, "flat").LongContext);

        pricing.LoadModelsDevJsonMissing("""
            {
                "whole": {"cost": {"input": 1, "output": 2, "tiers": [{
                    "input": 3, "tier": {"type": "context", "size": 272000}
                }]}}
            }
            """);
        LongContext whole = F(pricing, "whole").LongContext!.Value;
        Assert.Equal(LongContextMode.WholeRequest, whole.Mode);
        Assert.Equal(272_000UL, whole.Threshold);
        Assert.Equal(3e-6, whole.Rates.Input);
    }

    [Fact]
    public void EmbeddedPricingFillsGptLongContextTierRates()
    {
        PricingMap pricing = Offline();
        PricingRate gpt55 = F(pricing, "gpt-5.5");
        Assert.Equal(10e-6, gpt55.LongContext?.Rates.Input);
        Assert.Equal(45e-6, gpt55.LongContext?.Rates.Output);
        Assert.Equal(1e-6, gpt55.LongContext?.Rates.CacheRead);
        Assert.Equal(272_000UL, gpt55.LongContext?.Threshold);
        PricingRate gpt54 = F(pricing, "gpt-5.4");
        Assert.Equal(5e-6, gpt54.LongContext?.Rates.Input);
        Assert.Equal(22.5e-6, gpt54.LongContext?.Rates.Output);
        Assert.Equal(272_000UL, gpt54.LongContext?.Threshold);
        PricingRate mini = F(pricing, "gpt-5.4-mini");
        Assert.Null(mini.LongContext?.Rates.Input);
        Assert.Null(mini.LongContext?.Threshold);
    }

    [Fact]
    public void LongContextOverlaySurvivesLiteLlmRefreshAndDefersToUpstream()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        pricing.LoadJson("""
            {
                "gpt-5.5": {"input_cost_per_token": 0.000006, "output_cost_per_token": 0.000031},
                "gpt-5.5-2026-04-23": {"input_cost_per_token": 0.000006, "output_cost_per_token": 0.000031}
            }
            """);
        pricing.FillLongContextRatesFromModelsDev(PricingMap.EmbeddedModelsDevPricing());
        PricingRate gpt55 = F(pricing, "gpt-5.5");
        Assert.Equal(6e-6, gpt55.Input);
        Assert.Equal(10e-6, gpt55.LongContext?.Rates.Input);
        Assert.Equal(272_000UL, gpt55.LongContext?.Threshold);
        PricingRate dated = pricing.ResolveAt(null, [("gpt-5.5-2026-04-23", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal(10e-6, dated.LongContext?.Rates.Input);

        pricing.LoadJson("""
            {"gpt-5.5": {"input_cost_per_token": 0.000006, "output_cost_per_token": 0.000031, "input_cost_per_token_above_200k_tokens": 0.000012}}
            """);
        pricing.FillLongContextRatesFromModelsDev(PricingMap.EmbeddedModelsDevPricing());
        gpt55 = F(pricing, "gpt-5.5");
        Assert.Equal(12e-6, gpt55.LongContext?.Rates.Input);
        Assert.Equal(LongContextMode.Marginal, gpt55.LongContext!.Value.Mode);
        Assert.Equal(200_000UL, gpt55.LongContext!.Value.Threshold);
    }

    [Fact]
    public void EmbeddedModelsDevCarriesGrokLongContextTiers()
    {
        PricingMap pricing = Offline();
        foreach (string model in new[] { "grok-4.5", "grok-4.6" })
        {
            PricingRate entry = F(pricing, model);
            Assert.True(Math.Abs(entry.Input * 1e6 - 2.0) < 1e-9, model + " base input");
            Assert.True(Math.Abs(entry.LongContext!.Value.Rates.Input!.Value * 1e6 - 4.0) < 1e-9, model + " long-context input");
            Assert.True(Math.Abs(entry.LongContext!.Value.Rates.Output!.Value * 1e6 - 12.0) < 1e-9, model + " long-context output");
            Assert.Equal(199_999UL, entry.LongContext?.Threshold);
        }
        Assert.Equal(199_999UL, F(Offline(), "grok-4.5").LongContextSplitThreshold());
    }

    [Fact]
    public void LongContextSplitThresholdIsPerModel()
    {
        foreach ((string model, ulong expected) in new[]
        {
            ("gpt-5.6-sol", 272_000UL), ("gpt-5.5", 272_000UL), ("gpt-5.5-pro", 272_000UL),
            ("gpt-5.5-2026-04-23", 272_000UL), ("gpt-5", 200_000UL), ("gpt-5.4-mini", 200_000UL),
        })
        {
            Assert.Equal(expected, F(Offline(), model).LongContextSplitThreshold());
        }
    }

    [Fact]
    public void SplitThresholdComesFromTheResolvedPricingEntry()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-boundary", "custom-boundary"));
        var map = new PricingMap();
        map.InsertTestPricing("custom-boundary", PricingRate.Empty with
        {
            Input = 1e-6,
            Output = 2e-6,
            LongContext = new LongContext { Threshold = 123_456, Mode = LongContextMode.WholeRequest, Rates = default },
        });
        Assert.Equal(123_456UL, F(map, "private-boundary").LongContextSplitThreshold());
        Assert.Equal(123_456UL, F(map, "custom-boundary-high").LongContextSplitThreshold());
        Assert.Equal(272_000UL, F(Offline(), "gpt-5-4").LongContextSplitThreshold());
        Assert.Equal(200_000UL, PricingRate.Empty.LongContextSplitThreshold());
    }

    [Fact]
    public void RecordedThresholdMigrationGroupsUseTheResolvedModelBoundary()
    {
        PricingMap pricing = Offline();
        foreach ((string model, ulong expected) in new[]
        {
            ("GLM-5-1", 32_000UL), ("anthropic-claude-5-5-haiku", 100_000UL), ("spacexai/grok-4-5", 199_999UL),
            ("qwen-3-6-plus-high", 256_000UL), ("alibaba/qwen3-5-plus", 256_001UL), ("aihubmix/gpt-5-4-high", 272_000UL),
            ("minimax-m-3-0-high", 512_000UL),
        })
        {
            Assert.Equal(expected, F(pricing, model).LongContextSplitThreshold());
        }
    }

    private static LongContext Tier(ulong threshold, params double[] rates) => new()
    {
        Threshold = threshold,
        Mode = LongContextMode.WholeRequest,
        Rates = new LongContextRates
        {
            Input = rates[0], Output = rates[1], CacheCreate = rates[2], CacheCreate1h = rates[3], CacheRead = rates[4],
        },
    };

    [Fact]
    public void ClaudeLongContextTiersBillAnthropicsPublishedRatesWhicheverRowWins()
    {
        LongContext sonnet4 = Tier(200_000, 6e-6, 22.5e-6, 7.5e-6, 12e-6, 0.6e-6);
        LongContext haiku55 = Tier(100_000, 0.5e-6, 2.5e-6, 0.625e-6, 1e-6, 0.05e-6);
        foreach (PricingMap pricing in new[] { Offline(), Online() })
        {
            foreach ((string model, LongContext expected) in new[]
            {
                ("claude-sonnet-4", sonnet4), ("claude-sonnet-4-20250514", sonnet4),
                ("anthropic.claude-sonnet-4-20250514-v1:0", sonnet4), ("claude-sonnet-4.5", sonnet4),
                ("claude-sonnet-4-5", sonnet4), ("claude-sonnet-4-5-20250929", sonnet4),
                ("claude-sonnet-4-5@20250929", sonnet4), ("claude-sonnet-4-5-20250929-thinking", sonnet4),
                ("claude-haiku-5-5", haiku55),
            })
            {
                PricingRate rates = pricing.ResolveAt(model, [(model, MatchKind.Fuzzy)], null)!.Value.Rates;
                Assert.Equal(expected, rates.LongContext);
            }
            PricingRate regional = F(pricing, "us.anthropic.claude-sonnet-4-5-20250929-v1:0");
            Assert.Equal(6.6e-6, regional.LongContext?.Rates.Input);
        }
    }

    [Fact]
    public void Claude46AndLaterBillALongRequestAtStandardRatesWhicheverRowWins()
    {
        foreach (PricingMap pricing in new[] { Offline(), Online() })
        {
            foreach (string model in new[]
            {
                "claude-sonnet-4-6", "claude-sonnet-4-6-thinking", "anthropic-claude-4.6-sonnet", "anthropic/claude-sonnet-4.6",
                "claude-opus-4-6", "anthropic-claude-opus-4.6", "anthropic/claude-opus-4.6", "anthropic/claude-opus-4.7",
            })
            {
                Assert.Null(pricing.ResolveAt(model, [(model, MatchKind.Fuzzy)], null)!.Value.Rates.LongContext);
            }
        }
    }

    [Fact]
    public void Claude46LongRequestsPaidThePremiumUntilThe1mWindowLeftBeta()
    {
        LongContext sonnet = Tier(200_000, 6e-6, 22.5e-6, 7.5e-6, 12e-6, 0.6e-6);
        LongContext opus = Tier(200_000, 10e-6, 37.5e-6, 12.5e-6, 20e-6, 1e-6);
        long before = Timestamp("2026-03-12T23:59:59Z");
        long after = Timestamp("2026-03-13T00:00:00Z");
        foreach (PricingMap pricing in new[] { Offline(), Online() })
        {
            foreach ((string model, LongContext premium, double costBefore, double costAfter) in new[]
            {
                ("claude-sonnet-4-6", sonnet, 1.8225, 0.915),
                ("claude-sonnet-4.6", sonnet, 1.8225, 0.915),
                ("claude-sonnet-4-6-thinking", sonnet, 1.8225, 0.915),
                ("anthropic-claude-4.6-sonnet", sonnet, 1.8225, 0.915),
                ("anthropic/claude-sonnet-4.6", sonnet, 1.8225, 0.915),
                ("claude-opus-4-6", opus, 3.0375, 1.525),
                ("anthropic-claude-opus-4.6", opus, 3.0375, 1.525),
                ("anthropic/claude-opus-4.6", opus, 3.0375, 1.525),
            })
            {
                foreach ((long instant, double expected) in new[] { (before, costBefore), (after, costAfter) })
                {
                    double cost = PriceEntry(pricing, model, [(model, MatchKind.Fuzzy)], instant, 300_000);
                    Assert.True(Math.Abs(cost - expected) < 1e-9, model + ": " + cost + " != " + expected);
                }
                PricingRate early = pricing.FindAt(model, before)!.Value;
                Assert.Equal(premium, early.LongContext);
                PricingRate late = pricing.FindAt(model, after)!.Value;
                double longInput = late.LongContext?.Rates.Input ?? late.Input;
                Assert.Equal(late.Input, longInput);
            }
        }
    }

    [Fact]
    public void FastModeClaudeOpus46BillsNo1mBetaPremiumBeforeGa()
    {
        PricingMap pricing = Offline();
        string model = "claude-opus-4-6";
        foreach ((bool fast, double expected) in new[]
        {
            (false, 300_000.0 * 10e-6 + 1_000.0 * 37.5e-6),
            (true, (300_000.0 * 5e-6 + 1_000.0 * 25e-6) * 6.0),
        })
        {
            double cost = PriceEntry(pricing, model, [(model, MatchKind.Fuzzy)], Timestamp("2026-03-12T12:00:00Z"), 300_000, fast: fast);
            Assert.True(Math.Abs(cost - expected) < 1e-9, fast + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void ALiteLlmGeminiRequestAbove200kUsesThePublishedTierForAllTokens()
    {
        string model = "gemini-test-model";
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gemini-test-model": {
                    "litellm_provider": "gemini",
                    "input_cost_per_token": 1e-6,
                    "output_cost_per_token": 2e-6,
                    "input_cost_per_token_above_200k_tokens": 3e-6,
                    "output_cost_per_token_above_200k_tokens": 5e-6
                }
            }
            """);
        foreach ((ulong input, double expected) in new[] { (199_999UL, 0.201999), (300_000UL, 0.905) })
        {
            double cost = RequestCostFor(pricing, model, input);
            Assert.True(Math.Abs(cost - expected) < 1e-9, input + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void LiteLlmLongContextModeFollowsTheModelOnAnyHost()
    {
        var pricing = new PricingMap();
        var cases = new (string Model, string? Provider, ulong Threshold, double Expected)[]
        {
            ("router/anthropic/claude-sonnet-4-5", "router", 200_000, 0.905),
            ("vertex_ai/gemini-3-pro-preview", "vertex_ai", 200_000, 0.905),
            ("databricks/databricks-gemini-3-1-pro", "databricks", 200_000, 0.905),
            ("router/grok-4-fast", null, 199_999, 0.905),
            ("gmi/xai/grok4.7", "gmi", 199_999, 0.905),
            ("router/gpt-5", "gemini", 200_000, 0.502),
        };
        foreach (var (model, provider, _, _) in cases)
        {
            string providerJson = provider == null ? "null" : "\"" + provider + "\"";
            pricing.LoadJson("{\"" + model + "\": {\"litellm_provider\": " + providerJson
                + ", \"input_cost_per_token\": 1e-6, \"output_cost_per_token\": 2e-6, \"input_cost_per_token_above_200k_tokens\": 3e-6, \"output_cost_per_token_above_200k_tokens\": 5e-6}}");
        }
        foreach (var (model, _, threshold, expected) in cases)
        {
            Assert.Equal(threshold, F(pricing, model).LongContextSplitThreshold());
            double cost = RequestCostFor(pricing, model, 300_000);
            Assert.True(Math.Abs(cost - expected) < 1e-9, model + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void RegionalBedrockSonnetBillsTheWholeRequestAtItsOwnRates()
    {
        PricingMap pricing = Offline();
        foreach ((string region, double expected) in new[]
        {
            ("us", 0.38115), ("eu", 0.38115), ("au", 0.38115), ("jp", 0.38115), ("us-gov", 0.4158),
        })
        {
            string model = region + ".anthropic.claude-sonnet-4-5-20250929-v1:0";
            double cost = PriceEntry(pricing, model, [(model, MatchKind.StrictExact)], null, 10_000, 5_000, 290_000);
            Assert.True(Math.Abs(cost - expected) < 1e-9, model + ": " + cost + " != " + expected);
        }
    }

    [Fact(Skip = OverrideSkip + ":620 an_override_tier_uses_its_catalogue_vendors_billing_mode_and_threshold)")]
    public void AnOverrideTierUsesItsCatalogueVendorsBillingModeAndThreshold() { }

    [Fact(Skip = OverrideSkip + ":674 override_tier_metadata_follows_normalized_model_ids_and_uses_the_default_cutoff)")]
    public void OverrideTierMetadataFollowsNormalizedModelIdsAndUsesTheDefaultCutoff() { }

    [Fact(Skip = OverrideSkip + ":711 fast_opus_uses_whole_request_override_rates_after_the_1m_window_left_beta)")]
    public void FastOpusUsesWholeRequestOverrideRatesAfterThe1mWindowLeftBeta() { }

    [Fact(Skip = OverrideSkip + ":792 a_base_only_override_bills_no_scheduled_tier_on_either_side_of_its_date)")]
    public void ABaseOnlyOverrideBillsNoScheduledTierOnEitherSideOfItsDate() { }

    [Fact(Skip = OverrideSkip + ":854 a_multiplier_only_override_keeps_the_claude_4_6_premium_tier)")]
    public void AMultiplierOnlyOverrideKeepsTheClaude46PremiumTier() { }

    [Fact(Skip = OverrideSkip + ":877 a_long_rate_only_override_keeps_the_scheduled_one_hour_write_rate)")]
    public void ALongRateOnlyOverrideKeepsTheScheduledOneHourWriteRate() { }

    [Fact(Skip = OverrideSkip + ":900 fast_mode_keeps_an_overrides_explicit_long_rates_before_ga)")]
    public void FastModeKeepsAnOverridesExplicitLongRatesBeforeGa() { }

    [Fact]
    public void AnthropicBilledClaude46UsageKeepsThePremiumBeforeGa()
    {
        PricingMap pricing = Offline();
        foreach (string model in new[] { "claude-sonnet-4-6", "anthropic/claude-sonnet-4.6" })
        {
            foreach ((BillingRoute route, string instant, double? premium) in new (BillingRoute, string, double?)[]
            {
                (BillingRoute.Direct("anthropic"), "2026-03-12T23:59:59Z", 6e-6),
                (BillingRoute.Direct("anthropic"), "2026-03-13T00:00:00Z", null),
                (BillingRoute.Direct("deepseek"), "2026-03-12T23:59:59Z", null),
                (BillingRoute.Foreign, "2026-03-12T23:59:59Z", null),
            })
            {
                PricingRate rates = pricing.ResolveOnRouteAt(model, [(model, MatchKind.Fuzzy)], route, Timestamp(instant))!.Value.Rates;
                double? longInput = rates.LongContext?.Rates.Input;
                if (longInput is { } rate && !(Math.Abs(rate - rates.Input) > PricingConstants.F64Epsilon))
                {
                    longInput = null;
                }
                Assert.Equal(premium, longInput);
            }
        }
    }
}
