using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/curated.rs
public class CuratedTests
{
    [Fact]
    public void DirectProvidersCoverEveryCuratedVendor()
    {
        List<string> providers = EmbeddedSources.LiteLlmSources()!.DirectProviders;
        foreach (Supplement model in BuiltinPricingTable.BuiltinPricing)
        {
            Assert.Contains(model.Provider, providers);
        }
    }

    [Fact]
    public void GptVendorDefaultsDoNotDependOnTheServingHost()
    {
        var pricing = new PricingMap();
        foreach (string host in new[] { "azure_ai", "github_copilot", "bedrock_mantle", "databricks" })
        {
            string model = host + "/gpt-5.4";
            pricing.LoadJson("{\"" + model + "\": {\"input_cost_per_token\": 0.0000025, \"output_cost_per_token\": 0.000015, \"litellm_provider\": \"" + host + "\"}}");
            PricingRate price = pricing.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;
            Assert.Equal(2.5e-6, price.CacheCreationRate());
        }
    }

    [Fact]
    public void EveryCuratedRowFillsOnlyTheRatesALoadedRowLeavesOut()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "glm-5": {"input_cost_per_token": 9, "output_cost_per_token": 10},
                "zai/glm-4.5": {"input_cost_per_token": 9, "output_cost_per_token": 10, "cache_read_input_token_cost": 7}
            }
            """);
        pricing.PutBuiltinPricing();
        PricingRate glm5 = pricing.ResolveAt(null, [("glm-5", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((9.0, 10.0), (glm5.Input, glm5.Output));
        Assert.Equal((0.0, 0.2e-6), (glm5.CacheCreate, glm5.CacheRead));
        PricingRate glm45 = pricing.ResolveAt(null, [("zai/glm-4.5", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((0.0, 7.0), (glm45.CacheCreate, glm45.CacheRead));
    }

    [Fact]
    public void CuratedContextLimitsFillLiteLlmGapsAheadOfModelsDev()
    {
        var live = new PricingMap();
        live.InsertTestLimit("gpt-5.6-sol", 654_321);
        int lookups = 0;
        Func<PricingMap?> fetch = () =>
        {
            lookups++;
            return live;
        };
        PricingMap curated = Layered(new PricingMap(), null);
        Assert.Equal(1_050_000UL, curated.ContextLimitWithLive("gpt-5.6-sol", fetch));
        Assert.Equal(0, lookups);

        var litellm = new PricingMap();
        litellm.LoadJson("""{"gpt-5.6-sol": {"input_cost_per_token": 1, "output_cost_per_token": 2, "max_input_tokens": 922000}}""");
        Assert.Equal(922_000UL, Layered(litellm, null).ContextLimitWithLive("gpt-5.6-sol", fetch));
    }

    [Fact]
    public void CuratedRowsUseTheSharedSpeedPolicyWhenThePrimaryEntryIsMissing()
    {
        var pricing = new PricingMap();
        pricing.PutBuiltinPricing();
        Assert.Equal(0.5, pricing.ResolveAt(null, [("gpt-5.1", MatchKind.Exact)], null)!.Value.Rates.FlexMultiplier);
    }

    [Fact]
    public void LiteLlmGptRowsWithoutACacheWriteRateBillItAtTheInputRate()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, double input, double read) in new[]
        {
            ("gpt-5.1-codex", 1.25e-6, 0.125e-6),
            ("gpt-5.2-codex", 1.75e-6, 0.175e-6),
            ("gpt-5.2", 1.75e-6, 0.175e-6),
        })
        {
            PricingRate entry = pricing.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;
            Assert.Null(entry.CacheCreate);
            Assert.Equal(input, entry.CacheCreationRate());
            Assert.Equal(read, entry.CacheRead);
        }
    }

    [Fact]
    public void SupplementsPreserveAllPublishedPricesAndContextMetadata()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {"gpt-5.2-codex": {
                "input_cost_per_token": 10,
                "output_cost_per_token": 20,
                "cache_creation_input_token_cost": 30,
                "cache_read_input_token_cost": 40,
                "max_input_tokens": 123,
                "provider_specific_entry": {"fast": 3, "flex": 0.25}
            }}
            """);
        pricing.PutBuiltinPricing();
        PricingRate entry = pricing.Find("gpt-5.2-codex")!.Value;
        Assert.Equal(10.0, entry.Input);
        Assert.Equal(20.0, entry.Output);
        Assert.Equal(30.0, entry.CacheCreate);
        Assert.Equal(40.0, entry.CacheRead);
        Assert.Equal(3.0, entry.FastMultiplier);
        Assert.Equal(0.25, entry.FlexMultiplier);
        Assert.Equal(123UL, pricing.ContextLimit("gpt-5.2-codex"));
    }

    [Fact]
    public void ProviderPrefixedIdsAreBilledAtTheVendorListPriceOffline()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[] { "anthropic/claude-sonnet-4", "openrouter/anthropic/claude-sonnet-4:beta" })
        {
            PricingRate entry = pricing.Find(model)!.Value;
            Assert.Equal(3e-6, entry.Input);
            Assert.Equal(15e-6, entry.Output);
            Assert.Equal(3.75e-6, entry.CacheCreate);
            Assert.Equal(0.3e-6, entry.CacheRead);
        }
    }

    [Fact]
    public void OnlineAndOfflineApplyTheSameCacheSupplements()
    {
        PricingMap offline = PricingMap.LoadEmbedded();
        PricingMap online = PricingMap.LoadEmbedded();
        online.RefreshLiteLlm(load => Assert.True(load(EmbeddedSources.FilteredLiteLlmJson())));
        foreach ((string model, double expectedWrite) in new[] { ("zai/glm-4.5", 0.0), ("gpt-5.2-codex", 1.75e-6) })
        {
            PricingRate live = online.Find(model)!.Value;
            PricingRate embedded = offline.Find(model)!.Value;
            Assert.Equal(expectedWrite, live.CacheCreationRate());
            Assert.Equal(embedded.CacheCreationRate(), live.CacheCreationRate());
            Assert.Equal(embedded.CacheRead, live.CacheRead);
        }
    }

    [Fact]
    public void CacheReadFallbackIsIndependentOfCacheWriteFamily()
    {
        foreach (string model in new[] { "gpt-5.3-codex-xhigh", "auto/openai/gpt-oss-120b" })
        {
            PricingRate pricing = PricingMap.LoadEmbedded().ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;
            Assert.Null(pricing.CacheRead);
            Assert.Equal(pricing.Input * 0.1, pricing.CacheReadRateAt(pricing.Input));
            Assert.Equal(pricing.Input, pricing.CacheCreationRate());
        }
    }

    [Fact]
    public void ModelVendorPrecedenceIsIndependentOfSegmentOrder()
    {
        foreach (string model in new[] { "claude-proxy/openai.gpt-5", "openai.gpt-5/claude-proxy", "claude-proxy.openai.gpt-5" })
        {
            Assert.Equal(PricingData.WritesAtInputRate, RowFunctions.CacheDefaults(model, "anthropic"));
        }
        Assert.Equal(PricingData.WritesSurcharged, RowFunctions.CacheDefaults("proxy/anthropic.claude-sonnet-4", "openai"));
        Assert.Equal(PricingData.WritesSurcharged, RowFunctions.CacheDefaults("proxy/openai-claude-sonnet", null));
        foreach (string model in new[] { "claude-proxy/openai.gpt-6.2-astra", "openai.gpt-6.2-astra/claude-proxy" })
        {
            Assert.Equal(PricingData.OpenAiGpt6ReducedRead, RowFunctions.CacheDefaults(model, null));
        }
    }

    [Fact]
    public void HostedOpenAiModelNamesKeepOpenAiCacheWriteDefaults()
    {
        foreach ((string model, string provider) in new[]
        {
            ("bedrock_mantle/openai.gpt-5.4", "bedrock_mantle"),
            ("global.openai.gpt-5.4", "bedrock_converse"),
            ("us.openai.gpt-5.5", "bedrock_converse"),
            ("oci/openai.gpt-5", "oci"),
            ("snowflake/openai-gpt-5", "snowflake"),
            ("azure_ai/codex-mini", "azure_ai"),
        })
        {
            var map = new PricingMap();
            map.LoadJson("{\"" + model + "\": {\"input_cost_per_token\": 1e-6, \"output_cost_per_token\": 2e-6, \"litellm_provider\": \"" + provider + "\"}}");
            PricingRate pricing = map.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;
            Assert.Equal(pricing.Input, pricing.CacheCreationRate());
            Assert.Equal(pricing.Input, pricing.OneHourCacheCreationRate());
        }
    }

    [Fact]
    public void RowsWithoutCacheRatesUseTheModelVendorsDocumentedMultipliers()
    {
        var cases = new (string Model, double[] Multipliers)[]
        {
            ("claude-sonnet-4-5", [1.25, 2.0, 0.1]),
            ("claude-opus-5-5", [1.25, 2.0, 0.05]),
            ("claude-sonnet-5.5", [1.25, 2.0, 0.05]),
            ("claude-fable-5-2", [1.25, 2.0, 0.025]),
            ("claude-mythos-5.1", [1.25, 2.0, 0.025]),
            ("claude-fable-5", [1.25, 2.0, 0.1]),
            ("claude-mythos-5", [1.25, 2.0, 0.1]),
            ("gpt-5.5", [1.0, 1.0, 0.1]),
            ("gpt-5.6-sol", [1.25, 2.5, 0.1]),
            ("openai/gpt-6-astra", [1.25, 2.5, 0.1]),
            ("gpt-6.1-sol", [1.25, 2.5, 0.05]),
            ("global.openai.gpt-6.2-astra", [1.25, 2.5, 0.05]),
            ("gemini-3-flash", [1.0, 1.0, 0.1]),
            ("gemini/gemini-4-carbon", [1.0, 1.0, 0.05]),
            ("deepseek-v4-flash", [1.0, 1.0, 0.02]),
            ("xai/grok-4.7", [1.0, 1.0, 0.25]),
            ("grok-4.5-build", [1.0, 1.0, 0.15]),
            ("moonshotai/kimi-k3", [1.0, 2.0, 0.1]),
            ("zai/glm-5.3", [1.0, 1.0, 0.2]),
            ("qwen3-coder-plus", [1.0, 1.0, 0.2]),
            ("minimax/MiniMax-M3", [1.0, 1.0, 0.2]),
            ("mistral/devstral-medium-2", [1.0, 1.0, 0.1]),
            ("bedrock/amazon.nova-pro-v1:0", [1.0, 1.0, 0.25]),
            ("unidentified-model", [1.25, 2.0, 0.1]),
        };
        var pricing = new PricingMap();
        foreach (var (model, _) in cases)
        {
            pricing.LoadJson("{\"" + model + "\": {\"input_cost_per_token\": 1e-6, \"output_cost_per_token\": 2e-6}}");
        }
        foreach (var (model, expectedRates) in cases)
        {
            PricingRate rates = pricing.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates;
            double[] actual =
            [
                rates.CacheCreationRate() / rates.Input,
                rates.OneHourCacheCreationRate() / rates.Input,
                rates.CacheReadRateAt(rates.Input) / rates.Input,
            ];
            for (int i = 0; i < 3; i++)
            {
                Assert.True(Math.Abs(actual[i] - expectedRates[i]) < 1e-12, model + ": " + actual[i] + " != " + expectedRates[i]);
            }
        }
    }

    [Fact]
    public void DisputedListPricesBillTheVendorRateOnlineAndOffline()
    {
        PricingMap offline = PricingMap.LoadEmbedded();
        PricingMap online = PricingMap.LoadEmbedded();
        online.RefreshLiteLlm(load => Assert.True(load("""
            {
                "vertex_ai/gemini-2.0-flash": {"input_cost_per_token": 1.5e-7, "output_cost_per_token": 6e-7, "litellm_provider": "vertex_ai"},
                "gemini-2.0-flash": {"input_cost_per_token": 1.5e-7, "output_cost_per_token": 6e-7, "litellm_provider": "vertex_ai-language-models"},
                "deepseek/deepseek-v3.2": {"input_cost_per_token": 2.8e-7, "output_cost_per_token": 4e-7, "cache_read_input_token_cost": 2.8e-8, "litellm_provider": "deepseek"},
                "deepseek/deepseek-chat": {"input_cost_per_token": 2.8e-7, "output_cost_per_token": 4.2e-7, "cache_creation_input_token_cost": 0, "cache_read_input_token_cost": 2.8e-8, "litellm_provider": "deepseek"}
            }
            """)));
        foreach (PricingMap pricing in new[] { offline, online })
        {
            foreach ((string model, double[] expected) in new[]
            {
                ("kimi-k2-thinking", new[] { 0.6e-6, 2.5e-6, 0.6e-6, 0.15e-6 }),
                ("moonshot/kimi-k2-thinking", new[] { 0.6e-6, 2.5e-6, 0.6e-6, 0.15e-6 }),
                ("kimi-k2-turbo-preview", new[] { 1.15e-6, 8e-6, 1.15e-6, 0.15e-6 }),
                ("deepseek-v3.2", new[] { 0.28e-6, 0.42e-6, 0.28e-6, 0.028e-6 }),
                ("gemini-2.0-flash", new[] { 0.1e-6, 0.4e-6, 0.1e-6, 0.025e-6 }),
            })
            {
                PricingRate rates = pricing.ResolveAt(model, [(model, MatchKind.Fuzzy)], null)!.Value.Rates;
                Assert.Equal(expected, new[] { rates.Input, rates.Output, rates.CacheCreationRate(), rates.CacheReadRateAt(rates.Input) });
            }
        }
        Assert.Equal(0.0, online.Find("deepseek-chat")!.Value.CacheCreationRate());
    }

    [Fact]
    public void CuratedRowsKeepTheWriteRateTheirLoadedRowPublishes()
    {
        foreach ((string key, string model, string provider, string input, double output, string published, double expected) in new[]
        {
            ("deepseek/deepseek-v3.2", "deepseek-v3.2", "deepseek", "2.8e-7", 0.42e-6, "0", 0.0),
            ("deepseek/deepseek-v3.2", "deepseek-v3.2", "deepseek", "2.8e-7", 0.42e-6, "5e-7", 0.5e-6),
            ("moonshot/kimi-k2-thinking", "kimi-k2-thinking", "moonshot", "6e-7", 2.5e-6, "0", 0.0),
            ("moonshot/kimi-k2-thinking", "kimi-k2-thinking", "moonshot", "6e-7", 2.5e-6, "7e-7", 0.7e-6),
        })
        {
            PricingMap pricing = PricingMap.LoadEmbedded();
            pricing.RefreshLiteLlm(load => Assert.True(load(
                "{\"" + key + "\": {\"input_cost_per_token\": " + input + ", \"output_cost_per_token\": 4e-7, \"cache_creation_input_token_cost\": " + published + ", \"litellm_provider\": \"" + provider + "\"}}")));
            PricingRate rates = pricing.Find(model)!.Value;
            Assert.Equal((output, expected), (rates.Output, rates.CacheCreationRate()));
        }
    }
}
