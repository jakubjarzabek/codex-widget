using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Report;
using CodexUsage.Speed;
using PricingRates = CodexUsage.Pricing.Pricing;

namespace CodexUsage.Tests.Report;

public class CodexCostTests
{
    private static PricingRates Rates(LongContext? longContext = null) => PricingRates.Empty with
    {
        Input = 2.0, Output = 8.0, CacheRead = 0.5, CacheCreate = 2.5,
        FastMultiplier = 2.0, FlexMultiplier = 0.5, UltrafastMultiplier = 4.0,
        LongContext = longContext,
    };

    private static CodexUsageBucket Bucket() => new()
    {
        InputTokens = 100, CachedInputTokens = 20, CacheCreationTokens = 10, OutputTokens = 5,
    };

    private static double Cost(CodexUsageBucket b, TierBuckets t, SortedDictionary<ConfiguredTiers, CodexUsageBucket> c,
        PricingRates p, CodexSpeedPolicy s) => CodexCost.CalculateCodexUsageCost(b, t, c, p, s);

    private static SortedDictionary<ConfiguredTiers, CodexUsageBucket> NoCopies() => new();

    // cost.rs:86-93: 70*2 + 20*0.5 + 10*2.5 + 5*8 = 215
    [Fact]
    public void StandardCost() =>
        Assert.Equal(215.0, Cost(Bucket(), default, NoCopies(), Rates(), new CodexSpeedPolicy(CodexServiceTier.Standard)));

    // cost.rs:48-52: standard + bucket * (multiplier - 1)
    [Theory]
    [InlineData(CodexServiceTier.Flex, 107.5)]
    [InlineData(CodexServiceTier.Fast, 430.0)]
    [InlineData(CodexServiceTier.Ultrafast, 860.0)]
    public void ForcedTierCost(CodexServiceTier tier, double expected) =>
        Assert.Equal(expected, Cost(Bucket(), default, NoCopies(), Rates(), new CodexSpeedPolicy(tier)));

    [Fact]
    public void AutoUsesTierBuckets()
    {
        TierBuckets tiers = default;
        tiers[CodexServiceTier.Fast] = Bucket();
        Assert.Equal(430.0, Cost(Bucket(), tiers, NoCopies(), Rates(), CodexSpeedPolicy.Auto));
    }

    // cost.rs:32-40: the configured copy goes to the tier with the largest multiplier
    [Fact]
    public void AutoConfiguredCopiesPickHighestMultiplier()
    {
        ConfiguredTiers fastFlex = ConfiguredTiers.From(CodexServiceTier.Fast);
        fastFlex.Merge(ConfiguredTiers.From(CodexServiceTier.Flex));
        ConfiguredTiers stdFlex = ConfiguredTiers.From(CodexServiceTier.Standard);
        stdFlex.Merge(ConfiguredTiers.From(CodexServiceTier.Flex));

        var fast = new SortedDictionary<ConfiguredTiers, CodexUsageBucket> { [fastFlex] = Bucket() };
        Assert.Equal(430.0, Cost(Bucket(), default, fast, Rates(), CodexSpeedPolicy.Auto));

        // Standard (1.0) beats Flex (0.5): no surcharge
        var std = new SortedDictionary<ConfiguredTiers, CodexUsageBucket> { [stdFlex] = Bucket() };
        Assert.Equal(215.0, Cost(Bucket(), default, std, Rates(), CodexSpeedPolicy.Auto));
    }

    // cost.rs:66-93 with long input 50, cached 10, creation 0, output 5:
    // 30*2 + 10*0.5 + 10*2.5 + 0*8 + 40*4 + 10*0.5 + 0 + 5*16 = 335
    [Fact]
    public void LongContextCost()
    {
        var context = new LongContext
        {
            Threshold = 200_000,
            Mode = LongContextMode.Marginal,
            Rates = new LongContextRates { Input = 4.0, Output = 16.0 },
        };
        CodexUsageBucket b = Bucket();
        b.LongContextInputTokens = 50;
        b.LongContextCachedInputTokens = 10;
        b.LongContextOutputTokens = 5;
        Assert.Equal(335.0, Cost(b, default, NoCopies(), Rates(context), new CodexSpeedPolicy(CodexServiceTier.Standard)));
    }

    // report/tests.rs: non_cached_input_tokens_excludes_cache_reads_and_creation
    [Fact]
    public void NonCachedInputTokensExcludesCacheReadsAndCreation()
    {
        Assert.Equal(10UL, CodexCost.NonCachedInputTokens(100, 60, 30));
        Assert.Equal(0UL, CodexCost.NonCachedInputTokens(100, 90, 20));
    }
}
