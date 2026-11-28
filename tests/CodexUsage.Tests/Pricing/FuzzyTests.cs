using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/fuzzy.rs
public class FuzzyTests
{
    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    private static PricingMap Json(string json)
    {
        var map = new PricingMap();
        map.LoadJson(json);
        return map;
    }

    [Fact]
    public void FuzzyKeepsAShorterIdRowAndDropsLongerOnes()
    {
        var secondary = new PricingMap();
        Assert.Equal(4, secondary.LoadModelsDevJsonMissing("""
            {
                "hostaaaaa/m-1":{"cost":{"input":1,"output":1}},
                "m-1-20260101":{"cost":{"input":2,"output":2}},
                "hostc/m-2":{"cost":{"input":2,"output":2}},
                "hostc/long/m-2-20260101":{"cost":{"input":3,"output":3}}
            }
            """));
        PricingMap pricing = Layered(new PricingMap(), secondary);
        var found = pricing.Explain("hostaaaaa/m-1-20260101", [("hostaaaaa/m-1-20260101", MatchKind.Fuzzy)])!.Value;
        Assert.Equal((HitKind.ModelsDevIdentity, "m-1-20260101"), (found.Step, found.RowKey));
        foreach ((string model, string row, double rate) in new[]
        {
            ("hostaaaaa/m-1-20260101-high", "hostaaaaa/m-1", 1e-6),
            ("m-2", "hostc/m-2", 2e-6),
        })
        {
            var explained = pricing.Explain(model, [(model, MatchKind.Fuzzy)])!.Value;
            Assert.Equal((HitKind.ModelsDevFuzzy, row), (explained.Step, explained.RowKey));
            PricingRate price = F(pricing, model);
            Assert.Equal((rate, rate), (price.Input, price.Output));
        }
    }

    [Fact]
    public void RespelledBaseModelNeverUsesALongerModelPrice()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate price = F(pricing, "gpt-5-5");
        Assert.Equal(5e-6, price.Input);
        Assert.Equal(30e-6, price.Output);
        Assert.Equal(30e-6, F(pricing, "gpt-5.5-pro").Input);
    }

    [Fact]
    public void SameLastSegmentWinsOverALongerFuzzyKey()
    {
        PricingMap pricing = Json("""
            {
                "short/model-2.5": {"input_cost_per_token": 3, "output_cost_per_token": 4},
                "longer/catalog/model-2.5-extension": {"input_cost_per_token": 9, "output_cost_per_token": 10}
            }
            """);
        foreach (string name in new[] { "model-2.5", "model-2-5", "short/model-2@5" })
        {
            PricingRate rate = F(pricing, name);
            Assert.Equal((3.0, 4.0), (rate.Input, rate.Output));
        }
    }

    private static PricingRate Rates(double input, double output, double create, double read) =>
        PricingRate.Empty with { Input = input, Output = output, CacheCreate = create, CacheRead = read };

    [Fact]
    public void FuzzyMatchRequiresModelKeyBoundaries()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("claude-opus-4-7", Rates(5e-6, 25e-6, 6.25e-6, 0.5e-6));
        pricing.InsertTestPricing("claude-opus-4", Rates(15e-6, 75e-6, 18.75e-6, 1.5e-6));
        Assert.Null(pricing.Find("claude-opus-4.70"));
    }

    [Fact]
    public void FuzzyMatchDoesNotFallBackAcrossNumericModelVersions()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("claude-opus-4", Rates(15e-6, 75e-6, 18.75e-6, 1.5e-6));
        Assert.Null(pricing.Find("claude-opus-4.8-20260528"));
        Assert.Null(pricing.Find("claude-opus-4-9"));
        Assert.Null(pricing.Find("claude-opus-5"));
        Assert.Null(pricing.Find("claude-opus-4.70"));
        Assert.NotNull(pricing.Find("claude-opus-4-20250514"));
    }

    [Fact]
    public void FuzzyMatchAllowsDateLikeSuffixesForKnownNumericModelVersions()
    {
        Assert.NotNull(PricingMap.LoadEmbedded().Find("claude-opus-4-8-20270898"));
    }

    [Fact]
    public void FuzzyMatchPrefersLongestModelKey()
    {
        var pricing = new PricingMap();
        pricing.InsertTestPricing("claude-sonnet-4", Rates(1.0, 0.0, 0.0, 0.0));
        pricing.InsertTestPricing("claude-sonnet-4-20250514", Rates(2.0, 0.0, 0.0, 0.0));
        Assert.Equal(2.0, F(pricing, "claude-sonnet-4-20250514-v1:0").Input);
    }

    [Fact]
    public void AnUnlistedIdThatExtendsAListedIdWithAModelWordIsUnpriced()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[]
        {
            "gpt-5.4-codex", "gpt-5.3-codex-mini", "gpt-5.3-codex-max", "gpt-6.2-sol-mini", "gemini-3.8-flash-lite",
            "gemini-4-argon-lite", "kimi-k3-code", "kimi-k3-pro", "glm-5.3-turbo", "glm-5.3-air", "glm-5.3-code",
            "llama-4-scout-2", "claude-sonnet-5-5-fast", "claude-fable-5-1-fast", "deepseek-v4-flash-0812",
        })
        {
            Assert.Null(pricing.Find(model));
        }
    }

    [Fact]
    public void AModelWordInFrontOfAListedIdNamesAnotherModel()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[] { "chat-gpt-5.4", "my-gpt-5.4-high", "gemini-3.5-flash-extra" })
        {
            Assert.Null(pricing.Find(model));
        }
    }

    [Fact]
    public void AWordOrVersionAfterALiveKeyDoesNotBorrowItsRow()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        pricing.RefreshLiteLlm(load => Assert.True(load("""
            {
                "mistral/mistral-small": {"litellm_provider":"mistral","input_cost_per_token":1e-7,"output_cost_per_token":3e-7},
                "mistral/mistral-medium": {"litellm_provider":"mistral","input_cost_per_token":1.5e-6,"output_cost_per_token":7.5e-6},
                "xai/grok-code-fast": {"litellm_provider":"xai","input_cost_per_token":1e-6,"output_cost_per_token":2e-6}
            }
            """)));
        foreach (string model in new[] { "mistral/mistral-small-5", "mistral/mistral-medium-4", "xai/grok-code-fast-2" })
        {
            Assert.Null(pricing.Find(model));
        }
        PricingRate listed = F(pricing, "mistral/mistral-small-4");
        Assert.Equal((0.15e-6, 0.6e-6), (listed.Input, listed.Output));
    }

    [Fact]
    public void AnUnlistedIdWhoseOnlyMatchesAreLongerIdsIsUnpriced()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[] { "gpt-6.2", "openai/gpt-6.2", "gpt-6", "o4", "kimi-k2.8", "deepseek-v4.1", "qwen2.5-coder-7b", "opus" })
        {
            Assert.Null(pricing.Find(model));
        }
    }

    [Fact]
    public void OnlyTheLoggedIdMayAddAPriceNeutralSuffix()
    {
        PricingMap pricing = Json("""
            {
                "sample-1-20260101": {"input_cost_per_token": 1, "output_cost_per_token": 1},
                "sample-2[1m]": {"input_cost_per_token": 2, "output_cost_per_token": 2},
                "sample-3-high": {"input_cost_per_token": 3, "output_cost_per_token": 3},
                "host/sample-4": {"input_cost_per_token": 4, "output_cost_per_token": 4},
                "sample-5": {"input_cost_per_token": 5, "output_cost_per_token": 5}
            }
            """);
        foreach (string model in new[] { "sample-1", "sample-2", "sample-3", "other/sample-3" })
        {
            Assert.Null(pricing.Find(model));
        }
        foreach ((string model, double input) in new[]
        {
            ("sample-1-20260101", 1.0), ("sample-4", 4.0), ("sample-5-20260101", 5.0), ("sample-5[1m]", 5.0), ("host/sample-5-high", 5.0),
        })
        {
            Assert.Equal(input, F(pricing, model).Input);
        }
    }

    private static void AssertSameRates(PricingMap pricing, IEnumerable<(string Model, string Listed)> cases)
    {
        foreach ((string model, string listed) in cases)
        {
            PricingRate found = pricing.Find(model) ?? throw new Xunit.Sdk.XunitException(model);
            PricingRate expected = F(pricing, listed);
            Assert.Equal((expected.Input, expected.Output), (found.Input, found.Output));
        }
    }

    [Fact]
    public void PriceNeutralSuffixesKeepTheListedRate()
    {
        AssertSameRates(PricingMap.LoadEmbedded(),
        [
            ("o4-mini-high", "o4-mini"),
            ("gpt-5.4-xhigh", "gpt-5.4"),
            ("gpt-5.5-2026-11-01", "gpt-5.5"),
            ("claude-opus-4-8[1m]", "claude-opus-4-8"),
            ("claude-opus-4-8-20261101-v1:0", "claude-opus-4-8"),
            ("vertex_ai/claude-opus-4-7@default", "claude-opus-4-7"),
            ("grok-4.5-latest", "grok-4.5"),
            ("gemini-3.5-flash-extra-low", "gemini-3.5-flash"),
            ("gemini-3.5-flash-extra-high", "gemini-3.5-flash"),
            ("host/gpt-5.4-high", "gpt-5.4"),
            ("host.gpt-5-4-high", "gpt-5.4"),
        ]);
    }

    [Fact]
    public void AThinkingOrReasoningRunBillsAtTheListedRateForVendorsThatBillItAsOutput()
    {
        AssertSameRates(PricingMap.LoadEmbedded(),
        [
            ("claude-sonnet-5-5-thinking", "claude-sonnet-5-5"),
            ("claude-sonnet-5-5:thinking-high", "claude-sonnet-5-5"),
            ("gemini-4-argon-thinking", "gemini-4-argon"),
            ("gemini-4-argon-thinking-low", "gemini-4-argon"),
            ("deepseek-v4.1-flash-thinking", "deepseek-v4.1-flash"),
            ("zai/glm-5.3:thinking", "zai/glm-5.3"),
            ("grok-4.7-reasoning", "grok-4.7"),
            ("grok-4-7-non-reasoning", "grok-4.7"),
            ("qwen4-max-thinking", "qwen4-max"),
            ("alibaba/qwen3.8-max:thinking", "alibaba/qwen3.8-max"),
            ("qwen3-8-max-thinking", "alibaba/qwen3.8-max"),
            ("qwen3.5-plus-thinking", "qwen3.5-plus"),
            ("kimi-k3-thinking", "kimi-k3"),
            ("moonshot/kimi-k2.6-thinking", "moonshot/kimi-k2.6"),
            ("mistral/mistral-large-4-thinking", "mistral/mistral-large-4"),
            ("mistral-medium-3.5-thinking", "mistral-medium-3.5"),
        ]);
    }

    [Fact]
    public void AQwenThinkingRunBillsAtTheThinkingRateWhereAlibabaListsOne()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, double input, double output) in new[]
        {
            ("qwen-plus-thinking", 0.4e-6, 4e-6),
            ("dashscope/qwen-plus-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-latest-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-2025-12-01-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-2025-09-11-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-2025-07-28-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-2025-07-14-thinking", 0.4e-6, 4e-6),
            ("qwen-plus-2025-04-28-thinking", 0.4e-6, 4e-6),
            ("qwen-turbo-thinking", 0.05e-6, 0.5e-6),
            ("qwen3-30b-a3b-thinking", 0.2e-6, 2.4e-6),
            ("qwen3-14b-thinking", 0.35e-6, 4.2e-6),
            ("qwen3-8b-thinking", 0.18e-6, 2.1e-6),
        })
        {
            PricingRate found = pricing.Find(model) ?? throw new Xunit.Sdk.XunitException(model);
            Assert.Equal((input, output), (found.Input, found.Output));
        }
    }

    [Fact]
    public void AQwenPlusThinkingCacheHitBillsAtTheImplicitCacheRate()
    {
        PricingRate found = F(PricingMap.LoadEmbedded(), "qwen-plus-thinking");
        Assert.Equal((0.5e-6, 0.08e-6), (found.CacheCreate, found.CacheRead));
    }

    [Fact]
    public void AThinkingVariantWithoutADocumentedBillingRuleStaysUnpriced()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[]
        {
            "qwen-plus-2025-01-25-thinking", "gemma-4-31b-it-thinking", "mistral-large-4-reasoning",
            "mistral.devstral-2-123b-thinking", "claude-sonnet-5-5-reasoning", "grok-4.7-thinking",
        })
        {
            Assert.Null(pricing.Find(model));
        }
    }
}
