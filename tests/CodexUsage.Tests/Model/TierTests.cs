using CodexUsage.Model;
using Xunit;

namespace CodexUsage.Tests.Model;

public class TierTests
{
    [Fact]
    public void TierAdditionSaturatesAndKeepsEachTierSeparate()
    {
        var first = new TierBuckets();
        first[CodexServiceTier.Fast].InputTokens = ulong.MaxValue - 1;
        var second = new TierBuckets();
        second[CodexServiceTier.Fast].InputTokens = 3;
        second[CodexServiceTier.Flex].InputTokens = 5;
        first += second;
        Assert.Equal(0UL, first[CodexServiceTier.Standard].InputTokens);
        Assert.Equal(ulong.MaxValue, first[CodexServiceTier.Fast].InputTokens);
        Assert.Equal(5UL, first[CodexServiceTier.Flex].InputTokens);
        Assert.Equal(0UL, first[CodexServiceTier.Ultrafast].InputTokens);
        var total = new CodexUsageBucket();
        foreach (var t in new[] { CodexServiceTier.Standard, CodexServiceTier.Fast, CodexServiceTier.Flex, CodexServiceTier.Ultrafast })
            total += first[t];
        Assert.Equal(ulong.MaxValue, total.InputTokens);
    }

    [Fact]
    public void MergedUltrafastCopiesBeatFastAndFlexButNotStandard()
    {
        (CodexServiceTier? other, CodexServiceTier expected)[] cases =
        [
            (null, CodexServiceTier.Ultrafast),
            (CodexServiceTier.Fast, CodexServiceTier.Ultrafast),
            (CodexServiceTier.Flex, CodexServiceTier.Ultrafast),
            (CodexServiceTier.Standard, CodexServiceTier.Standard),
        ];
        foreach (var (other, expected) in cases)
        {
            Assert.Equal(expected, CodexServiceTiers.Merge(CodexServiceTier.Ultrafast, other));
            Assert.Equal(expected, CodexServiceTiers.Merge(other, CodexServiceTier.Ultrafast));
        }
    }

    [Fact]
    public void MergedCopiesKeepARecordedTierAndSettleConflictsAsStandard()
    {
        (CodexServiceTier? a, CodexServiceTier? b, CodexServiceTier expected)[] cases =
        [
            (null, CodexServiceTier.Fast, CodexServiceTier.Fast),
            (CodexServiceTier.Standard, CodexServiceTier.Fast, CodexServiceTier.Standard),
        ];
        foreach (var (a, b, expected) in cases)
        {
            Assert.Equal(expected, CodexServiceTiers.Merge(a, b));
            Assert.Equal(expected, CodexServiceTiers.Merge(b, a));
        }
    }

    [Fact]
    public void InPlaceFieldAddAndConfiguredTiers()
    {
        var m = new CodexModelUsage();
        var b = CodexUsageBucket.FromUsage(new CodexRawUsage { InputTokens = 7 }, true);
        m.AddUsage(b, CodexServiceTier.Flex);
        Assert.Equal(7UL, m.TierUsage[CodexServiceTier.Flex].InputTokens);
        Assert.Equal(7UL, m.Usage.LongContextInputTokens);
        var c = ConfiguredTiers.From(CodexServiceTier.Fast);
        Assert.Equal(CodexServiceTier.Fast, c.Single());
        c.Merge(ConfiguredTiers.From(CodexServiceTier.Flex));
        Assert.True(c.IsMixed);
        Assert.Null(c.Single());
        Assert.True(c.Contains(CodexServiceTier.Flex));
        Assert.Equal(default, CodexUsageCandidate.Missing);
    }
}
