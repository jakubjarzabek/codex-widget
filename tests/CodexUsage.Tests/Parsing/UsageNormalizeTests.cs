using CodexUsage.Model;
using CodexUsage.Parsing;

namespace CodexUsage.Tests.Parsing;

// Ports of adapters/codex/src/parser/usage/tests.rs
public class UsageNormalizeTests
{
    [Fact]
    public void NormalizesCacheUsageAfterCumulativeResetsAndSeriesChanges()
    {
        var reset = UsageNormalize.SubtractCodexRawUsage(
            new CodexRawUsage { InputTokens = 10, CachedInputTokens = 10, CacheCreationTokens = 0 },
            new CodexRawUsage { InputTokens = 100, CachedInputTokens = 0, CacheCreationTokens = 100 });
        var seriesChange = UsageNormalize.SubtractCodexRawUsage(
            new CodexRawUsage { InputTokens = 110, CachedInputTokens = 0, CacheCreationTokens = 110 },
            new CodexRawUsage { InputTokens = 100, CachedInputTokens = 100, CacheCreationTokens = 0 });

        Assert.Equal(0UL, reset.InputTokens);
        Assert.Equal(0UL, reset.CachedInputTokens);
        Assert.Equal(0UL, reset.CacheCreationTokens);
        Assert.Equal(10UL, seriesChange.InputTokens);
        Assert.Equal(0UL, seriesChange.CachedInputTokens);
        Assert.Equal(10UL, seriesChange.CacheCreationTokens);
    }
}
