using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// Phase-1 subset of pricing/tests/names.rs (tests that need the full PricingMap are in Phase 3).
public class NamesTests
{
    [Fact]
    public void StripsModelDateSuffixes()
    {
        Assert.Equal("gpt-5.5", PricingKeys.ModelWithoutDateSuffix("gpt-5.5-2026-04-23"));
        Assert.Equal("gpt-5.5-pro", PricingKeys.ModelWithoutDateSuffix("gpt-5.5-pro-2026-04-23"));
        Assert.Equal("claude-3-5-haiku", PricingKeys.ModelWithoutDateSuffix("claude-3-5-haiku-20241022"));
        Assert.Equal("gpt-5.6-sol", PricingKeys.ModelWithoutDateSuffix("gpt-5.6-sol"));
        Assert.Equal("gpt-4-0613", PricingKeys.ModelWithoutDateSuffix("gpt-4-0613"));
    }

    [Fact]
    public void ModelSuffixMatchesOnlyAtTheLastOccurrence()
    {
        Assert.True(PricingKeys.MatchesModelSuffix("claude-opus-4-6", "opus-4-6"));
        Assert.True(PricingKeys.MatchesModelSuffix("us-claude-opus-4-6-v1", "opus-4-6"));
        Assert.False(PricingKeys.MatchesModelSuffix("opus-4-6-x-opus-4-60", "opus-4-6"));
        Assert.False(PricingKeys.MatchesModelSuffix("opus-4", "opus-4-6"));
        Assert.False(PricingKeys.MatchesModelSuffix("xopus-4-6", "opus-4-6"));
        Assert.False(PricingKeys.MatchesModelSuffix("4opus-4-6", "opus-4-6"));
        Assert.True(PricingKeys.MatchesModelSuffix("modèle-opus", "opus"));
        Assert.True(PricingKeys.MatchesModelSuffix("anything", ""));
    }

    [Fact]
    public void BuiltinPriceAliasesRequireAnExplicitTableEntry()
    {
        Assert.Equal(3, PricingData.Aliases.Length);
    }

    [Fact]
    public void BuiltinAliasAppliesToASeparatorRespelling()
    {
        // Phase-1 part of builtin_alias_applies_to_a_separator_respelling: the alias lookup itself.
        Assert.Equal("gpt-5.3-codex-spark", PricingKeys.PricingAlias("gpt-5-3-spark"));
        Assert.Equal("gpt-5.6-sol", PricingKeys.PricingAlias("gpt-5-6"));
        Assert.Equal("gpt-5.6-luna", PricingKeys.PricingAlias("gpt@reserve"));
        Assert.Null(PricingKeys.PricingAlias("gpt-5"));
    }
}
