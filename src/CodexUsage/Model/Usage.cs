namespace CodexUsage.Model;

// Port of types.rs: CodexTokenUsageEvent
internal sealed record class CodexTokenUsageEvent
{
    public string SessionId { get; set; } = "";
    public string? ResponseId { get; set; }
    public string? RecordResponseId { get; set; }
    public long Timestamp { get; set; }
    public string LastActivity { get; set; } = "";
    public string Model { get; set; } = "";
    public ulong InputTokens { get; set; }
    public ulong CachedInputTokens { get; set; }
    public ulong CacheCreationTokens { get; set; }
    public ulong OutputTokens { get; set; }
    public ulong ReasoningOutputTokens { get; set; }
    public ulong TotalTokens { get; set; }
    public bool IsFallbackModel { get; set; }
    public CodexServiceTier? ServiceTier { get; set; }

    // Port of types.rs: CodexTokenUsageEvent::raw_usage
    public CodexRawUsage RawUsage() => new()
    {
        InputTokens = InputTokens,
        CachedInputTokens = CachedInputTokens,
        CacheCreationTokens = CacheCreationTokens,
        OutputTokens = OutputTokens,
        ReasoningOutputTokens = ReasoningOutputTokens,
        TotalTokens = TotalTokens,
    };
}

// Port of types.rs: CodexTimestampedUsage
// Public fields (not properties) so TierUsage[tier] can be mutated in place.
internal sealed class CodexTimestampedUsage
{
    public CodexUsageBucket Usage;
    public TierBuckets TierUsage;
    public SortedDictionary<ConfiguredTiers, CodexUsageBucket> ConfiguredCopyUsage = new();

    public CodexTimestampedUsage Clone() => new()
    {
        Usage = Usage,
        TierUsage = TierUsage,
        ConfiguredCopyUsage = new SortedDictionary<ConfiguredTiers, CodexUsageBucket>(ConfiguredCopyUsage),
    };
}

// Port of types.rs: CodexModelUsage
internal sealed class CodexModelUsage
{
    public CodexUsageBucket Usage;
    public TierBuckets TierUsage;
    public SortedDictionary<ConfiguredTiers, CodexUsageBucket> ConfiguredCopyUsage = new();
    public ulong ReasoningOutputTokens;
    public ulong TotalTokens;
    public SortedDictionary<long, CodexTimestampedUsage> TimestampedUsage = new();
    public bool IsFallback;

    // Port of types.rs: CodexModelUsage::from_buckets
    public static CodexModelUsage FromBuckets(CodexUsageBucket usage, TierBuckets tierUsage) =>
        new() { Usage = usage, TierUsage = tierUsage };

    // Port of types.rs: CodexModelUsage::add_usage
    public void AddUsage(CodexUsageBucket usage, CodexServiceTier? tier)
    {
        Usage += usage;
        if (tier is { } t)
        {
            TierUsage[t] += usage;
        }
    }

    public CodexModelUsage Clone()
    {
        var timestamped = new SortedDictionary<long, CodexTimestampedUsage>();
        foreach (var (k, v) in TimestampedUsage) timestamped[k] = v.Clone();
        return new()
        {
            Usage = Usage,
            TierUsage = TierUsage,
            ConfiguredCopyUsage = new SortedDictionary<ConfiguredTiers, CodexUsageBucket>(ConfiguredCopyUsage),
            ReasoningOutputTokens = ReasoningOutputTokens,
            TotalTokens = TotalTokens,
            TimestampedUsage = timestamped,
            IsFallback = IsFallback,
        };
    }
}

// Port of types.rs: CodexGroup
internal sealed class CodexGroup
{
    public ulong InputTokens;
    public ulong CachedInputTokens;
    public ulong CacheCreationTokens;
    public ulong OutputTokens;
    public ulong ReasoningOutputTokens;
    public ulong TotalTokens;
    public SortedDictionary<string, CodexModelUsage> Models = new(StringComparer.Ordinal);
    public string? LastActivity;

    public CodexGroup Clone()
    {
        var models = new SortedDictionary<string, CodexModelUsage>(StringComparer.Ordinal);
        foreach (var (k, v) in Models) models[k] = v.Clone();
        return new()
        {
            InputTokens = InputTokens,
            CachedInputTokens = CachedInputTokens,
            CacheCreationTokens = CacheCreationTokens,
            OutputTokens = OutputTokens,
            ReasoningOutputTokens = ReasoningOutputTokens,
            TotalTokens = TotalTokens,
            Models = models,
            LastActivity = LastActivity,
        };
    }
}
