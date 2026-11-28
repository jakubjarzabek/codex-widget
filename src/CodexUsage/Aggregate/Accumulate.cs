using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Pricing;

namespace CodexUsage.Aggregate;

// Port of intern.rs: StringInterner (StringId is a 0-based index here)
internal sealed class StringInterner<T>
{
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    public readonly List<T> Values = new();

    public int Intern(string value, Func<T> create)
    {
        if (_ids.TryGetValue(value, out var id))
        {
            return id;
        }
        id = Values.Count;
        Values.Add(create());
        _ids[value] = id;
        return id;
    }
}

// Port of accumulate.rs: CodexModel
internal sealed class CodexModel
{
    public required string Name;
    public ulong LongContextThreshold;
    public bool TimeDependent;
}

// Port of accumulate.rs: CodexModels
internal sealed class CodexModels
{
    private readonly Dictionary<string, int> _logged = new(StringComparer.Ordinal);
    public readonly StringInterner<CodexModel> Resolved = new();

    // Port of accumulate.rs: CodexModels::intern
    public int Intern(string logged, PricingMap? pricing)
    {
        if (_logged.TryGetValue(logged, out var cached))
        {
            return cached;
        }
        string model;
        PricingHandle? price;
        if (pricing is not null)
        {
            var identity = pricing.PricingIdentity(logged);
            (model, price) = (identity.Name, identity.Handle);
        }
        else
        {
            (model, price) = (ModelAliases.ResolveModelName(logged), null);
        }
        var id = Resolved.Intern(model, () => new CodexModel
        {
            Name = model,
            LongContextThreshold = price is { } handle
                ? handle.WithRatesAt(null).LongContextSplitThreshold()
                : PricingConstants.DefaultLongContextThresholdTokens,
            TimeDependent = price is { } h && h.IsTimeDependent(),
        });
        _logged[logged] = id;
        return id;
    }
}

// Port of accumulate.rs: accumulate_codex_usage_into_group & friends
internal static class Accumulate
{
    // Port of accumulate.rs: accumulate_codex_usage_into_group
    public static void AccumulateCodexUsageIntoGroup(
        CodexGroup group, CodexRawUsage @event, CodexModel model, long timestamp, CodexAttribution attribution)
    {
        group.InputTokens = Sat.Add(group.InputTokens, @event.InputTokens);
        group.CachedInputTokens = Sat.Add(group.CachedInputTokens, @event.CachedInputTokens);
        group.CacheCreationTokens = Sat.Add(group.CacheCreationTokens, @event.CacheCreationTokens);
        group.OutputTokens = Sat.Add(group.OutputTokens, @event.OutputTokens);
        group.ReasoningOutputTokens = Sat.Add(group.ReasoningOutputTokens, @event.ReasoningOutputTokens);
        group.TotalTokens = Sat.Add(group.TotalTokens, @event.TotalTokens);
        if (group.LastActivity is null
            || string.CompareOrdinal(attribution.LastActivity, group.LastActivity) > 0)
        {
            group.LastActivity = attribution.LastActivity;
        }
        if (!group.Models.TryGetValue(model.Name, out var modelUsage))
        {
            group.Models[model.Name] = modelUsage = new CodexModelUsage();
        }
        AccumulateCodexUsageIntoModelUsage(modelUsage, @event, model, timestamp, attribution);
    }

    // Port of accumulate.rs: accumulate_codex_usage_into_model_usage
    private static void AccumulateCodexUsageIntoModelUsage(
        CodexModelUsage modelUsage, CodexRawUsage @event, CodexModel model, long timestamp, CodexAttribution attribution)
    {
        modelUsage.ReasoningOutputTokens = Sat.Add(modelUsage.ReasoningOutputTokens, @event.ReasoningOutputTokens);
        modelUsage.TotalTokens = Sat.Add(modelUsage.TotalTokens, @event.TotalTokens);
        // NOTE(2026-07-09, #1414): long-context rates apply to every token of a request once its input exceeds the threshold.
        bool isLongContext = @event.InputTokens > model.LongContextThreshold;
        var usage = CodexUsageBucket.FromUsage(@event, isLongContext);
        var (tier, configuredCopyTiers) = attribution.PricingTiers();
        modelUsage.AddUsage(usage, tier);
        if (configuredCopyTiers is { } tiers)
        {
            modelUsage.ConfiguredCopyUsage.TryGetValue(tiers, out var current);
            modelUsage.ConfiguredCopyUsage[tiers] = current + usage;
        }
        if (model.TimeDependent)
        {
            if (!modelUsage.TimestampedUsage.TryGetValue(timestamp, out var timestamped))
            {
                modelUsage.TimestampedUsage[timestamp] = timestamped = new CodexTimestampedUsage();
            }
            timestamped.Usage += usage;
            if (tier is { } t)
            {
                timestamped.TierUsage[t] += usage;
            }
            if (configuredCopyTiers is { } ct)
            {
                timestamped.ConfiguredCopyUsage.TryGetValue(ct, out var current);
                timestamped.ConfiguredCopyUsage[ct] = current + usage;
            }
        }
        modelUsage.IsFallback |= attribution.IsFallback;
    }
}
