using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// Phase-1 subset of pricing/tests/speed.rs: the published multiplier tables resolved by model key
// (SpeedMultipliers::for_model). The tests that go through PricingMap lookups are Phase 3.
public class SpeedTests
{
    private static PublishedSpeed For(string model) => SpeedMultipliers.Get().ForModel(model);

    [Fact]
    public void EmbeddedPricingIncludesCodexPriorityMultiplierForModel()
    {
        Assert.Equal(2.0, For("gpt-5.6-sol").Fast);
        Assert.Equal(2.0, For("gpt-5.6-terra").Fast);
        Assert.Equal(2.0, For("gpt-5.6-luna").Fast);
        Assert.Equal(2.5, For("gpt-5.5").Fast);
        Assert.Equal(2.0, For("gpt-5.4").Fast);
        Assert.Equal(2.0, For("gpt-5.3-codex").Fast);
        Assert.Equal(2.0, For("gpt-6-astra").Fast);
        Assert.Equal(0.5, For("gpt-6-astra").Flex);
    }

    [Fact]
    public void EmbeddedPricingIncludesAllOpenAiFlexModelsForModel()
    {
        foreach (string model in new[]
        {
            "gpt-6-astra", "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6-luna", "gpt-6-sol",
            "gpt-5.6-sol", "gpt-5.6-terra", "gpt-5.6-luna", "gpt-5.5", "gpt-5.5-pro",
            "gpt-5.4", "gpt-5.4-mini", "gpt-5.4-nano", "gpt-5.4-pro", "gpt-5.2", "gpt-5.1",
            "gpt-5", "gpt-5-mini", "gpt-5-nano", "o3", "o4-mini",
        })
        {
            Assert.Equal(0.5, For(model).Flex);
        }
    }

    [Fact]
    public void DatedOpenAiModelsInheritPublishedFastMultipliersForModel()
    {
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6-astra-2026-09-24", 2.0),
            ("gpt-6.1-terra", 2.0),
            ("gpt-5.4-2026-03-05", 2.0),
            ("openai/gpt-5.6-sol-20261001", 2.0),
            ("gpt-5.6-terra-2026-10-01", 2.0),
            ("gpt-5.6-luna-2026-10-01", 2.0),
            ("global.openai.gpt-5.5-2026-04-23", 2.5),
            ("gpt-5.2-codex-2026-01-14", 1.0),
            ("gpt-5.4-unsupported", 1.0),
        })
        {
            Assert.Equal(expected, For(model).Fast ?? 1.0);
        }
    }

    [Fact]
    public void ResolvesUltrafastMultiplierForModel()
    {
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6.1-sol", 6.0),
            ("openai/gpt-6.1-sol", 6.0),
            ("gpt-6.1-sol-2026-09-24", 6.0),
            ("gpt-6-astra", 6.0),
            ("gpt-6.1-terra", 1.0),
            ("gpt-6-sol", 1.0),
        })
        {
            Assert.Equal(expected, For(model).Ultrafast ?? 1.0);
        }
    }

    [Fact]
    public void FillsFlexMultiplierOnlyForSupportedOpenAiModelNamesForModel()
    {
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6-astra-2026-09-24", 0.5),
            ("gpt-6.1-sol-20260924", 0.5),
            ("gpt-6.1-terra", 0.5),
            ("openai/gpt-5.5", 0.5),
            ("openrouter/openai/gpt-5.4-2026-03-05", 0.5),
            ("azure/gpt-5.2", 0.5),
            ("openai/gpt-5-mini-2025-08-07", 0.5),
            ("o3-2025-04-16", 0.5),
            ("openai/o4-mini-2025-04-16", 0.5),
            ("gpt-5.6", 0.5),
            ("openai/gpt-reserve", 0.5),
            ("gpt-4.1", 1.0),
            ("gpt-5-pro", 1.0),
            ("gpt-5.2-pro", 1.0),
            ("gpt-5.1-codex", 1.0),
            ("gpt-5.2-codex", 1.0),
            ("gpt-5.3-codex", 1.0),
            ("gpt-5.4-mini-extra", 1.0),
            ("gpt-6-astra-unsupported", 1.0),
            ("o3-mini", 1.0),
            ("o3-pro", 1.0),
            ("openai/o4-mini-deep-research", 1.0),
            ("gpt-unknown", 1.0),
        })
        {
            Assert.Equal(expected, For(model).Flex ?? 1.0);
        }
    }

    [Fact]
    public void EmbeddedPricingIncludesClaudeFastMultiplierForProviderModelsForModel()
    {
        Assert.Equal(6.0, For("anthropic.claude-opus-4-6-v1").Fast);
        Assert.Equal(6.0, For("anthropic.claude-opus-4-7").Fast);
        Assert.Equal(2.0, For("anthropic.claude-opus-4-8").Fast);
    }

    [Fact]
    public void FillsClaudeFastMultiplierWhenLiteLlmPricingOmitsItForModel()
    {
        Assert.Equal(6.0, For("vertex_ai/claude-opus-4-7@default").Fast);
        Assert.Equal(6.0, For("openrouter/anthropic/claude-opus-4.7").Fast);
        Assert.Equal(6.0, For("claude-opus-4.7-20260416").Fast);
        Assert.Equal(2.0, For("claude-opus-4.8-20260528").Fast);
        Assert.Null(For("claude-opus-4-70").Fast);
        Assert.Null(For("vertex_ai/xclaude-opus-4-7@default").Fast);
    }

    [Fact]
    public void AppliedToFillsMissingMultipliersWithOne()
    {
        var applied = For("gpt-5.5").AppliedTo(CodexUsage.Pricing.Pricing.Empty);
        Assert.Equal(2.5, applied.FastMultiplier);
        Assert.Equal(1.0, applied.UltrafastMultiplier);
        Assert.Equal(0.5, applied.FlexMultiplier);
    }
}
