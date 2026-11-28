using System.Globalization;
using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;

namespace CodexUsage.Tests.Pricing;

// Port of the test helpers of pricing/tests.rs (impl PricingMap { find_at, ... } and the free functions).
internal static class PricingTestSupport
{
    internal static long Timestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();

    internal static IReadOnlyList<(string, MatchKind)> One(string model, MatchKind kind) => [(model, kind)];

    internal static PricingRate? FindAt(this PricingMap map, string model, long timestamp) =>
        map.ResolveAt(model, [(model, MatchKind.Fuzzy)], timestamp)?.Rates;

    internal static PricingRate? FindEntry(this PricingMap map, string model, MatchKind kind) =>
        map.ResolveAt(model, One(model, kind), null)?.Rates;

    internal static ulong? ContextLimitEntry(this PricingMap map, string model, MatchKind kind) =>
        map.ResolveContextLimit(model, kind, () => null);

    internal static PricingRate? FindWithLive(this PricingMap map, string model, Func<PricingMap?> live) =>
        map.ResolveRowWith(model, [(model, MatchKind.Fuzzy)], Lookup.Pricing, live) is { } found ? found.Found.Row.Rates() : null;

    internal static ulong? ContextLimitWithLive(this PricingMap map, string model, Func<PricingMap?> live) =>
        map.ResolveContextLimit(model, MatchKind.Fuzzy, live);

    internal static PricingMap WithLiveLayer(this PricingMap map, string model, Lookup lookup, Func<PricingMap?> live)
    {
        map.ResolveRowWith(model, [(model, MatchKind.Fuzzy)], lookup, live);
        return map;
    }

    internal static int Len(this PricingMap map)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (RowMatch found in map.Rows.Matches())
        {
            keys.Add(found.Key);
        }
        if (map.AvailableModelsDev() is { } modelsDev)
        {
            foreach (RowMatch found in modelsDev.Matches())
            {
                keys.Add(found.Key);
            }
        }
        return keys.Count;
    }

    internal static void InsertTestPricing(this PricingMap map, string key, PricingRate pricing)
    {
        Row row = map.RowsMut().Entries.GetOrInsert(key, () => new Row())!;
        row.Scope = Scope.Direct;
        row.Pricing = RowPricing.From(pricing);
    }

    internal static void InsertTestLimit(this PricingMap map, string key, ulong limit)
    {
        Row row = map.RowsMut().Entries.GetOrInsert(key, () => new Row())!;
        row.Scope = Scope.Direct;
        row.ContextLimit = limit;
    }

    internal static void MarkTestExactOnly(this PricingMap map, string key)
    {
        map.RowsMut().Entries.GetOrInsert(key, () => new Row())!.ExactOnly = true;
    }

    // tests.rs: online()
    internal static PricingMap Online(PricingMap primary)
    {
        PricingMap map = primary.WithUserOverrides();
        map.EnableModelsDevFallback = true;
        return map;
    }

    // tests.rs: layered()
    internal static PricingMap Layered(PricingMap primary, PricingMap? embeddedModelsDev)
    {
        PricingMap map = Online(primary);
        map.CompleteLayers(embeddedModelsDev ?? new PricingMap());
        return map;
    }

    // Port of cost.rs: calculate_cost_from_pricing for a request without a cache-creation breakdown.
    internal static double RequestCost(PricingRate pricing, ulong input, ulong output, ulong cacheRead, ulong cacheCreate, ulong cacheCreate1h = 0)
    {
        double cache1hRate = pricing.OneHourCacheCreationRate();
        double create = pricing.CacheCreationRate();
        double read = pricing.CacheReadRateAt(pricing.Input);
        if (pricing.LongContext is { Mode: LongContextMode.WholeRequest } context)
        {
            ulong contextTokens = input + cacheRead + cacheCreate + cacheCreate1h;
            LongContextRates rates = contextTokens > context.Threshold ? pricing.WholeRequestRates(context) : default;
            return input * (rates.Input ?? pricing.Input)
                + output * (rates.Output ?? pricing.Output)
                + cacheCreate * (rates.CacheCreate ?? create)
                + cacheCreate1h * (rates.CacheCreate1h ?? cache1hRate)
                + cacheRead * (rates.CacheRead ?? read);
        }
        LongContextRates tier = pricing.LongContext?.Rates ?? default;
        double? above1h = pricing.OneHourCacheCreationRateAbove200k();
        ulong threshold = pricing.LongContextSplitThreshold();
        return Tiered(input, pricing.Input, tier.Input, threshold)
            + Tiered(output, pricing.Output, tier.Output, threshold)
            + Tiered(cacheCreate, create, tier.CacheCreate, threshold)
            + Tiered(cacheCreate1h, cache1hRate, above1h, threshold)
            + Tiered(cacheRead, read, tier.CacheRead, threshold);
    }

    // Port of cost.rs: tiered_cost
    internal static double Tiered(ulong tokens, double baseRate, double? above, ulong threshold)
    {
        if (tokens == 0)
        {
            return 0.0;
        }
        if (above is { } rate && tokens > threshold)
        {
            return (threshold * baseRate) + ((tokens - threshold) * rate);
        }
        return tokens * baseRate;
    }

    // Port of cost.rs: price_entry for a Request entry with PriceTable::Calculate (cost_at_speed included).
    internal static double PriceEntry(
        PricingMap map,
        string model,
        IReadOnlyList<(string, MatchKind)> candidates,
        long? timestamp,
        ulong input,
        ulong output = 1_000,
        ulong cacheRead = 0,
        ulong create5m = 0,
        ulong create1h = 0,
        bool fast = false,
        MatchKind? singleKind = null)
    {
        var resolved = map.ResolveAt(model, candidates, timestamp);
        if (resolved is not { } found)
        {
            return 0.0;
        }
        PricingRate rates = found.Rates;
        double multiplier = fast ? rates.FastMultiplier : 1.0;
        return RequestCost(rates.AtSpeed(fast), input, output, cacheRead, create5m, create1h) * multiplier;
    }

    internal static double RequestCostFor(PricingMap map, string model, ulong input, bool fast = false, long? timestamp = null) =>
        PriceEntry(map, model, [(model, MatchKind.Fuzzy)], timestamp, input, fast: fast);

    // with_user_overrides([(key, patch), ...])
    internal static PricingMap WithOverrides(this PricingMap map, params (string Key, PricingOverride Value)[] items) =>
        map.WithUserOverrides(items.Select(item => new KeyValuePair<string, PricingOverride>(item.Key, item.Value)));

    // PricingMap::load_with_overrides(true, false, [...]): the offline map plus overrides
    internal static PricingMap OfflineWithOverrides(params (string Key, PricingOverride Value)[] items) =>
        PricingMap.Load(CodexUsage.PricingMode.Offline).WithOverrides(items);
}
