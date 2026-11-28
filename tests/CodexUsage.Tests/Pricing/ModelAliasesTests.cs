using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// Port of the #[cfg(test)] module of model_aliases.rs
public class ModelAliasesTests
{
    [Fact]
    public void ParsesDelimitedModelAliases()
    {
        var aliases = ModelAliases.ParseModelAliases(" private-alpha = gpt-5.5, other-alpha=claude-sonnet-4 ");

        Assert.Equal("gpt-5.5", aliases["private-alpha"]);
        Assert.Equal("claude-sonnet-4", aliases["other-alpha"]);
    }

    [Fact]
    public void ParsesJsonModelAliases()
    {
        var aliases = ModelAliases.ParseModelAliases("{\"private-alpha\":\"gpt-5.5\"}");

        Assert.Equal("gpt-5.5", aliases["private-alpha"]);
    }

    [Fact]
    public void FallsBackToDelimitedParsingWhenJsonIsMalformed()
    {
        var aliases = ModelAliases.ParseModelAliases("{private-alpha=gpt-5.5, other-alpha=claude-sonnet-4}");

        Assert.Equal("gpt-5.5", aliases["private-alpha"]);
        Assert.Equal("claude-sonnet-4", aliases["other-alpha"]);
    }

    [Fact]
    public void ResolvesConfiguredModelAlias()
    {
        using var _ = ModelAliases.SetModelAliasesForTests(("private-alpha", "gpt-5.5"));

        Assert.Equal("gpt-5.5", ModelAliases.ResolveModelName("private-alpha"));
        Assert.Equal("gpt-5.5-fast", ModelAliases.ResolveModelName("private-alpha-fast"));
        Assert.Equal("gpt-5", ModelAliases.ResolveModelName("gpt-5"));
    }
}
