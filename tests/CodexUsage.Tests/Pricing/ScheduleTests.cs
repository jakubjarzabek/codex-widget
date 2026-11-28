using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/schedule.rs. Tests whose subject is a user pricing override are skipped (out of scope).
public class ScheduleTests
{
    private const string OverrideSkip = "User pricing overrides are out of scope (schedule.rs";

    private static PricingMap DirectDeepseekPricing()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "deepseek/deepseek-v4-flash": {
                    "litellm_provider": "deepseek",
                    "input_cost_per_token": 0.00000014,
                    "output_cost_per_token": 0.00000028
                },
                "deepseek-v4-flash": {
                    "litellm_provider": "deepseek",
                    "input_cost_per_token": 0.00000014,
                    "output_cost_per_token": 0.00000028,
                    "cache_creation_input_token_cost": 0.000000123,
                    "cache_read_input_token_cost": 0.0000000028
                },
                "deepseek-v4-pro": {
                    "litellm_provider": "deepseek",
                    "input_cost_per_token": 0.000000435,
                    "output_cost_per_token": 0.00000087,
                    "cache_creation_input_token_cost": 0.000000456,
                    "cache_read_input_token_cost": 0.000000003625
                },
                "openrouter/deepseek-v4-flash": {
                    "input_cost_per_token": 0.000009,
                    "output_cost_per_token": 0.000010,
                    "cache_creation_input_token_cost": 0.000007,
                    "cache_read_input_token_cost": 0.000008
                },
                "openrouter/deepseek-v4-flash-vision-exp": {
                    "input_cost_per_token": 0.000009,
                    "output_cost_per_token": 0.000010
                }
            }
            """);
        return pricing;
    }

    private static PricingRate At(PricingMap map, string model, string instant) =>
        map.FindAt(model, Timestamp(instant)) ?? throw new Xunit.Sdk.XunitException(model + " at " + instant);

    [Fact]
    public void DeepseekFlashUsesCurrentPeakAndOffPeakRates()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string instant, double multiplier) in new[]
        {
            ("2026-11-18T00:59:59Z", 1.0), ("2026-11-18T01:00:00Z", 2.0), ("2026-11-18T03:59:59Z", 2.0),
            ("2026-11-18T04:00:00Z", 1.0), ("2026-11-18T05:59:59Z", 1.0), ("2026-11-18T06:00:00Z", 2.0),
            ("2026-11-18T09:59:59Z", 2.0), ("2026-11-18T10:00:00Z", 1.0), ("2026-11-21T02:00:00Z", 1.0),
            ("2026-11-22T07:00:00Z", 1.0), ("2026-11-18T09:00:00+08:00", 2.0),
        })
        {
            foreach (string model in new[] { "deepseek-flash", "deepseek/deepseek-flash" })
            {
                PricingRate rates = At(pricing, model, instant);
                foreach ((double actual, double offPeak) in new[]
                {
                    (rates.Input, 0.15), (rates.Output, 0.6), (rates.CacheCreate!.Value, 0.15), (rates.CacheRead!.Value, 0.003),
                })
                {
                    Assert.True(Math.Abs(actual * 1e6 - offPeak * multiplier) < 1e-12, model + " at " + instant);
                }
            }
        }
    }

    [Fact]
    public void DeepseekFlashSchedulePreservesHostedRates()
    {
        // The explicit-override half of deepseek_flash_schedule_preserves_hosted_rates_and_explicit_overrides is out of scope.
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "deepseek-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.0000003, "output_cost_per_token": 0.0000012},
                "openrouter/deepseek-flash": {"input_cost_per_token": 0.000002, "output_cost_per_token": 0.000003}
            }
            """);
        foreach (string instant in new[] { "2026-11-18T03:00:00Z", "2026-11-18T10:00:00Z" })
        {
            PricingRate hosted = At(pricing, "openrouter/deepseek-flash", instant);
            Assert.True(Math.Abs(hosted.Input * 1e6 - 2.0) < 1e-12);
            Assert.True(Math.Abs(hosted.Output * 1e6 - 3.0) < 1e-12);
        }
        Assert.True(pricing.FindHandle("deepseek-flash")!.Value.IsTimeDependent());
        Assert.False(pricing.FindHandle("openrouter/deepseek-flash")!.Value.IsTimeDependent());
        Assert.True(Math.Abs(pricing.Find("deepseek-flash")!.Value.Input * 1e6 - 0.3) < 1e-12);
    }

    private static readonly double[] LegacyV4FlashBefore = [0.14, 0.28, 0.0028];
    private static readonly double[] LegacyV4FlashPeak = [0.44, 1.32, 0.014];
    private static readonly double[] LegacyV4FlashOffPeak = [0.22, 0.66, 0.007];
    private static readonly double[] LegacyFlashPeak = [0.3, 1.2, 0.006];
    private static readonly double[] LegacyFlashOffPeak = [0.15, 0.6, 0.003];
    private static readonly string[] LegacyDeepseekFlashIds =
        ["deepseek-v4-flash", "deepseek/deepseek-v4-flash", "deepseek-v4-flash-vision-exp", "deepseek/deepseek-v4-flash-vision-exp"];

    private static void AssertDeepseekRates(PricingMap pricing, string model, string instant, double[] expected)
    {
        PricingRate rates = At(pricing, model, instant);
        foreach ((double actual, double want) in new[]
        {
            (rates.Input, expected[0]), (rates.Output, expected[1]), (rates.CacheCreate!.Value, expected[0]), (rates.CacheRead!.Value, expected[2]),
        })
        {
            Assert.True(Math.Abs(actual * 1e6 - want) < 1e-12, model + " at " + instant);
        }
    }

    [Fact]
    public void LegacyDeepseekFlashIdsKeepTheV4ScheduleBeforeSeptember10()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in LegacyDeepseekFlashIds)
        {
            AssertDeepseekRates(pricing, model, "2026-08-16T15:59:59Z", LegacyV4FlashBefore);
            AssertDeepseekRates(pricing, model, "2026-08-17T01:00:00Z", LegacyV4FlashPeak);
            AssertDeepseekRates(pricing, model, "2026-09-09T05:00:00Z", LegacyV4FlashOffPeak);
            AssertDeepseekRates(pricing, model, "2026-09-10T03:59:59Z", LegacyV4FlashPeak);
        }
    }

    [Fact]
    public void LegacyDeepseekFlashIdsBillAtFlashRatesFromSeptember10()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in LegacyDeepseekFlashIds)
        {
            AssertDeepseekRates(pricing, model, "2026-09-10T04:00:00Z", LegacyFlashOffPeak);
            AssertDeepseekRates(pricing, model, "2026-09-10T07:00:00Z", LegacyFlashPeak);
            AssertDeepseekRates(pricing, model, "2026-09-12T02:00:00Z", LegacyFlashOffPeak);
            AssertDeepseekRates(pricing, model, "2026-09-14T02:00:00Z", LegacyFlashPeak);
            AssertDeepseekRates(pricing, model, "2026-11-18T09:00:00+08:00", LegacyFlashPeak);
            AssertDeepseekRates(pricing, model, "2026-11-18T10:00:00Z", LegacyFlashOffPeak);
        }
    }

    [Fact]
    public void DeepseekV4ProKeepsItsOwnScheduleAfterTheFlashLaunch()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string instant, double[] expected) in new[]
        {
            ("2026-09-14T02:00:00Z", new[] { 1.32, 3.96, 0.044 }),
            ("2026-11-17T10:00:00Z", new[] { 0.66, 1.98, 0.022 }),
        })
        {
            PricingRate rates = At(pricing, "deepseek-v4-pro", instant);
            foreach ((double actual, double want) in new[] { (rates.Input, expected[0]), (rates.Output, expected[1]), (rates.CacheRead!.Value, expected[2]) })
            {
                Assert.True(Math.Abs(actual * 1e6 - want) < 1e-12, instant);
            }
        }
    }

    [Fact]
    public void RetiredDeepseekFlashIdsKeepHostedRatesAfterTheSwitch()
    {
        PricingMap pricing = DirectDeepseekPricing();
        foreach (string model in new[] { "openrouter/deepseek-v4-flash", "openrouter/deepseek-v4-flash-vision-exp" })
        {
            foreach (string instant in new[] { "2026-09-10T04:00:00Z", "2026-11-17T03:00:00Z" })
            {
                PricingRate reseller = At(pricing, model, instant);
                Assert.Equal(9.0, reseller.Input * 1e6);
                Assert.Equal(10.0, reseller.Output * 1e6);
            }
        }
    }

    [Fact]
    public void AppliesDeepseekV4RatesByEffectivePeriodForBothModels()
    {
        PricingMap pricing = DirectDeepseekPricing();
        foreach ((string instant, double[] flash, double[] pro) in new[]
        {
            ("2026-08-16T15:59:59Z", new[] { 0.14, 0.28, 0.0028 }, new[] { 0.435, 0.87, 0.003625 }),
            ("2026-08-16T16:00:00Z", new[] { 0.22, 0.66, 0.007 }, new[] { 0.66, 1.98, 0.022 }),
            ("2026-08-17T01:00:00Z", new[] { 0.44, 1.32, 0.014 }, new[] { 1.32, 3.96, 0.044 }),
            ("2026-09-10T00:59:59Z", new[] { 0.22, 0.66, 0.007 }, new[] { 0.66, 1.98, 0.022 }),
            ("2026-09-10T03:59:59.999Z", new[] { 0.44, 1.32, 0.014 }, new[] { 1.32, 3.96, 0.044 }),
            ("2026-09-10T04:00:00Z", new[] { 0.15, 0.6, 0.003 }, new[] { 0.66, 1.98, 0.022 }),
            ("2026-09-10T06:00:00Z", new[] { 0.3, 1.2, 0.006 }, new[] { 1.32, 3.96, 0.044 }),
        })
        {
            AssertDeepseekRates(pricing, "deepseek-v4-flash", instant, flash);
            AssertDeepseekRates(pricing, "deepseek-v4-pro", instant, pro);
        }
    }

    [Fact]
    public void DeepseekV4PeakWindowsAreUtcWeekdayHalfOpenAndOffsetAware()
    {
        PricingMap pricing = DirectDeepseekPricing();
        foreach ((string text, double expected) in new[]
        {
            ("2026-08-17T00:59:59Z", 0.22), ("2026-08-17T01:00:00Z", 0.44), ("2026-08-17T03:59:59Z", 0.44),
            ("2026-08-17T04:00:00Z", 0.22), ("2026-08-17T05:59:59Z", 0.22), ("2026-08-17T06:00:00Z", 0.44),
            ("2026-08-17T09:59:59Z", 0.44), ("2026-08-17T10:00:00Z", 0.22), ("2026-08-22T02:00:00Z", 0.22),
            ("2026-08-17T09:00:00+08:00", 0.44),
        })
        {
            Assert.True(Math.Abs(At(pricing, "deepseek-v4-flash", text).Input * 1e6 - expected) < 1e-12);
        }
    }

    [Fact]
    public void DeepseekV4ScheduleRequiresExactDirectModelNamesAndNormalizesCacheCreation()
    {
        PricingMap pricing = DirectDeepseekPricing();
        Assert.Equal(0.44, At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z").CacheCreate!.Value * 1e6);
        PricingRate reseller = At(pricing, "openrouter/deepseek-v4-flash", "2026-08-17T01:00:00Z");
        PricingRate dotted = At(pricing, "openrouter/deepseek.v4.flash", "2026-08-17T01:00:00Z");
        Assert.Equal(9.0, reseller.Input * 1e6);
        Assert.Equal(10.0, reseller.Output * 1e6);
        Assert.Equal(8.0, reseller.CacheRead!.Value * 1e6);
        Assert.Equal(7.0, reseller.CacheCreate!.Value * 1e6);
        Assert.Equal(9.0, dotted.Input * 1e6);
        Assert.Equal(10.0, dotted.Output * 1e6);
    }

    [Fact]
    public void FindAtAppliesDeepseekScheduleAfterModelAliasResolution()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("deepseek-latest", "deepseek-v4-flash"));
        PricingMap pricing = DirectDeepseekPricing();
        Assert.Equal(0.44, At(pricing, "deepseek-latest", "2026-08-17T01:00:00Z").Input * 1e6);
    }

    [Fact]
    public void FindAtAppliesDeepseekScheduleToSeparatorSpellingsOfDirectModels()
    {
        PricingMap pricing = DirectDeepseekPricing();
        foreach (string model in new[] { "deepseek.v4.flash", "deepseek@v4@flash" })
        {
            Assert.True(Math.Abs(At(pricing, model, "2026-08-17T01:00:00Z").Input * 1e6 - 0.44) < 1e-12, model);
        }
    }

    [Fact]
    public void ResolverTableSchedulesOnlyAVendorIdentityHit()
    {
        var map = new PricingMap();
        map.LoadJson("""
            {
                "deepseek-v4-flash": {"litellm_provider":"bedrock","input_cost_per_token":0.00000062,"output_cost_per_token":0.00000185},
                "deepseek/deepseek-v4-pro": {"litellm_provider":"deepseek","input_cost_per_token":0.00000132,"output_cost_per_token":0.00000396},
                "deepseek-v4-pro": {"litellm_provider":"deepseek","input_cost_per_token":0.00000132,"output_cost_per_token":0.00000396}
            }
            """);
        foreach ((string name, string model, (double, double) peak, (double, double) offPeak) in new[]
        {
            ("hosted_exact_is_static", "deepseek.v4.flash", (0.62, 1.85), (0.62, 1.85)),
            ("39_vendor_identity", "deepseek.v4.pro", (1.32, 3.96), (0.66, 1.98)),
            ("89_path_suffix_is_static", "host/deepseek/deepseek-v4-pro", (1.32, 3.96), (1.32, 3.96)),
            ("87_longer_fuzzy_is_static", "deepseek-v4-pro-20260812", (1.32, 3.96), (1.32, 3.96)),
        })
        {
            foreach ((string instant, (double In, double Out) expected) in new[] { ("2026-11-17T03:00:00Z", peak), ("2026-11-17T10:00:00Z", offPeak) })
            {
                PricingRate rates = At(map, model, instant);
                Assert.True(Math.Abs(rates.Input * 1e6 - expected.In) < 1e-12, name);
                Assert.True(Math.Abs(rates.Output * 1e6 - expected.Out) < 1e-12, name);
            }
        }
    }

    [Fact]
    public void TimeDependentPricingExcludesResellerModels()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("deepseek-latest", "deepseek-v4-flash"));
        PricingMap pricing = DirectDeepseekPricing();
        foreach (string model in new[] { "deepseek-v4-flash", "deepseek.v4.flash", "deepseek@v4@flash", "deepseek-latest", "deepseek/deepseek-v4-flash" })
        {
            Assert.True(pricing.FindHandle(model) is { } handle && handle.IsTimeDependent(), model);
        }
        foreach (string model in new[] { "openrouter/deepseek-v4-flash", "openrouter/deepseek.v4.flash", "gpt-5" })
        {
            Assert.False(pricing.FindHandle(model) is { } handle && handle.IsTimeDependent(), model);
        }
    }

    [Fact]
    public void FindAtReplacesStaleDeepseekLongContextRates()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "deepseek-v4-flash": {
                    "litellm_provider": "deepseek",
                    "input_cost_per_token": 0.00000014,
                    "output_cost_per_token": 0.00000028,
                    "cache_creation_input_token_cost": 0.00000014,
                    "cache_read_input_token_cost": 0.0000000028,
                    "input_cost_per_token_above_200k_tokens": 0.000009,
                    "output_cost_per_token_above_200k_tokens": 0.000010,
                    "cache_creation_input_token_cost_above_200k_tokens": 0.000011,
                    "cache_read_input_token_cost_above_200k_tokens": 0.000012
                }
            }
            """);
        PricingRate peak = At(pricing, "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.Equal(0.44e-6, peak.LongContext?.Rates.Input);
        Assert.Equal(1.32e-6, peak.LongContext?.Rates.Output);
        Assert.Equal(0.44e-6, peak.LongContext?.Rates.CacheCreate);
        Assert.Equal(0.014e-6, peak.LongContext?.Rates.CacheRead);
    }

    [Fact]
    public void OfflineEmbeddedPricingUsesTheDeepseekV4Schedule()
    {
        PricingRate flash = At(PricingMap.LoadEmbedded(), "deepseek-v4-flash", "2026-08-17T01:00:00Z");
        Assert.True(Math.Abs(flash.Input * 1e6 - 0.44) < 1e-12);
        Assert.True(Math.Abs(flash.Output * 1e6 - 1.32) < 1e-12);
        Assert.True(Math.Abs(flash.CacheRead!.Value * 1e6 - 0.014) < 1e-12);
    }

    [Fact]
    public void TimestampedCandidatesKeepExactProviderRatesAndScheduleDirectNames()
    {
        PricingMap pricing = DirectDeepseekPricing();
        long instant = Timestamp("2026-08-17T01:00:00Z");
        var (matched, provider) = pricing.ResolveAt(null,
            [("openrouter/deepseek.v4.flash", MatchKind.Exact), ("deepseek-v4-flash", MatchKind.Fuzzy)], instant)!.Value;
        Assert.Equal("openrouter/deepseek.v4.flash", matched);
        Assert.Equal(9e-6, provider.Input);
        var (matchedDirect, direct) = pricing.ResolveAt(null,
            [("unknown/deepseek-v4-flash", MatchKind.Exact), ("deepseek-v4-flash", MatchKind.Fuzzy)], instant)!.Value;
        Assert.Equal("deepseek-v4-flash", matchedDirect);
        Assert.Equal(0.44e-6, direct.Input);
    }

    private static double InputPerMillionOnRoute(PricingMap pricing, string model, string[] candidates, BillingRoute route, string instant)
    {
        var list = candidates.Select(name => (name, MatchKind.Fuzzy)).ToList();
        return pricing.ResolveOnRouteAt(model, list, route, Timestamp(instant))!.Value.Rates.Input * 1e6;
    }

    [Fact]
    public void BillingRouteDecidesDeepseekScheduleEligibility()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("deepseek-latest", "deepseek-v4-flash"));
        var qualifiedOnly = new PricingMap();
        qualifiedOnly.LoadJson("""{"deepseek/deepseek-v4-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.0000003, "output_cost_per_token": 0.0000012}}""");
        var bareOnly = new PricingMap();
        bareOnly.LoadJson("""{"deepseek-v4-flash": {"litellm_provider": "deepseek", "input_cost_per_token": 0.0000003, "output_cost_per_token": 0.0000012}}""");
        BillingRoute direct = BillingRoute.Direct("deepseek");
        BillingRoute foreign = BillingRoute.Foreign;
        string[] bareFirst = ["deepseek-v4-flash", "deepseek/deepseek-v4-flash"];
        foreach ((string name, PricingMap pricing, string model, string[] candidates, BillingRoute route, string instant, double expected) in new[]
        {
            ("direct_bare_before_cutoff", bareOnly, "deepseek-v4-flash", bareFirst, direct, "2026-08-16T15:59:59Z", 0.14),
            ("direct_bare_peak", bareOnly, "deepseek-v4-flash", bareFirst, direct, "2026-08-17T01:00:00Z", 0.44),
            ("direct_falls_back_to_qualified_row_off_peak", qualifiedOnly, "deepseek-v4-flash", bareFirst, direct, "2026-08-17T04:00:00Z", 0.22),
            ("direct_qualified_first_peak", bareOnly, "deepseek-v4-flash", new[] { "deepseek/deepseek-v4-flash", "deepseek-v4-flash" }, direct, "2026-08-17T01:00:00Z", 0.44),
            ("direct_alias_peak", bareOnly, "deepseek-latest", new[] { "deepseek-latest", "deepseek/deepseek-latest" }, direct, "2026-08-17T01:00:00Z", 0.44),
            ("foreign_missing_qualified_price_is_static_at_peak", bareOnly, "deepseek-v4-flash", new[] { "openrouter/deepseek-v4-flash", "deepseek-v4-flash" }, foreign, "2026-08-17T01:00:00Z", 0.3),
            ("foreign_missing_qualified_price_is_static_off_peak", bareOnly, "deepseek-v4-flash", new[] { "openrouter/deepseek-v4-flash", "deepseek-v4-flash" }, foreign, "2026-08-17T04:00:00Z", 0.3),
            ("foreign_missing_qualified_price_is_static_before_cutoff", bareOnly, "deepseek-v4-flash", new[] { "openrouter/deepseek-v4-flash", "deepseek-v4-flash" }, foreign, "2026-08-16T15:59:59Z", 0.3),
        })
        {
            double actual = InputPerMillionOnRoute(pricing, model, candidates, route, instant);
            Assert.True(Math.Abs(actual - expected) < 1e-12, name + ": " + actual);
        }
    }

    [Fact]
    public void GoogleSpellingsFollowTheAnnouncedGeminiPriceChanges()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, string instant, double input, double output) in new[]
        {
            ("gemini-4-argon", "2026-11-30T23:59:59Z", 2.0, 10.0),
            ("gemini-4-argon", "2026-12-01T00:00:00Z", 4.0, 20.0),
            ("google/gemini-4-argon", "2026-11-30T23:59:59Z", 2.0, 10.0),
            ("google/gemini-4-argon", "2026-12-01T00:00:00Z", 4.0, 20.0),
            ("google/gemini-4-carbon", "2026-12-01T00:00:00Z", 4.0, 20.0),
            ("gemini-3.8-flash", "2026-12-31T23:59:59Z", 0.75, 3.75),
            ("google/gemini-3.8-flash", "2027-01-01T00:00:00Z", 1.5, 7.5),
            ("gemini-3.6-flash", "2027-01-01T00:00:00Z", 1.5, 7.5),
            ("gemini-3.7-flash", "2026-12-31T23:59:59Z", 0.75, 3.75),
            ("google/gemini-3.7-flash", "2027-01-01T00:00:00Z", 1.5, 7.5),
            ("gemini-2.5-pro", "2026-11-30T23:59:59Z", 1.25, 10.0),
            ("gemini-2.5-pro", "2026-12-02T00:00:00Z", 0.75, 3.75),
            ("google/gemini-2.5-pro", "2027-01-02T00:00:00Z", 1.5, 7.5),
            ("gemini-2.5-flash", "2026-12-02T00:00:00Z", 0.3, 2.5),
            ("gemini-3.8-flash-tts", "2026-12-31T23:59:59Z", 0.5, 9.0),
            ("gemini-3.8-flash-tts", "2027-01-01T00:00:00Z", 1.0, 18.0),
            ("gemini-3.8-flash-lite-tts", "2027-01-01T00:00:00Z", 1.0, 12.0),
            ("gemini-robotics-er-2-preview", "2027-01-01T00:00:00Z", 2.0, 10.0),
            ("gemini-robotics-er-2-streaming-preview", "2026-12-31T23:59:59Z", 1.0, 5.0),
            ("gemini-robotics-er-2-streaming-preview", "2027-01-01T00:00:00Z", 2.0, 10.0),
        })
        {
            PricingRate rates = At(pricing, model, instant);
            Assert.Equal((input, output), (rates.Input * 1e6, rates.Output * 1e6));
        }
    }

    [Fact]
    public void UsageBilledByGoogleFollowsTheGeminiPriceChangeAndForeignHostsStayFlat()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string provider, string instant, double input) in new[]
        {
            ("google", "2026-11-30T23:59:59Z", 2.0), ("google", "2026-12-01T00:00:00Z", 4.0),
            ("gemini", "2026-12-01T00:00:00Z", 4.0), ("openrouter", "2026-12-01T00:00:00Z", 2.0),
        })
        {
            BillingRoute route = PricingMap.DirectBillingVendor(provider) is { } vendor ? BillingRoute.Direct(vendor) : BillingRoute.Foreign;
            (string, MatchKind)[] candidates = [(provider + "/gemini-4-argon", MatchKind.Exact), ("gemini-4-argon", MatchKind.Fuzzy)];
            var (_, rates) = pricing.ResolveOnRouteAt("gemini-4-argon", candidates, route, Timestamp(instant))!.Value;
            Assert.Equal(input, rates.Input * 1e6);
        }
    }

    [Fact]
    public void Gemini25ProKeepsItsLongContextTierUntilItIsRebilled()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        double? Tier(string instant) => At(pricing, "gemini-2.5-pro", instant).LongContext?.Rates.Input * 1e6;
        Assert.Equal(2.5, Tier("2026-11-30T23:59:59Z"));
        Assert.Equal(0.75, Tier("2026-12-02T00:00:00Z"));
    }

    [Fact]
    public void Gemini25KeepsItsPublishedRatesBeforeTheRebillingWhateverTheRowSays()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gemini/gemini-2.5-pro": {"litellm_provider": "gemini", "input_cost_per_token": 7.5e-7, "output_cost_per_token": 3.75e-6},
                "gemini/gemini-2.5-flash": {"litellm_provider": "gemini", "input_cost_per_token": 9e-7, "output_cost_per_token": 9e-6}
            }
            """);
        (double, double, double?) Rates(string model, string instant)
        {
            PricingRate found = At(pricing, model, instant);
            return (found.Input * 1e6, found.Output * 1e6, found.LongContext?.Rates.Input * 1e6);
        }
        Assert.Equal((1.25, 10.0, (double?)2.5), Rates("gemini-2.5-pro", "2026-11-30T23:59:59Z"));
        Assert.Equal((0.75, 3.75, (double?)0.75), Rates("gemini-2.5-pro", "2026-12-01T00:00:00Z"));
        Assert.Equal(0.3, Rates("gemini-2.5-flash", "2026-11-30T23:59:59Z").Item1);
        Assert.Equal(0.3, Rates("gemini-2.5-flash", "2026-12-01T00:00:00Z").Item1);
    }

    [Fact]
    public void AVendorsOwnProviderRouteAppliesOnlyThatVendorsSchedule()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        string model = "grok-code-fast-1";
        foreach ((BillingRoute route, double before, double after) in new[]
        {
            (BillingRoute.Direct("xai"), 0.2, 1.0), (BillingRoute.Direct("deepseek"), 1.0, 1.0), (BillingRoute.Foreign, 1.0, 1.0),
        })
        {
            foreach ((string instant, double expected) in new[] { ("2026-05-15T14:59:11Z", before), ("2026-05-15T14:59:12Z", after) })
            {
                double input = InputPerMillionOnRoute(pricing, model, [model], route, instant);
                Assert.True(Math.Abs(input - expected) < 1e-9, route + " " + instant + ": " + input);
            }
        }
    }

    [Fact(Skip = OverrideSkip + ":223 retired_deepseek_flash_override_keeps_flash_rates_for_unspecified_fields)")]
    public void RetiredDeepseekFlashOverrideKeepsFlashRatesForUnspecifiedFields() { }

    [Fact(Skip = OverrideSkip + ":530 user_deepseek_v4_overrides_remain_authoritative)")]
    public void UserDeepseekV4OverridesRemainAuthoritative() { }

    [Fact(Skip = OverrideSkip + ":552 partial_deepseek_v4_override_keeps_schedule_for_unspecified_fields)")]
    public void PartialDeepseekV4OverrideKeepsScheduleForUnspecifiedFields() { }

    [Fact(Skip = OverrideSkip + ":585 base_only_scheduled_override_replaces_the_schedule_above_the_long_context_split)")]
    public void BaseOnlyScheduledOverrideReplacesTheScheduleAboveTheLongContextSplit() { }

    [Fact(Skip = OverrideSkip + ":608 scheduled_override_precedence_selects_one_patch_without_inheriting_its_base_patch)")]
    public void ScheduledOverridePrecedenceSelectsOnePatchWithoutInheritingItsBasePatch() { }

    [Fact(Skip = OverrideSkip + ":688 scheduled_alias_override_preserves_duration_and_speed_fields_from_the_selected_patch)")]
    public void ScheduledAliasOverridePreservesDurationAndSpeedFieldsFromTheSelectedPatch() { }

    [Fact(Skip = OverrideSkip + ":851 user_overrides_take_precedence_over_the_route_schedule)")]
    public void UserOverridesTakePrecedenceOverTheRouteSchedule() { }

    [Fact(Skip = OverrideSkip + ":987 a_scheduled_override_bills_one_hour_writes_above_the_split_at_its_base_rate)")]
    public void AScheduledOverrideBillsOneHourWritesAboveTheSplitAtItsBaseRate() { }

    [Fact(Skip = OverrideSkip + ":1004 a_scheduled_override_tier_bills_one_hour_writes_at_the_scheduled_base_rate)")]
    public void AScheduledOverrideTierBillsOneHourWritesAtTheScheduledBaseRate() { }

    [Fact(Skip = OverrideSkip + ":1021 an_inherited_override_tier_bills_one_hour_writes_at_the_scheduled_base_rate)")]
    public void AnInheritedOverrideTierBillsOneHourWritesAtTheScheduledBaseRate() { }

    [Fact(Skip = OverrideSkip + ":1123 an_explicit_base_rate_override_wins_over_a_scheduled_tier_at_every_size)")]
    public void AnExplicitBaseRateOverrideWinsOverAScheduledTierAtEverySize() { }

    [Fact(Skip = OverrideSkip + ":1160 a_multiplier_only_override_keeps_the_scheduled_tier)")]
    public void AMultiplierOnlyOverrideKeepsTheScheduledTier() { }
}
