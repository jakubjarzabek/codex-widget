using CodexUsage.Common;

namespace CodexUsage.Model;

// Port of types/bucket.rs: CodexUsageBucket
internal struct CodexUsageBucket : IEquatable<CodexUsageBucket>
{
    public ulong InputTokens;
    public ulong CachedInputTokens;
    public ulong CacheCreationTokens;
    public ulong OutputTokens;
    public ulong LongContextInputTokens;
    public ulong LongContextCachedInputTokens;
    public ulong LongContextCacheCreationTokens;
    public ulong LongContextOutputTokens;

    // Port of types/bucket.rs: CodexUsageBucket::from_usage
    public static CodexUsageBucket FromUsage(CodexRawUsage usage, bool isLongContext) => new()
    {
        InputTokens = usage.InputTokens,
        CachedInputTokens = usage.CachedInputTokens,
        CacheCreationTokens = usage.CacheCreationTokens,
        OutputTokens = usage.OutputTokens,
        LongContextInputTokens = isLongContext ? usage.InputTokens : 0,
        LongContextCachedInputTokens = isLongContext ? usage.CachedInputTokens : 0,
        LongContextCacheCreationTokens = isLongContext ? usage.CacheCreationTokens : 0,
        LongContextOutputTokens = isLongContext ? usage.OutputTokens : 0,
    };

    // Port of types/bucket.rs: AddAssign / Add for CodexUsageBucket (saturating)
    public static CodexUsageBucket operator +(CodexUsageBucket a, CodexUsageBucket b) => new()
    {
        InputTokens = Sat.Add(a.InputTokens, b.InputTokens),
        CachedInputTokens = Sat.Add(a.CachedInputTokens, b.CachedInputTokens),
        CacheCreationTokens = Sat.Add(a.CacheCreationTokens, b.CacheCreationTokens),
        OutputTokens = Sat.Add(a.OutputTokens, b.OutputTokens),
        LongContextInputTokens = Sat.Add(a.LongContextInputTokens, b.LongContextInputTokens),
        LongContextCachedInputTokens = Sat.Add(a.LongContextCachedInputTokens, b.LongContextCachedInputTokens),
        LongContextCacheCreationTokens = Sat.Add(a.LongContextCacheCreationTokens, b.LongContextCacheCreationTokens),
        LongContextOutputTokens = Sat.Add(a.LongContextOutputTokens, b.LongContextOutputTokens),
    };

    public readonly bool Equals(CodexUsageBucket o) =>
        InputTokens == o.InputTokens && CachedInputTokens == o.CachedInputTokens
        && CacheCreationTokens == o.CacheCreationTokens && OutputTokens == o.OutputTokens
        && LongContextInputTokens == o.LongContextInputTokens
        && LongContextCachedInputTokens == o.LongContextCachedInputTokens
        && LongContextCacheCreationTokens == o.LongContextCacheCreationTokens
        && LongContextOutputTokens == o.LongContextOutputTokens;

    public override readonly bool Equals(object? obj) => obj is CodexUsageBucket b && Equals(b);

    public override readonly int GetHashCode() => HashCode.Combine(
        InputTokens, CachedInputTokens, CacheCreationTokens, OutputTokens,
        LongContextInputTokens, LongContextCachedInputTokens, LongContextCacheCreationTokens, LongContextOutputTokens);

    public static bool operator ==(CodexUsageBucket a, CodexUsageBucket b) => a.Equals(b);
    public static bool operator !=(CodexUsageBucket a, CodexUsageBucket b) => !a.Equals(b);
}

// Port of types/bucket.rs: TierBuckets ([CodexUsageBucket; 4], Copy).
// Copy-by-value struct. The ref-returning indexer allows in-place mutation when the
// TierBuckets lives in a field (not a property/local copy):
//   model.TierUsage[tier] += usage;   // Rust: self.tier_usage[tier] += usage
internal struct TierBuckets : IEquatable<TierBuckets>
{
    private CodexUsageBucket _b0, _b1, _b2, _b3;

    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public ref CodexUsageBucket this[CodexServiceTier tier]
    {
        get
        {
            switch (CodexServiceTiers.Index(tier))
            {
                case 0: return ref _b0;
                case 1: return ref _b1;
                case 2: return ref _b2;
                default: return ref _b3;
            }
        }
    }

    // Port of types/bucket.rs: AddAssign for TierBuckets
    public static TierBuckets operator +(TierBuckets a, TierBuckets b)
    {
        a._b0 += b._b0;
        a._b1 += b._b1;
        a._b2 += b._b2;
        a._b3 += b._b3;
        return a;
    }

    public readonly bool Equals(TierBuckets o) => _b0 == o._b0 && _b1 == o._b1 && _b2 == o._b2 && _b3 == o._b3;
    public override readonly bool Equals(object? obj) => obj is TierBuckets t && Equals(t);
    public override readonly int GetHashCode() => HashCode.Combine(_b0, _b1, _b2, _b3);
    public static bool operator ==(TierBuckets a, TierBuckets b) => a.Equals(b);
    public static bool operator !=(TierBuckets a, TierBuckets b) => !a.Equals(b);
}

// Port of types/bucket.rs: ConfiguredTiers (bitmask over tier index)
internal struct ConfiguredTiers : IEquatable<ConfiguredTiers>, IComparable<ConfiguredTiers>
{
    private byte _bits;

    private static readonly CodexServiceTier[] Tiers =
    [
        CodexServiceTier.Standard, CodexServiceTier.Fast, CodexServiceTier.Flex, CodexServiceTier.Ultrafast,
    ];

    // Port of types/bucket.rs: From<Option<CodexServiceTier>> for ConfiguredTiers
    public static ConfiguredTiers From(CodexServiceTier? tier) => new()
    {
        _bits = tier is { } t ? (byte)(1 << CodexServiceTiers.Index(t)) : (byte)0,
    };

    // Port of types/bucket.rs: ConfiguredTiers::single
    public readonly CodexServiceTier? Single() =>
        System.Numerics.BitOperations.PopCount(_bits) == 1
            ? Tiers[System.Numerics.BitOperations.TrailingZeroCount(_bits)]
            : null;

    // Port of types/bucket.rs: ConfiguredTiers::is_mixed
    public readonly bool IsMixed => System.Numerics.BitOperations.PopCount(_bits) > 1;

    // Port of types/bucket.rs: ConfiguredTiers::contains
    public readonly bool Contains(CodexServiceTier tier) => (_bits & (1 << CodexServiceTiers.Index(tier))) != 0;

    // Port of types/bucket.rs: ConfiguredTiers::merge (mutates self)
    public void Merge(ConfiguredTiers other) => _bits |= other._bits;

    public readonly bool Equals(ConfiguredTiers o) => _bits == o._bits;
    public override readonly bool Equals(object? obj) => obj is ConfiguredTiers c && Equals(c);
    public override readonly int GetHashCode() => _bits;
    public readonly int CompareTo(ConfiguredTiers o) => _bits.CompareTo(o._bits);
    public static bool operator ==(ConfiguredTiers a, ConfiguredTiers b) => a.Equals(b);
    public static bool operator !=(ConfiguredTiers a, ConfiguredTiers b) => !a.Equals(b);
}
