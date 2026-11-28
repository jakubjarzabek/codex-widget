using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// The user-override tests of long_context.rs, schedule.rs and names.rs (they were skipped until user overrides landed).
public class OverrideScenarioTests
{
    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    private static PricingRate At(PricingMap map, string model, string instant) =>
        map.FindAt(model, Timestamp(instant)) ?? throw new Xunit.Sdk.XunitException(model + " at " + instant);

    private static PricingMap DirectDeepseekPricing()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "deepseek/deepseek-v4-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.00000014, "output_cost_per_token": 0.00000028},
                "deepseek-v4-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.00000014, "output_cost_per_token": 0.00000028,
                    "cache_creation_input_token_cost": 0.000000123, "cache_read_input_token_cost": 0.0000000028},
                "deepseek-v4-pro": {"litellm_provider": "deepseek", "input_cost_per_token": 0.000000435, "output_cost_per_token": 0.00000087,
                    "cache_creation_input_token_cost": 0.000000456, "cache_read_input_token_cost": 0.000000003625},
                "openrouter/deepseek-v4-flash": {"input_cost_per_token": 0.000009, "output_cost_per_token": 0.000010,
                    "cache_creation_input_token_cost": 0.000007, "cache_read_input_token_cost": 0.000008},
                "openrouter/deepseek-v4-flash-vision-exp": {"input_cost_per_token": 0.000009, "output_cost_per_token": 0.000010}
            }
            """);
        return pricing;
    }

    private static double Cost(PricingMap pricing, string model, ulong input, bool fast = false, long? timestamp = null) =>
        RequestCostFor(pricing, model, input, fast, timestamp);

    // ---- long_context.rs ----

    [Fact]
    public void AnOverrideTierUsesItsCatalogueVendorsBillingModeAndThreshold()
    {
        var catalogue = new PricingMap();
        catalogue.LoadJson("""
            {
                "proxy/gemini-flat": {"litellm_provider": "proxy", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "flat-marginal": {"litellm_provider": "deepseek", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "flat-openai": {"litellm_provider": "openai", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "proxy/gemini-tiered": {"litellm_provider": "proxy", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6, "input_cost_per_token_above_200k_tokens": 4e-6},
                "proxy/grok-tiered": {"litellm_provider": "proxy", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6, "input_cost_per_token_above_200k_tokens": 4e-6},
                "tiered-marginal": {"litellm_provider": "deepseek", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6, "input_cost_per_token_above_200k_tokens": 4e-6}
            }
            """);
        var secondary = new PricingMap();
        secondary.LoadModelsDevJsonMissing("""
            {
                "gemini-secondary-flat": {"provider": "proxy", "cost": {"input": 1, "output": 2}},
                "gemini-secondary-tiered": {"provider": "proxy", "cost": {"input": 1, "output": 2,
                    "tiers": [{"input": 4, "tier": {"type": "context", "size": 128000}}]}},
                "secondary-published": {"provider": "minimax", "cost": {"input": 1, "output": 2,
                    "tiers": [{"input": 4, "tier": {"type": "context", "size": 128000}}]}}
            }
            """);
        PricingMap layered = Layered(catalogue, secondary);
        var overrideValue = new PricingOverride { InputCostPerTokenAbove200kTokens = 3e-6, OutputCostPerTokenAbove200kTokens = 5e-6 };
        foreach ((string model, ulong threshold, double[] expected) in new (string, ulong, double[])[]
        {
            ("proxy/gemini-flat", 200_000, [0.202, 0.605003]),
            ("flat-marginal", 200_000, [0.202, 0.202003]),
            ("flat-openai", 200_000, [0.202, 0.202003]),
            ("proxy/gemini-tiered", 200_000, [0.202, 0.605003]),
            ("proxy/grok-tiered", 199_999, [0.201999, 0.605]),
            ("tiered-marginal", 200_000, [0.202, 0.202003]),
            ("gemini-secondary-flat", 200_000, [0.202, 0.605003]),
            ("gemini-secondary-tiered", 128_000, [0.13, 0.389003]),
            ("secondary-published", 128_000, [0.13, 0.389003]),
        })
        {
            PricingMap pricing = layered.WithOverrides((model, overrideValue));
            foreach ((ulong input, double want) in new[] { (threshold, expected[0]), (threshold + 1, expected[1]) })
            {
                double cost = Cost(pricing, model, input);
                Assert.True(Math.Abs(cost - want) < 1e-9, model + ", " + input + ": " + cost + " != " + want);
            }
        }
    }

    [Fact]
    public void OverrideTierMetadataFollowsNormalizedModelIdsAndUsesTheDefaultCutoff()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""{"custom-gemini-v1": {"litellm_provider": "gemini", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6}}""");
        var overrideValue = new PricingOverride
        {
            InputCostPerToken = 1e-6, OutputCostPerToken = 2e-6, InputCostPerTokenAbove200kTokens = 3e-6, OutputCostPerTokenAbove200kTokens = 5e-6,
        };
        foreach (string model in new[]
        {
            "[agent] custom.gemini.v1", "xai/custom-untiered", "anthropic-claude-sonnet-private", "anthropic@claude-sonnet-private",
            "databricks-claude-sonnet-4-6", "anthropic--claude-4.6-sonnet", "databricks/databricks-grok-4-6",
        })
        {
            PricingMap overridden = pricing.WithOverrides((model, overrideValue));
            foreach ((ulong input, double expected) in new[] { (200_000UL, 0.202), (300_000UL, 0.905) })
            {
                double cost = Cost(overridden, model, input);
                Assert.True(Math.Abs(cost - expected) < 1e-9, model + ", " + input + ": " + cost + " != " + expected);
            }
        }
    }

    [Fact]
    public void FastOpusUsesWholeRequestOverrideRatesAfterThe1mWindowLeftBeta()
    {
        var overrideValue = new PricingOverride { InputCostPerTokenAbove200kTokens = 8e-6 };
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides(("claude-opus-4-6", overrideValue));
        foreach ((ulong input, double expected) in new[] { (199_999UL, 6.14997), (200_000UL, 6.15), (300_000UL, 14.55) })
        {
            double cost = Cost(pricing, "claude-opus-4-6", input, true, Timestamp("2026-03-13T00:00:00Z"));
            Assert.True(Math.Abs(cost - expected) < 1e-9, input + ": " + cost + " != " + expected);
        }
    }

    private static double LongRequestCostWithOverride(string model, double input, double output, string instant)
    {
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides((model, new PricingOverride { InputCostPerToken = input, OutputCostPerToken = output }));
        return Cost(pricing, model, 300_000, timestamp: Timestamp(instant));
    }

    [Fact]
    public void ABaseOnlyOverrideBillsNoScheduledTierOnEitherSideOfItsDate()
    {
        double expected = 300_000.0 * 4e-6 + 1_000.0 * 20e-6;
        foreach (string instant in new[] { "2026-03-12T00:00:00Z", "2026-03-13T00:00:00Z" })
        {
            double cost = LongRequestCostWithOverride("claude-sonnet-4-6", 4e-6, 20e-6, instant);
            Assert.True(Math.Abs(cost - expected) < 1e-9, instant + ": " + cost + " != " + expected);
        }
        expected = 300_000.0 * 1e-6 + 1_000.0 * 2e-6;
        foreach (string instant in new[] { "2026-08-01T00:00:00Z", "2026-11-17T03:00:00Z" })
        {
            double cost = LongRequestCostWithOverride("deepseek-v4-pro", 1e-6, 2e-6, instant);
            Assert.True(Math.Abs(cost - expected) < 1e-9, "deepseek " + instant + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void AMultiplierOnlyOverrideKeepsTheClaude46PremiumTier()
    {
        PricingMap overridden = PricingMap.LoadEmbedded().WithOverrides(("claude-sonnet-4-6", new PricingOverride { FastMultiplier = 2.0 }));
        PricingMap plain = PricingMap.LoadEmbedded();
        string instant = "2026-03-12T00:00:00Z";
        PricingRate scheduled = At(plain, "claude-sonnet-4-6", instant);
        PricingRate rates = At(overridden, "claude-sonnet-4-6", instant);
        Assert.Equal(scheduled.LongContext, rates.LongContext);
        Assert.Equal(12e-6, rates.LongContext?.Rates.CacheCreate1h);
        Assert.Equal(2.0, rates.FastMultiplier);
    }

    [Fact]
    public void ALongRateOnlyOverrideKeepsTheScheduledOneHourWriteRate()
    {
        var overrideValue = new PricingOverride { InputCostPerTokenAbove200kTokens = 7e-6 };
        foreach ((string model, string instant, double? oneHour) in new (string, string, double?)[]
        {
            ("claude-sonnet-4-6", "2026-03-12T00:00:00Z", 12e-6),
            ("grok-code-fast-1", "2026-05-16T00:00:00Z", null),
        })
        {
            PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides((model, overrideValue));
            LongContext context = At(pricing, model, instant).LongContext!.Value;
            Assert.Equal(7e-6, context.Rates.Input);
            Assert.Equal(oneHour, context.Rates.CacheCreate1h);
        }
    }

    [Fact]
    public void FastModeKeepsAnOverridesExplicitLongRatesBeforeGa()
    {
        string model = "claude-opus-4-6";
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides((model, new PricingOverride { InputCostPerTokenAbove200kTokens = 8e-6 }));
        long instant = Timestamp("2026-03-12T12:00:00Z");
        double cost = PriceEntry(pricing, model, [(model, MatchKind.Fuzzy)], instant, 300_000, 1_000, 0, 0, 10_000, fast: true);
        PricingRate fastRates = pricing.FindAt(model, instant)!.Value.AtSpeed(true);
        Assert.Equal(10e-6, fastRates.OneHourCacheCreationRateAbove200k());
        double expected = (300_000.0 * 8e-6 + 1_000.0 * 25e-6 + 10_000.0 * 10e-6) * 6.0;
        Assert.True(Math.Abs(cost - expected) < 1e-9, cost + " != " + expected);
    }

    // ---- schedule.rs ----

    [Fact]
    public void DeepseekFlashScheduleKeepsHostedRatesAndExplicitOverrides()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "deepseek-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.0000003, "output_cost_per_token": 0.0000012},
                "openrouter/deepseek-flash": {"input_cost_per_token": 0.000002, "output_cost_per_token": 0.000003}
            }
            """);
        PricingMap overridden = pricing.WithOverrides(("deepseek-flash", new PricingOverride { InputCostPerToken = 9e-6 }));
        foreach ((string instant, double outputPerMillion) in new[] { ("2026-11-18T03:00:00Z", 1.2), ("2026-11-18T10:00:00Z", 0.6) })
        {
            PricingRate hosted = At(pricing, "openrouter/deepseek-flash", instant);
            Assert.True(Math.Abs(hosted.Input * 1e6 - 2.0) < 1e-12);
            Assert.True(Math.Abs(hosted.Output * 1e6 - 3.0) < 1e-12);
            PricingRate direct = At(overridden, "deepseek-flash", instant);
            Assert.True(Math.Abs(direct.Input * 1e6 - 9.0) < 1e-12);
            Assert.True(Math.Abs(direct.Output * 1e6 - outputPerMillion) < 1e-12);
        }
    }

    [Fact]
    public void RetiredDeepseekFlashOverrideKeepsFlashRatesForUnspecifiedFields()
    {
        PricingMap pricing = OfflineWithOverrides(("deepseek-v4-flash", new PricingOverride { InputCostPerToken = 9e-6 }));
        PricingRate before = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.Equal(9.0, before.Input * 1e6);
        Assert.Equal(1.32, before.Output * 1e6);
        Assert.Equal(0.014, before.CacheRead!.Value * 1e6);
        PricingRate peak = At(pricing, "deepseek-v4-flash", "2026-09-14T02:00:00Z");
        Assert.Equal(9.0, peak.Input * 1e6);
        Assert.Equal(1.2, peak.Output * 1e6);
        Assert.Equal(0.006, peak.CacheRead!.Value * 1e6);
        Assert.Equal(0.3, peak.CacheCreate!.Value * 1e6);
        PricingRate offPeak = At(pricing, "deepseek-v4-flash", "2026-09-14T04:00:00Z");
        Assert.Equal(9.0, offPeak.Input * 1e6);
        Assert.Equal(0.6, offPeak.Output * 1e6);
        Assert.Equal(0.003, offPeak.CacheRead!.Value * 1e6);
        Assert.Equal(0.15, offPeak.CacheCreate!.Value * 1e6);
    }

    private static PricingOverride FullFlashOverride => new()
    {
        InputCostPerToken = 9e-6, OutputCostPerToken = 10e-6, CacheCreationInputTokenCost = 7e-6, CacheReadInputTokenCost = 8e-6,
    };

    [Fact]
    public void UserDeepseekV4OverridesRemainAuthoritative()
    {
        PricingMap pricing = OfflineWithOverrides(("deepseek-v4-flash", FullFlashOverride));
        PricingRate flash = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.Equal(9.0, flash.Input * 1e6);
        Assert.Equal(10.0, flash.Output * 1e6);
        Assert.Equal(8.0, flash.CacheRead!.Value * 1e6);
        Assert.Equal(7.0, flash.CacheCreate!.Value * 1e6);
    }

    [Fact]
    public void PartialDeepseekV4OverrideKeepsScheduleForUnspecifiedFields()
    {
        PricingMap pricing = OfflineWithOverrides(("deepseek-v4-flash", new PricingOverride { InputCostPerToken = 9e-6 }));
        PricingRate peak = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.Equal(9.0, peak.Input * 1e6);
        Assert.Equal(1.32, peak.Output * 1e6);
        Assert.Equal(0.014, peak.CacheRead!.Value * 1e6);
        Assert.Equal(0.44, peak.CacheCreate!.Value * 1e6);
        LongContextRates longContext = peak.LongContext!.Value.Rates;
        Assert.Equal(9e-6, longContext.Input);
        Assert.Equal(1.32e-6, longContext.Output);
        Assert.Equal(0.44e-6, longContext.CacheCreate);
        Assert.Equal(0.014e-6, longContext.CacheRead);
        PricingRate offPeak = At(pricing, "deepseek-v4-flash", "2026-08-17T04:00:00Z");
        Assert.Equal(9.0, offPeak.Input * 1e6);
        Assert.Equal(0.66, offPeak.Output * 1e6);
        Assert.Equal(0.007, offPeak.CacheRead!.Value * 1e6);
        Assert.Equal(0.22, offPeak.CacheCreate!.Value * 1e6);
    }

    [Fact]
    public void BaseOnlyScheduledOverrideReplacesTheScheduleAboveTheLongContextSplit()
    {
        PricingMap pricing = OfflineWithOverrides(("deepseek-v4-flash", FullFlashOverride));
        LongContextRates rates = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z").LongContext!.Value.Rates;
        Assert.Equal(9e-6, rates.Input);
        Assert.Equal(10e-6, rates.Output);
        Assert.Equal(7e-6, rates.CacheCreate);
        Assert.Equal(8e-6, rates.CacheRead);
    }

    [Fact]
    public void ScheduledOverridePrecedenceSelectsOnePatchWithoutInheritingItsBasePatch()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("scheduled-alias", "deepseek.v4.flash"));
        PricingMap baseMap = DirectDeepseekPricing();
        PricingMap pricing = baseMap.WithOverrides(
            ("deepseek-v4-flash", new PricingOverride { OutputCostPerToken = 19.0 }),
            ("deepseek.v4.flash", new PricingOverride { CacheReadInputTokenCost = 0.0 }),
            ("scheduled-alias", new PricingOverride { InputCostPerToken = 7.0 }));
        string instant = "2026-08-17T01:00:00Z";
        PricingRate alias = At(pricing, "scheduled-alias", instant);
        Assert.Equal(7.0, alias.Input);
        Assert.Equal(1.32e-6, alias.Output);
        Assert.Equal(0.014e-6, alias.CacheRead);
        PricingRate resolved = At(pricing, "deepseek.v4.flash", instant);
        Assert.Equal(0.44e-6, resolved.Input);
        Assert.Equal(0.0, resolved.CacheRead);
        PricingRate direct = At(pricing, "deepseek-v4-flash", instant);
        Assert.Equal(19.0, direct.Output);
        Assert.Equal(19.0, resolved.Output);
        Assert.Equal(0.0, direct.CacheRead);
        Assert.True(pricing.HasUserOverride("scheduled-alias"));
        Assert.False(baseMap.HasUserOverride("deepseek-v4-flash"));
    }

    [Fact]
    public void ScheduledAliasOverridePreservesDurationAndSpeedFieldsFromTheSelectedPatch()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("deepseek-v4-flash", "custom-base"));
        PricingMap baseMap = DirectDeepseekPricing();
        var value = new PricingOverride
        {
            InputCostPerToken = 1.0, OutputCostPerToken = 2.0, CacheCreationInputTokenCost = 3.0, CacheReadInputTokenCost = 4.0,
            InputCostPerTokenAbove200kTokens = 5.0, OutputCostPerTokenAbove200kTokens = 6.0,
            CacheCreationInputTokenCostAbove200kTokens = 7.0, CacheReadInputTokenCostAbove200kTokens = 8.0,
            CacheCreationInputTokenCostAbove1hr = 13.0, FastMultiplier = 3.0, FlexMultiplier = 0.4,
        };
        PricingMap pricing = baseMap.WithOverrides(("custom-base", value));
        PricingRate scheduled = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.Equal(1.0, scheduled.Input);
        Assert.Equal(2.0, scheduled.Output);
        Assert.Equal(3.0, scheduled.CacheCreate);
        Assert.Equal(4.0, scheduled.CacheRead);
        LongContextRates rates = scheduled.LongContext!.Value.Rates;
        Assert.Equal(5.0, rates.Input);
        Assert.Equal(6.0, rates.Output);
        Assert.Equal(7.0, rates.CacheCreate);
        Assert.Equal(8.0, rates.CacheRead);
        Assert.Equal(13.0, scheduled.CacheCreate1h);
        Assert.Equal(3.0, scheduled.FastMultiplier);
        Assert.Equal(0.4, scheduled.FlexMultiplier);
    }

    [Fact]
    public void UserOverridesTakePrecedenceOverTheRouteSchedule()
    {
        string model = "deepseek-v4-flash";
        PricingMap pricing = DirectDeepseekPricing().WithOverrides((model, new PricingOverride { InputCostPerToken = 9e-6 }));
        (string, MatchKind)[] candidates = [(model, MatchKind.Fuzzy)];
        long instant = Timestamp("2026-08-17T01:00:00Z");
        PricingRate direct = pricing.ResolveOnRouteAt(model, candidates, BillingRoute.Direct("deepseek"), instant)!.Value.Rates;
        Assert.Equal(9.0, direct.Input * 1e6);
        Assert.True(Math.Abs(direct.Output * 1e6 - 1.32) < 1e-12);
        PricingRate foreign = pricing.ResolveOnRouteAt(model, candidates, BillingRoute.Foreign, instant)!.Value.Rates;
        Assert.Equal(9.0, foreign.Input * 1e6);
        Assert.True(Math.Abs(foreign.Output * 1e6 - 0.28) < 1e-12);
    }

    [Fact]
    public void AScheduledOverrideBillsOneHourWritesAboveTheSplitAtItsBaseRate()
    {
        string model = "deepseek-v4-flash";
        PricingMap pricing = DirectDeepseekPricing().WithOverrides((model, new PricingOverride
        {
            InputCostPerToken = 50e-6, CacheCreationInputTokenCostAbove1hr = 10e-6,
        }));
        PricingHandle handle = pricing.FindHandle(model)!.Value;
        Assert.True(handle.IsTimeDependent());
        Assert.Equal(10e-6, handle.WithRatesAt(Timestamp("2026-11-17T10:00:00Z")).OneHourCacheCreationRateAbove200k());
    }

    [Fact]
    public void AScheduledOverrideTierBillsOneHourWritesAtTheScheduledBaseRate()
    {
        string model = "deepseek-v4-flash";
        PricingMap pricing = DirectDeepseekPricing().WithOverrides((model, new PricingOverride
        {
            OutputCostPerToken = 1e-6, InputCostPerTokenAbove200kTokens = 1e-6,
        }));
        PricingRate rates = pricing.FindHandle(model)!.Value.WithRatesAt(Timestamp("2026-08-20T12:00:00Z"));
        Assert.Equal(0.22e-6, rates.Input);
        Assert.Equal(0.22e-6, rates.OneHourCacheCreationRateAbove200k());
    }

    [Fact]
    public void AnInheritedOverrideTierBillsOneHourWritesAtTheScheduledBaseRate()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("scheduled-tier-child", "deepseek-v4-flash"));
        PricingMap pricing = DirectDeepseekPricing().WithOverrides(
            ("deepseek-v4-flash", new PricingOverride { OutputCostPerToken = 1e-6, InputCostPerTokenAbove200kTokens = 1e-6 }),
            ("scheduled-tier-child", new PricingOverride { MaxInputTokens = 500_000 }));
        PricingRate rates = pricing.FindHandle("scheduled-tier-child")!.Value.WithRatesAt(Timestamp("2026-08-20T12:00:00Z"));
        Assert.Equal((0.22e-6, (double?)1e-6), (rates.Input, rates.LongContext?.Rates.Input));
        Assert.Equal(0.22e-6, rates.OneHourCacheCreationRateAbove200k());
    }

    [Fact]
    public void AnExplicitBaseRateOverrideWinsOverAScheduledTierAtEverySize()
    {
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides(("grok-code-fast-1", new PricingOverride { InputCostPerToken = 0.5e-6 }));
        foreach ((string instant, double expected) in new[]
        {
            ("2026-05-15T14:59:11Z", 250_000.0 * 0.5e-6 + 1_000.0 * 1.5e-6),
            ("2026-05-15T14:59:12Z", 250_000.0 * 0.5e-6 + 1_000.0 * 2e-6),
        })
        {
            double cost = Cost(pricing, "grok-code-fast-1", 250_000, timestamp: Timestamp(instant));
            Assert.True(Math.Abs(cost - expected) < 1e-9, instant + ": " + cost + " != " + expected);
        }
    }

    [Fact]
    public void AMultiplierOnlyOverrideKeepsTheScheduledTier()
    {
        PricingMap pricing = PricingMap.LoadEmbedded().WithOverrides(("grok-code-fast-1", new PricingOverride { FastMultiplier = 2.0 }));
        PricingMap plain = PricingMap.LoadEmbedded();
        (string, MatchKind)[] candidates = [("grok-code-fast-1", MatchKind.Fuzzy)];
        long instant = Timestamp("2026-05-16T00:00:00Z");
        PricingRate overridden = pricing.ResolveAt("grok-code-fast-1", candidates, instant)!.Value.Rates;
        PricingRate scheduled = plain.ResolveAt("grok-code-fast-1", candidates, instant)!.Value.Rates;
        Assert.Equal(scheduled.LongContext, overridden.LongContext);
        Assert.Equal(2.0, overridden.FastMultiplier);
    }

    // ---- names.rs ----

    [Fact]
    public void AnAliasToAGoogleSpellingReachesTheGeminiRowWhenResolvingAndAsAnOverrideBase()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-model", "google/gemini-4-argon"));
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate resolved = pricing.FindAt("private-model", Timestamp("2026-12-02T00:00:00Z"))!.Value;
        Assert.Equal((4.0, 20.0), (resolved.Input * 1e6, resolved.Output * 1e6));
        PricingRate overridden = F(pricing.WithOverrides(("private-model", new PricingOverride { InputCostPerToken = 50e-6 })), "private-model");
        Assert.Equal((50e-6, 10e-6), (overridden.Input, overridden.Output));
    }
}
