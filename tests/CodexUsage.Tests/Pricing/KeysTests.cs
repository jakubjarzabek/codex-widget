using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// Port of the #[cfg(test)] module of pricing/keys.rs
public class KeysTests
{
    // str::match_indices (non-overlapping) over UTF-16 chars; an empty needle matches at every boundary.
    private static List<int> MatchIndices(string value, string key)
    {
        var result = new List<int>();
        if (key.Length == 0)
        {
            for (int i = 0; i <= value.Length; i++)
            {
                result.Add(i);
            }
            return result;
        }
        int start = 0;
        while (start <= value.Length - key.Length)
        {
            int index = value.IndexOf(key, start, StringComparison.Ordinal);
            if (index < 0)
            {
                break;
            }
            result.Add(index);
            start = index + key.Length;
        }
        return result;
    }

    [Fact]
    public void KeyPositionsMatchStrMatchIndices()
    {
        foreach ((string value, string key) in new[]
        {
            ("gemini-mystery-1", "gemini-"),
            ("openrouter/google/gemini-2-5-flash", "gemini-2-5-flash"),
            ("aaaa", "aa"),
            ("abc", "abcd"),
            ("gpt-5-4-codex", "gpt-5-4"),
            ("x", "x"),
            ("unlisted[1m]", ""),
            ("é1", ""),
            ("", ""),
        })
        {
            Assert.Equal(MatchIndices(value, key), PricingKeys.KeyPositions(false, value, key).ToList());
        }
    }

    [Fact]
    public void NormalizedKeyPositionsMatchMaterializedIdentity()
    {
        foreach ((string value, string key) in new[]
        {
            ("x-é-5-é-5", "é@5"),
            ("model-1-2[1m]", "model.1@2"),
            ("------", ".@"),
            ("foo-bar", "@baz"),
            ("é1", ""),
        })
        {
            string identity = PricingKeys.NormalizedPricingKey(key);
            Assert.Equal(MatchIndices(value, identity), PricingKeys.KeyPositions(true, value, key).ToList());
        }
    }

    [Fact]
    public void PriceNeutralSuffixesAndQualifiers()
    {
        // names_pricing_key: the logged id may add a date / effort / [1m] suffix to a catalogue key.
        Assert.True(PricingKeys.NamesPricingKey("gpt-5.4", "gpt-5.4-2026-03-05", "gpt-5-4-2026-03-05"));
        Assert.True(PricingKeys.NamesPricingKey("gpt-5.4", "gpt-5.4-high", "gpt-5-4-high"));
        Assert.True(PricingKeys.NamesPricingKey("claude-opus-4-7", "claude-opus-4-7[1m]", "claude-opus-4-7[1m]"));
        Assert.False(PricingKeys.NamesPricingKey("gpt-5.4", "gpt-5.4-mini", "gpt-5-4-mini"));
        // A word in front makes it another model.
        Assert.False(PricingKeys.PricingKeyMatches("gpt-5.4", "chat-gpt-5.4", "chat-gpt-5-4"));
        Assert.True(PricingKeys.PricingKeyMatches("openai/gpt-5.4", "gpt-5.4", "gpt-5-4"));
        // Family-specific neutral word.
        Assert.True(PricingKeys.NamesPricingKey("claude-opus-4-7", "claude-opus-4-7-thinking", "claude-opus-4-7-thinking"));
        Assert.False(PricingKeys.NamesPricingKey("gpt-5.4", "gpt-5.4-thinking", "gpt-5-4-thinking"));
    }

    [Fact]
    public void UnlabeledAndLastSegment()
    {
        Assert.Equal("alias-source-model", PricingKeys.UnlabeledModel("[pi] alias-source-model"));
        Assert.Equal("[pi]alias", PricingKeys.UnlabeledModel("[pi]alias"));
        Assert.Equal("plain", PricingKeys.UnlabeledModel("plain"));
        Assert.Equal("model", PricingKeys.LastSegment("a/b/model"));
        Assert.Equal("model", PricingKeys.LastSegment("model"));
    }

    [Fact]
    public void VendorSpellingIsAnAlternateSpelling()
    {
        Assert.Equal(["gemini/gemini-4-argon"], PricingKeys.AlternateSpellings("google/gemini-4-argon").ToList());
        Assert.Equal(["gpt-5.6-sol"], PricingKeys.AlternateSpellings("gpt-5.6").ToList());
        Assert.Empty(PricingKeys.AlternateSpellings("gpt-5"));
    }
}
