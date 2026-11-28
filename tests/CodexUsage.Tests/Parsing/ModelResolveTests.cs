using CodexUsage.Common;
using CodexUsage.Parsing;

namespace CodexUsage.Tests.Parsing;

// Ports of adapters/codex/src/parser/model/tests.rs.
// The first half of the Rust test (every fallback model resolves in the embedded pricing map) needs PricingMap and
// is not ported here; the timeline assertions are.
public class ModelResolveTests
{
    [Fact]
    public void RoutesCodexAutoReviewThroughModelsTheEmbeddedPricingKnows()
    {
        Assert.DoesNotContain(ModelResolve.CODEX_AUTO_REVIEW_FALLBACKS, fallback => fallback.Model == "gpt-5.5");
        foreach (var (timestamp, expected) in new[]
        {
            ("2025-01-01T00:00:00Z", "gpt-5"),
            ("2025-09-15T00:00:00Z", "gpt-5-codex"),
            ("2026-07-29T23:59:59Z", "gpt-5.4"),
            ("2026-07-30T00:00:00Z", "gpt-5.6-luna"),
            ("2026-07-30T00:30:00+01:00", "gpt-5.4"),
        })
        {
            Assert.True(
                ModelResolve.CodexLogModelFallback(
                    ModelResolve.CODEX_AUTO_REVIEW_MODEL,
                    DateUtils.ParseTsTimestamp(timestamp)!.Value) == expected,
                timestamp);
        }
    }

    [Fact]
    public void ResolvesTheFallbackModelWhenNothingWasSeen()
    {
        string? current = null;
        bool isFallback = false;
        var (model, fallback) = ModelResolve.ResolveCodexUsageModel(null, 0, ref current, ref isFallback);
        Assert.Equal("gpt-5", model);
        Assert.True(fallback);
        Assert.Equal("gpt-5", current);
        Assert.True(isFallback);
    }
}
