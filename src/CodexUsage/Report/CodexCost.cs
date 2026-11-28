using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Speed;
using PricingRates = CodexUsage.Pricing.Pricing;

namespace CodexUsage.Report;

// Port of cli types.rs: CostMode (default Auto; only Display differs from the others in the codex report).
internal enum CostMode
{
    Auto,
    Calculate,
    Display,
}

// Port of report/cost.rs and the cost helpers of report.rs
internal static class CodexCost
{
    // Port of report.rs: non_cached_input_tokens
    public static ulong NonCachedInputTokens(ulong inputTokens, ulong cachedInputTokens, ulong cacheCreationTokens) =>
        Sat.Sub(inputTokens, Sat.Add(cachedInputTokens, cacheCreationTokens));

    // Port of report.rs: calculate_codex_model_cost
    public static double CalculateCodexModelCost(string model, CodexModelUsage usage, PricingMap? pricing, CodexSpeedPolicy speed)
    {
        PricingHandle? handle = pricing?.FindHandle(model);
        if (handle is not { } h)
        {
            return 0.0;
        }
        if (usage.TimestampedUsage.Count != 0)
        {
            return JsonOutput.SumCosts(usage.TimestampedUsage.Select(entry =>
            {
                PricingRates rates = h.WithRatesAt(entry.Key);
                return CalculateCodexUsageCost(
                    entry.Value.Usage, entry.Value.TierUsage, entry.Value.ConfiguredCopyUsage, rates, speed);
            }));
        }
        PricingRates noTimestampRates = h.WithRatesAt(null);
        return CalculateCodexUsageCost(usage.Usage, usage.TierUsage, usage.ConfiguredCopyUsage, noTimestampRates, speed);
    }

    // Port of report.rs: calculate_group_cost
    public static double CalculateGroupCost(CodexGroup group, PricingMap? pricing, CodexSpeedPolicy speed) =>
        JsonOutput.SumCosts(group.Models.Select(entry => CalculateCodexModelCost(entry.Key, entry.Value, pricing, speed)));

    // Port of report.rs: codex_model_missing_pricing
    public static bool CodexModelMissingPricing(string model, CodexModelUsage usage, PricingMap? pricing)
    {
        ulong tokens = Math.Max(usage.TotalTokens, Sat.Add(usage.Usage.InputTokens, usage.Usage.OutputTokens));
        return pricing is not null && tokens != 0 && pricing.FindHandle(model) is null;
    }

    // Port of report.rs: codex_model_estimated
    public static bool CodexModelEstimated(string model, PricingMap? pricing) =>
        pricing?.FindHandle(model) is { } handle && handle.IsEstimate();

    // Port of report.rs: codex_missing_pricing_models (BTreeSet -> sorted unique)
    public static List<string> CodexMissingPricingModels(SortedDictionary<string, CodexGroup> groups, PricingMap? pricing)
    {
        var models = new SortedSet<string>(StringComparer.Ordinal);
        foreach (CodexGroup group in groups.Values)
        {
            foreach (var (model, usage) in group.Models)
            {
                if (CodexModelMissingPricing(model, usage, pricing))
                {
                    models.Add(model);
                }
            }
        }
        return [.. models];
    }

    // Port of report.rs: codex_estimated_models
    public static List<string> CodexEstimatedModels(SortedDictionary<string, CodexGroup> groups, PricingMap? pricing)
    {
        var models = new SortedSet<string>(StringComparer.Ordinal);
        foreach (CodexGroup group in groups.Values)
        {
            foreach (string model in group.Models.Keys)
            {
                if (CodexModelEstimated(model, pricing))
                {
                    models.Add(model);
                }
            }
        }
        return [.. models];
    }

    // Port of cost.rs: calculate_codex_usage_cost
    public static double CalculateCodexUsageCost(
        in CodexUsageBucket totalUsage,
        in TierBuckets tierUsage,
        SortedDictionary<ConfiguredTiers, CodexUsageBucket> configuredCopyUsage,
        PricingRates pricing,
        CodexSpeedPolicy speed)
    {
        double standardCost = CalculateCodexBucketCost(totalUsage, pricing);
        CodexUsageBucket empty = default;
        CodexUsageBucket flexUsage, fastUsage, ultrafastUsage;
        switch (speed.Forced)
        {
            case CodexServiceTier.Standard:
                return standardCost;
            case CodexServiceTier.Flex:
                (flexUsage, fastUsage, ultrafastUsage) = (totalUsage, empty, empty);
                break;
            case CodexServiceTier.Fast:
                (flexUsage, fastUsage, ultrafastUsage) = (empty, totalUsage, empty);
                break;
            case CodexServiceTier.Ultrafast:
                (flexUsage, fastUsage, ultrafastUsage) = (empty, empty, totalUsage);
                break;
            default:
            {
                // CodexSpeedPolicy::Auto
                TierBuckets tiers = tierUsage;
                (CodexServiceTier Tier, double Rate)[] rates =
                [
                    (CodexServiceTier.Flex, pricing.FlexMultiplier),
                    (CodexServiceTier.Fast, pricing.FastMultiplier),
                    (CodexServiceTier.Ultrafast, pricing.UltrafastMultiplier),
                    (CodexServiceTier.Standard, 1.0),
                ];
                foreach (var (configured, usage) in configuredCopyUsage)
                {
                    // Iterator::max_by keeps the last of equal maxima.
                    (CodexServiceTier Tier, double Rate)? best = null;
                    foreach (var candidate in rates)
                    {
                        if (!configured.Contains(candidate.Tier))
                        {
                            continue;
                        }
                        if (best is not { } current || TotalCmp(current.Rate, candidate.Rate) <= 0)
                        {
                            best = candidate;
                        }
                    }
                    if (best is { } chosen)
                    {
                        tiers[chosen.Tier] += usage;
                    }
                }
                flexUsage = tiers[CodexServiceTier.Flex];
                fastUsage = tiers[CodexServiceTier.Fast];
                ultrafastUsage = tiers[CodexServiceTier.Ultrafast];
                break;
            }
        }
        return standardCost
            + CalculateCodexBucketCost(flexUsage, pricing) * (pricing.FlexMultiplier - 1.0)
            + CalculateCodexBucketCost(fastUsage, pricing) * (pricing.FastMultiplier - 1.0)
            + CalculateCodexBucketCost(ultrafastUsage, pricing)
                * (pricing.UltrafastMultiplier - 1.0);
    }

    // Port of f64::total_cmp
    private static int TotalCmp(double left, double right)
    {
        long l = BitConverter.DoubleToInt64Bits(left);
        long r = BitConverter.DoubleToInt64Bits(right);
        l ^= (long)((ulong)(l >> 63) >> 1);
        r ^= (long)((ulong)(r >> 63) >> 1);
        return l.CompareTo(r);
    }

    // Port of cost.rs: calculate_codex_bucket_cost
    private static double CalculateCodexBucketCost(in CodexUsageBucket usage, PricingRates pricing)
    {
        double cacheRead = pricing.CacheReadRateAt(pricing.Input);
        double cacheCreation = pricing.CacheCreationRate();
        LongContextRates rates = pricing.LongContext is { } context
            ? pricing.WholeRequestRates(context)
            : default;
        double longInputRate = rates.Input ?? pricing.Input;
        double longOutputRate = rates.Output ?? pricing.Output;
        double longCacheRead = rates.CacheRead ?? cacheRead;
        double longCacheCreationRate = rates.CacheCreate ?? cacheCreation;
        ulong longInput = Math.Min(usage.LongContextInputTokens, usage.InputTokens);
        ulong longCached = Math.Min(
            Math.Min(usage.LongContextCachedInputTokens, usage.CachedInputTokens),
            longInput);
        ulong longCacheCreation = Math.Min(
            Math.Min(usage.LongContextCacheCreationTokens, usage.CacheCreationTokens),
            Sat.Sub(longInput, longCached));
        ulong longOutput = Math.Min(usage.LongContextOutputTokens, usage.OutputTokens);
        ulong shortCached = Sat.Sub(usage.CachedInputTokens, longCached);
        ulong shortCacheCreation = Sat.Sub(usage.CacheCreationTokens, longCacheCreation);
        ulong shortNonCached = Sat.Sub(
            Sat.Sub(usage.InputTokens, longInput),
            Sat.Add(shortCached, shortCacheCreation));
        ulong longNonCached = Sat.Sub(longInput, Sat.Add(longCached, longCacheCreation));
        return (double)shortNonCached * pricing.Input
            + (double)shortCached * cacheRead
            + (double)shortCacheCreation * cacheCreation
            + (double)(usage.OutputTokens - longOutput) * pricing.Output
            + (double)longNonCached * longInputRate
            + (double)longCached * longCacheRead
            + (double)longCacheCreation * longCacheCreationRate
            + (double)longOutput * longOutputRate;
    }
}
