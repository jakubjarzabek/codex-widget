using System.Text.Json;
using CodexUsage.Pricing;
using JsonException = CodexUsage.Pricing.JsonException;
using PricingRate = CodexUsage.Pricing.Pricing;

namespace CodexUsage.Tests.Pricing;

// Phase 2: map building (litellm.rs, models_dev.rs, pricing.rs layers, embedded snapshot).
// Expected numbers are taken from src/CodexUsage/Pricing/Data/litellm-pricing.json (LiteLLM commit 6627d4f6...),
// models-dev-pricing.json, and the curated tables of data.rs / builtin_pricing.rs; the source is cited per test.
public class MapBuildingTests
{
    private static Row EmbeddedRow(string key)
    {
        PricingMap map = PricingMap.LoadEmbedded();
        return map.Rows.Get(key) ?? throw new InvalidOperationException("no embedded row " + key);
    }

    [Fact]
    public void LoadEmbeddedBuildsOnceAndSharesTheRows()
    {
        PricingMap first = PricingMap.LoadEmbedded();
        PricingMap second = PricingMap.LoadEmbedded();
        Assert.Same(first.Rows, second.Rows);
        Assert.NotNull(first.ModelsDev);
        Assert.False(first.EnableModelsDevFallback);
        Assert.True(first.Rows.Count > 100);
        // Rows are stored in key order, as decode_pricing_table yields them.
        string[] keys = first.Rows.Keys().Select(pair => pair.Key).ToArray();
        Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal).ToArray(), keys);
    }

    [Fact]
    public void LoadEmbeddedIsThreadSafe()
    {
        PricingRows[] rows = new PricingRows[8];
        Parallel.For(0, rows.Length, i => rows[i] = PricingMap.LoadEmbedded().Rows);
        Assert.All(rows, r => Assert.Same(rows[0], r));
    }

    [Fact]
    public void EmbeddedGpt5RowMatchesTheLiteLlmSnapshot()
    {
        // litellm-pricing.json "gpt-5": input 1.25e-06, output 1e-05, cache_read 1.25e-07, max_input_tokens 272000, openai
        Row row = EmbeddedRow("gpt-5");
        PricingRate rates = row.Rates();
        Assert.Equal(Source.LiteLlm, row.Source);
        Assert.Equal(Scope.Direct, row.Scope);
        Assert.Equal(1.25e-6, rates.Input);
        Assert.Equal(1e-5, rates.Output);
        Assert.Equal(1.25e-7, rates.CacheRead);
        Assert.Null(rates.CacheCreate);
        Assert.Null(rates.CacheCreate1h);
        Assert.Null(rates.LongContext);
        Assert.Equal(272000UL, row.ContextLimit);
        // fast-multiplier-overrides.json has no gpt-5; flex-multiplier-overrides.json has gpt-5: 0.5
        Assert.Equal(1.0, rates.FastMultiplier);
        Assert.Equal(0.5, rates.FlexMultiplier);
        Assert.Equal(1.0, rates.UltrafastMultiplier);
        Assert.Same(PricingData.WritesAtInputRate, rates.CacheDefaults);
    }

    [Fact]
    public void EmbeddedGpt5CodexRowMatchesTheLiteLlmSnapshot()
    {
        // litellm-pricing.json "gpt-5-codex": input 1.25e-06, output 1e-05, cache_read 1.25e-07, max_input_tokens 272000
        Row row = EmbeddedRow("gpt-5-codex");
        PricingRate rates = row.Rates();
        Assert.Equal(1.25e-6, rates.Input);
        Assert.Equal(1e-5, rates.Output);
        Assert.Equal(1.25e-7, rates.CacheRead);
        Assert.Null(rates.CacheCreate);
        Assert.Null(rates.LongContext);
        Assert.Equal(272000UL, row.ContextLimit);
        // gpt-5-codex is not in the flex or fast override tables
        Assert.Equal(1.0, rates.FlexMultiplier);
        Assert.Equal(1.0, rates.FastMultiplier);
    }

    [Fact]
    public void EmbeddedGpt5MiniRowMatchesTheLiteLlmSnapshot()
    {
        // litellm-pricing.json "gpt-5-mini": input 2.5e-07, output 2e-06, cache_read 2.5e-08, max_input_tokens 272000
        Row row = EmbeddedRow("gpt-5-mini");
        PricingRate rates = row.Rates();
        Assert.Equal(2.5e-7, rates.Input);
        Assert.Equal(2e-6, rates.Output);
        Assert.Equal(2.5e-8, rates.CacheRead);
        Assert.Equal(272000UL, row.ContextLimit);
        Assert.Equal(0.5, rates.FlexMultiplier);
    }

    [Fact]
    public void EmbeddedGpt55KeepsTheLiteLlmRowAndFillsItsContextLimit()
    {
        // litellm-pricing.json "gpt-5.5": input 5e-06, output 3e-05, cache_read 5e-07, max_input_tokens 1050000
        // fast-multiplier-overrides.json gpt-5.5: 2.5; flex-multiplier-overrides.json gpt-5.5: 0.5
        Row row = EmbeddedRow("gpt-5.5");
        PricingRate rates = row.Rates();
        Assert.Equal(Source.LiteLlm, row.Source);
        Assert.Equal(5e-6, rates.Input);
        Assert.Equal(3e-5, rates.Output);
        Assert.Equal(5e-7, rates.CacheRead);
        Assert.Equal(1050000UL, row.ContextLimit);
        Assert.Equal(2.5, rates.FastMultiplier);
        Assert.Equal(0.5, rates.FlexMultiplier);
    }

    [Fact]
    public void EmbeddedClaudeSonnet45GetsTheCuratedWholeRequestTier()
    {
        // litellm-pricing.json "claude-sonnet-4-5": input 3e-06, output 1.5e-05, cache_create 3.75e-06,
        // cache_create_1h 6e-06, cache_read 3e-07, max_input_tokens 200000, no above-200k fields.
        // data.rs ANTHROPIC_SONNET_4_LONG_CONTEXT: whole request above 200_000 at [6e-6, 22.5e-6, 7.5e-6, 12e-6, 0.6e-6]
        Row row = EmbeddedRow("claude-sonnet-4-5");
        PricingRate rates = row.Rates();
        Assert.Equal(3e-6, rates.Input);
        Assert.Equal(1.5e-5, rates.Output);
        Assert.Equal(3.75e-6, rates.CacheCreate);
        Assert.Equal(6e-6, rates.CacheCreate1h);
        Assert.Equal(3e-7, rates.CacheRead);
        Assert.Equal(200000UL, row.ContextLimit);
        Assert.True(row.WholeRequestTiers);
        LongContext context = Assert.NotNull(rates.LongContext);
        Assert.Equal(LongContextMode.WholeRequest, context.Mode);
        Assert.Equal(200_000UL, context.Threshold);
        Assert.Equal(6e-6, context.Rates.Input);
        Assert.Equal(22.5e-6, context.Rates.Output);
        Assert.Equal(7.5e-6, context.Rates.CacheCreate);
        Assert.Equal(12e-6, context.Rates.CacheCreate1h);
        Assert.Equal(0.6e-6, context.Rates.CacheRead);
        Assert.Equal(200_000UL, rates.LongContextSplitThreshold());
    }

    [Fact]
    public void EmbeddedGeminiRowKeepsItsLiteLlmLongContextRatesAsWholeRequest()
    {
        // litellm-pricing.json "gemini/gemini-2.5-pro": above_200k input 2.5e-06, output 1.5e-05, cache_read 2.5e-07;
        // whole_request_threshold("gemini/...") = 200_000 turns the marginal tier into a whole-request one (litellm.rs).
        Row row = EmbeddedRow("gemini/gemini-2.5-pro");
        PricingRate rates = row.Rates();
        Assert.Equal(1.25e-6, rates.Input);
        Assert.Equal(1e-5, rates.Output);
        Assert.Equal(1.25e-7, rates.CacheRead);
        LongContext context = Assert.NotNull(rates.LongContext);
        Assert.Equal(LongContextMode.WholeRequest, context.Mode);
        Assert.Equal(200_000UL, context.Threshold);
        Assert.Equal(2.5e-6, context.Rates.Input);
        Assert.Equal(1.5e-5, context.Rates.Output);
        Assert.Equal(2.5e-7, context.Rates.CacheRead);
        Assert.Null(context.Rates.CacheCreate);
        Assert.True(row.WholeRequestTiers);
    }

    [Fact]
    public void EmbeddedBuiltinZaiRowsCarryExplicitZeroCacheWrites()
    {
        // builtin_pricing.rs: zai/glm-4.5-air rates(0.2e-6, 1.1e-6, 0.0, 0.03e-6) (test embedded_pricing_patches_z_ai_glm_entries...)
        Row row = EmbeddedRow("zai/glm-4.5-air");
        PricingRate rates = row.Rates();
        Assert.Equal(0.2e-6, rates.Input);
        Assert.Equal(1.1e-6, rates.Output);
        Assert.Equal(0.0, rates.CacheCreate);
        Assert.Equal(0.03e-6, rates.CacheRead);

        PricingRate x = EmbeddedRow("zai/glm-4.5-x").Rates();
        Assert.Equal((2.2e-6, 8.9e-6, 0.0, 0.45e-6), (x.Input, x.Output, x.CacheCreate, x.CacheRead));
        PricingRate v = EmbeddedRow("zai/glm-4.5v").Rates();
        Assert.Equal((0.6e-6, 1.8e-6, 0.0, 0.11e-6), (v.Input, v.Output, v.CacheCreate, v.CacheRead));
    }

    [Fact]
    public void EmbeddedModelsDevLayerHoldsTheSnapshotRows()
    {
        // models-dev-pricing.json: "kimi-k3" cost {cache_read 0.3, cache_write 3, input 3, output 15}, limit.context 1048576
        PricingMap tiers = PricingMap.EmbeddedModelsDevPricing();
        Row kimi = tiers.Rows.Get("kimi-k3")!;
        PricingRate rates = kimi.Rates();
        Assert.Equal(Source.ModelsDev, kimi.Source);
        Assert.Equal(3e-6, rates.Input);
        Assert.Equal(15e-6, rates.Output);
        Assert.Equal(0.3e-6, rates.CacheRead);
        Assert.Equal(3e-6, rates.CacheCreate);
        Assert.Equal(1_048_576UL, kimi.ContextLimit);
        Assert.False(kimi.ExactOnly);

        // "gpt-5-mini" is flagged exactOnly in the snapshot (input 0.25, output 2, context 400000)
        Row mini = tiers.Rows.Get("gpt-5-mini")!;
        Assert.True(mini.ExactOnly);
        Assert.Equal(0.25 / 1_000_000.0, mini.Rates().Input);
        Assert.Equal(400000UL, mini.ContextLimit);

        // "kimi-k2.7-code": input 0.95, output 4 per million
        PricingRate code = tiers.Rows.Get("kimi-k2.7-code")!.Rates();
        Assert.True(Math.Abs(code.Input * 1e6 - 0.95) < 1e-9);
        Assert.True(Math.Abs(code.Output * 1e6 - 4.0) < 1e-9);

        // models priced per asset stay out (test embedded_models_dev_omits_models_priced_per_asset)
        foreach (string model in new[] { "whisper-large-v3", "gemini-2.5-flash-image", "gemini-3-pro-image-preview" })
        {
            Assert.Null(tiers.Rows.Get(model));
        }
        Assert.NotNull(tiers.Rows.Get("gemini-3-flash-preview"));
    }

    // ---- ports of pricing/tests/litellm.rs ----

    [Fact]
    public void EachPricingLoaderLoadsOnlyItsOwnDocument()
    {
        string litellm = "{\"gpt-test\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}";
        string modelsDev = "{\"openai\":{\"models\":{\"gpt-test\":{\"cost\":{\"input\":1.0,\"output\":2.0}}}}}";

        Assert.Equal(1, new PricingMap().LoadJson(litellm));
        Assert.Equal(0, new PricingMap().LoadJson(modelsDev));
        Assert.Equal(1, new PricingMap().LoadModelsDevJsonMissing(modelsDev));
        Assert.Null(new PricingMap().LoadModelsDevJsonMissing(litellm));
    }

    [Fact]
    public void GlmCachePatchKeepsAnExplicitlyPublishedCacheWriteRate()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "zai/glm-test-model": {
                    "input_cost_per_token": 0.2,
                    "output_cost_per_token": 1.1,
                    "cache_read_input_token_cost": 0.03,
                    "cache_creation_input_token_cost": 0.25
                }
            }
            """);
        PricingRate zeroed = PricingRate.Empty with { CacheCreate = 0.0, CacheRead = 0.03 };

        pricing.SupplementPricing("zai/glm-test-model", zeroed, null, "");

        PricingRate entry = pricing.Rows.Get("zai/glm-test-model")!.Rates();
        Assert.Equal(0.25, entry.CacheCreate);
        Assert.Equal(0.03, entry.CacheRead);
    }

    [Fact]
    public void KeepsAbsentLiteLlmCacheRatesAbsent()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gpt-with-cache": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000010,
                    "cache_read_input_token_cost": 0.0000001
                },
                "gpt-without-cache": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000010
                }
            }
            """);

        Assert.True(pricing.Rows.Get("gpt-with-cache")!.Rates().CacheRead.HasValue);
        Assert.False(pricing.Rows.Get("gpt-without-cache")!.Rates().CacheRead.HasValue);
    }

    [Fact]
    public void SkipsInvalidLiteLlmEntriesWithoutDiscardingValidPricing()
    {
        var pricing = new PricingMap();
        int loaded = pricing.LoadJson("""
            {
                "sample_spec": {
                    "max_input_tokens": "max input tokens, if the provider specifies it"
                },
                "gpt-valid": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000010,
                    "max_input_tokens": 123
                }
            }
            """);

        Assert.Equal(1, loaded);
        Assert.NotNull(pricing.Rows.Get("gpt-valid"));
        Assert.Equal(123UL, pricing.Rows.Get("gpt-valid")!.ContextLimit);
    }

    [Fact]
    public void LoadsEveryLiteLlmRateField()
    {
        var pricing = new PricingMap();
        int loaded = pricing.LoadJson("""
            {
                "gpt-every-rate": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000010,
                    "cache_creation_input_token_cost": 0.00000125,
                    "cache_read_input_token_cost": 0.0000001,
                    "input_cost_per_token_above_200k_tokens": 0.000002,
                    "output_cost_per_token_above_200k_tokens": 0.000020,
                    "cache_creation_input_token_cost_above_200k_tokens": 0.0000025,
                    "cache_read_input_token_cost_above_200k_tokens": 0.0000002,
                    "max_input_tokens": 123456,
                    "provider_specific_entry": { "fast": 1.5 }
                }
            }
            """);

        Assert.Equal(1, loaded);
        Row row = pricing.Rows.Get("gpt-every-rate")!;
        PricingRate entry = row.Rates();
        Assert.Equal(1e-6, entry.Input);
        Assert.Equal(10e-6, entry.Output);
        Assert.Equal(1.25e-6, entry.CacheCreate);
        Assert.Equal(0.1e-6, entry.CacheRead);
        Assert.Equal(2e-6, entry.LongContext?.Rates.Input);
        Assert.Equal(20e-6, entry.LongContext?.Rates.Output);
        Assert.Equal(2.5e-6, entry.LongContext?.Rates.CacheCreate);
        Assert.Equal(0.2e-6, entry.LongContext?.Rates.CacheRead);
        Assert.Equal(1.5, entry.FastMultiplier);
        Assert.Equal(123456UL, row.ContextLimit);
    }

    [Fact]
    public void EmbeddedBuildTimePricingIsFiltered()
    {
        string json = EmbeddedSources.FilteredLiteLlmJson();
        Assert.True(json.Length < 200_000);
        Assert.DoesNotContain("\"source\"", json);
        Assert.DoesNotContain("vertex_ai/", json);
        Assert.Contains("claude-opus-4-6", json);
    }

    [Fact]
    public void GoogleZeroTokenRateRowsAreLeftUnpricedWhetherFreeTierOrPricedPerRequest()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gemini/gemma-3-27b-it": {"litellm_provider": "gemini", "input_cost_per_token": 0, "output_cost_per_token": 0},
                "gemini/lyria-3.5": {"litellm_provider": "gemini", "input_cost_per_token": 0, "output_cost_per_token": 0, "output_cost_per_image": 0.08},
                "gemini/gemini-2.5-flash": {"litellm_provider": "gemini", "input_cost_per_token": 3e-7, "output_cost_per_token": 2.5e-6}
            }
            """);

        Assert.Null(pricing.Rows.Get("gemini/gemma-3-27b-it"));
        Assert.Null(pricing.Rows.Get("gemini/lyria-3.5"));
        Assert.Equal(3e-7, pricing.Rows.Get("gemini/gemini-2.5-flash")!.Rates().Input);
    }

    // ---- ports of pricing/tests/models_dev.rs that only need map building ----

    [Fact]
    public void LoadsMissingModelsDevPricingWithoutOverridingLiteLlm()
    {
        var pricing = new PricingMap();
        pricing.LoadJson("""
            {
                "gpt-primary": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000010,
                    "cache_read_input_token_cost": 0.0000001,
                    "max_input_tokens": 123
                },
                "openrouter/gpt-alias": {
                    "input_cost_per_token": 0.000003,
                    "output_cost_per_token": 0.000030,
                    "max_input_tokens": 321
                }
            }
            """);

        const string modelsDevJson = """
            {
                "openai": {
                    "id": "openai",
                    "name": "OpenAI",
                    "models": {
                        "gpt-primary": {
                            "id": "gpt-primary",
                            "name": "GPT Primary",
                            "cost": { "input": 9.0, "output": 90.0, "cache_read": 0.9, "cache_write": 11.25 },
                            "limit": { "context": 999 }
                        },
                        "gpt-fallback": {
                            "id": "gpt-fallback",
                            "name": "GPT Fallback",
                            "cost": { "input": 2.0, "output": 8.0, "cache_read": 0.2, "cache_write": 2.5 },
                            "limit": { "context": 456 }
                        },
                        "gpt-alias": {
                            "id": "gpt-alias",
                            "name": "GPT Alias",
                            "cost": { "input": 4.0, "output": 16.0 },
                            "limit": { "context": 654 }
                        }
                    }
                }
            }
            """;

        Assert.Equal(2, pricing.LoadModelsDevJsonMissing(modelsDevJson));

        Row primary = pricing.Rows.Get("gpt-primary")!;
        Row fallback = pricing.Rows.Get("gpt-fallback")!;
        Row alias = pricing.Rows.Get("gpt-alias")!;
        Assert.Equal(1e-6, primary.Rates().Input);
        Assert.Equal(10e-6, primary.Rates().Output);
        Assert.Equal(0.1e-6, primary.Rates().CacheRead);
        Assert.Equal(123UL, primary.ContextLimit);
        Assert.True(Math.Abs(fallback.Rates().Input - 2e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.Rates().Output - 8e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.Rates().CacheCreate!.Value - 2.5e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.Rates().CacheRead!.Value - 0.2e-6) < PricingConstants.F64Epsilon);
        Assert.Null(fallback.Rates().LongContext?.Rates.Input);
        Assert.Null(fallback.Rates().LongContext?.Rates.Output);
        Assert.Equal(1.0, fallback.Rates().FastMultiplier);
        Assert.Equal(456UL, fallback.ContextLimit);
        Assert.True(Math.Abs(alias.Rates().Input - 4e-6) < PricingConstants.F64Epsilon);
        Assert.Equal(654UL, alias.ContextLimit);
    }

    [Fact]
    public void RejectsMalformedModelsDevProviderPayload()
    {
        var pricing = new PricingMap();
        Assert.Null(pricing.LoadModelsDevJsonMissing("""
            {
                "openai": { "models": { "gpt-fallback": { "cost": { "input": 2.0, "output": 8.0 } } } },
                "broken-provider": { "name": "Broken Provider" }
            }
            """));
        Assert.Equal(0, pricing.Rows.Count);
    }

    [Fact]
    public void LoadsFlatModelsDevPricingSnapshot()
    {
        var pricing = new PricingMap();
        Assert.Equal(1, pricing.LoadModelsDevJsonMissing("""
            {
                "claude-fallback": {
                    "cost": { "input": 3.0, "output": 15.0, "cache_read": 0.3, "cache_write": 3.75 },
                    "limit": { "context": 200000 }
                }
            }
            """));

        Row row = pricing.Rows.Get("claude-fallback")!;
        PricingRate fallback = row.Rates();
        Assert.True(Math.Abs(fallback.Input - 3e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.Output - 15e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.CacheCreate!.Value - 3.75e-6) < PricingConstants.F64Epsilon);
        Assert.True(Math.Abs(fallback.CacheRead!.Value - 0.3e-6) < PricingConstants.F64Epsilon);
        Assert.Equal(200000UL, row.ContextLimit);
    }

    [Fact]
    public void AppliesSpeedMultipliersToQualifiedFlatModelsDevModels()
    {
        var pricing = new PricingMap();
        Assert.Equal(5, pricing.LoadModelsDevJsonMissing("""
            {
                "openai/gpt-6-astra": { "cost": { "input": 10.0, "output": 50.0 } },
                "openai.gpt-5.4": { "cost": { "input": 10.0, "output": 50.0 } },
                "global.openai.gpt-6.1-sol": { "cost": { "input": 10.0, "output": 50.0 } },
                "global.openai.gpt-5.4-mini-2026-03-17": { "cost": { "input": 10.0, "output": 50.0 } },
                "openai.gpt-5.4-mini-extra": { "cost": { "input": 10.0, "output": 50.0 } }
            }
            """));

        foreach ((string name, double fast, double flex) in new[]
        {
            ("openai/gpt-6-astra", 2.0, 0.5),
            ("openai.gpt-5.4", 2.0, 0.5),
            ("global.openai.gpt-6.1-sol", 2.0, 0.5),
            ("global.openai.gpt-5.4-mini-2026-03-17", 1.0, 0.5),
            ("openai.gpt-5.4-mini-extra", 1.0, 1.0),
        })
        {
            PricingRate model = pricing.Rows.Get(name)!.Rates();
            Assert.Equal(fast, model.FastMultiplier);
            Assert.Equal(flex, model.FlexMultiplier);
        }
    }

    [Fact]
    public void EmbeddedModelsDevSnapshotIsParseable()
    {
        var map = new PricingMap();
        Assert.NotNull(map.LoadModelsDevJsonMissing(EmbeddedSources.ModelsDevPricingJson()));
    }

    [Fact]
    public void AcceptsAFetchedModelsDevBodyOnlyWhenItPricesAModel()
    {
        // Phase-2 half of accepts_a_fetched_models_dev_body_only_when_it_prices_a_model: the load counts.
        foreach ((string body, int? expected) in new (string, int?)[]
        {
            ("{\"openai\":{\"models\":{\"gpt-test\":{\"cost\":{\"input\":1.0,\"output\":2.0}}}}}", 1),
            ("{\"gpt-test\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}", null),
            ("{}", 0),
            ("{\"openai\":{\"models\":{\"free\":{\"cost\":{\"input\":0.0,\"output\":0.0}}}}}", 0),
            ("{\"openai\":{\"models\":{\"unpriced\":{\"modalities\":{\"input\":[],\"output\":[\"text\"]},\"cost\":{\"input\":1.0,\"output\":2.0}}}}}", 0),
        })
        {
            Assert.Equal(expected, new PricingMap().LoadModelsDevJsonMissing(body));
        }
    }

    [Fact]
    public void LiveModelsDevPricingPrefersTheAuthoringCatalogOverResellers()
    {
        // Behavioural check of the claim ranking in load_models_dev_models: owner (anthropic) beats a reseller.
        var pricing = new PricingMap();
        pricing.LoadModelsDevJsonMissing("""
            {
                "zzz-reseller": { "models": { "claude-test": { "cost": { "input": 9.0, "output": 90.0 } } } },
                "anthropic": { "models": { "claude-test": { "cost": { "input": 3.0, "output": 15.0 } } } }
            }
            """);
        Assert.Equal(3.0 / 1_000_000.0, pricing.Rows.Get("claude-test")!.Rates().Input);
    }

    // ---- JSON number reading and filter ----

    [Fact]
    public void RatesAreParsedWithCorrectRounding()
    {
        // build.rs FLOAT_PROBE: serde_json's default parser misrounds this rate by one ULP (to 1.5000000000000002e-07);
        // the port deliberately uses the correctly rounded .NET parser instead.
        using var doc = JsonDocument.Parse("""{"a":1.4999999999999999e-07,"b":1.25e-06,"c":0.5,"d":272000}""");
        JsonElement root = doc.RootElement;
        Assert.Equal(1.5e-07, JsonValues.OptionalF64(root, "a"));
        Assert.Equal(1.25e-6, JsonValues.OptionalF64(root, "b"));
        Assert.Equal(0.5, JsonValues.OptionalF64(root, "c"));
        Assert.Equal(272000.0, JsonValues.OptionalF64(root, "d"));
        Assert.Equal(272000UL, JsonValues.OptionalU64(root, "d"));
        Assert.Null(JsonValues.OptionalF64(root, "missing"));
        Assert.Throws<JsonException>(() => { _ = JsonValues.OptionalU64(root, "c"); });
    }

    [Fact]
    public void PaidHostProvidersListOnlyProvidersWithAPositiveTokenRate()
    {
        // Port of lists_only_providers_with_a_positive_token_rate_as_paid_hosts (litellm_filter.rs)
        List<string>? hosts = LiteLlmFilter.PaidHostProviders("""
            {
                "kyma/glm-4.7-flash": {"litellm_provider":"kyma","input_cost_per_token":0.000000081,"output_cost_per_token":0.00000054},
                "kyma/free-model": {"litellm_provider":"kyma","input_cost_per_token":0,"output_cost_per_token":0},
                "ollama/codellama": {"litellm_provider":"ollama","input_cost_per_token":0,"output_cost_per_token":0},
                "openrouter/out-only": {"litellm_provider":"openrouter","output_cost_per_token":0.000001},
                "sample_spec": "not a row"
            }
            """, """
            {
                "zai-org/glm-4.7-flash": {"cost": {"input": 0.07, "output": 0.4}, "provider": "novita-ai"},
                "free/model": {"cost": {"input": 0, "output": 0}, "provider": "local-runtime"}
            }
            """);
        Assert.Equal(["kyma", "novita-ai", "openrouter"], hosts);
    }

    [Fact]
    public void FilterAdmitsFreeDirectRowsAndExcludesSamePrefixHostedRows()
    {
        // Port of admits_free_direct_rows_and_excludes_same_prefix_hosted_rows (litellm_filter.rs)
        string? filtered = LiteLlmFilter.FilterPricingJson("""
            {
                "deepseek-chat": {"litellm_provider":"deepseek","input_cost_per_token":0.00000028,"output_cost_per_token":0.00000042},
                "deepseek/deepseek-v3": {"litellm_provider":"deepseek","input_cost_per_token":0.00000027,"output_cost_per_token":0.0000011},
                "deepseek.v3.2": {"litellm_provider":"bedrock_converse","input_cost_per_token":0.00000062,"output_cost_per_token":0.00000185},
                "deepseek-v3-2-251201": {"litellm_provider":"volcengine","input_cost_per_token":0,"output_cost_per_token":0},
                "deepseek/deepseek-test": {"litellm_provider":"deepseek","input_cost_per_token":0,"output_cost_per_token":0},
                "deepseek-vendor-test": {"litellm_provider":"reseller","input_cost_per_token":0.000001,"output_cost_per_token":0.000002}
            }
            """, EmbeddedSources.LiteLlmSources()!);
        using var document = System.Text.Json.JsonDocument.Parse(filtered!);
        Assert.Equal(
            ["deepseek-chat", "deepseek/deepseek-test", "deepseek/deepseek-v3"],
            document.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
    }

    [Fact]
    public void FilterKeepsTheTwoExistingExactKeyAdmissions()
    {
        // Port of keeps_the_two_existing_exact_key_admissions
        string?[] keys = EmbeddedSources.LiteLlmSources()!.Embedded.Select(r => r.Key).Where(k => k != null).ToArray();
        Assert.Equal(["o3", "o4-mini"], keys);
    }

    [Fact]
    public void FilterRetainsPublishedOneHourCacheRatesAndDropsOtherFields()
    {
        // Ports of retains_published_one_hour_cache_rates / drops_other_families_and_fields_the_loader_does_not_read
        string? filtered = LiteLlmFilter.FilterPricingJson(
            "{\"claude-test\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002,\"litellm_provider\":\"anthropic\",\"supports_vision\":true,\"cache_creation_input_token_cost_above_1hr\":0.000007,\"cache_creation_input_token_cost_above_1hr_above_200k_tokens\":0.000014},\"vertex_ai/gemini-test\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002},\"gpt-no-output\":{\"input_cost_per_token\":0.000001}}",
            EmbeddedSources.LiteLlmSources()!);
        using var document = System.Text.Json.JsonDocument.Parse(filtered!);
        System.Text.Json.JsonElement test = document.RootElement.GetProperty("claude-test");
        Assert.Single(document.RootElement.EnumerateObject());
        Assert.Equal(7e-6, test.GetProperty("cache_creation_input_token_cost_above_1hr").GetDouble());
        Assert.Equal(14e-6, test.GetProperty("cache_creation_input_token_cost_above_1hr_above_200k_tokens").GetDouble());
        Assert.False(test.TryGetProperty("supports_vision", out _));
    }

    [Fact]
    public void FilterKeepsServiceTierMultipliers()
    {
        // Port of the filter half of keeps_service_tier_multipliers_in_embedded_pricing
        string? filtered = LiteLlmFilter.FilterPricingJson("""
            {
                "gpt-test": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000002,
                    "provider_specific_entry": { "fast": 2, "flex": 0.5 }
                },
                "gpt-flex-only": {
                    "input_cost_per_token": 0.000001,
                    "output_cost_per_token": 0.000002,
                    "provider_specific_entry": { "fast": null, "flex": 0.25 }
                }
            }
            """, EmbeddedSources.LiteLlmSources()!);
        var pricing = new PricingMap();
        pricing.LoadJson(filtered!);
        PricingRate both = pricing.Rows.Get("gpt-test")!.Rates();
        Assert.Equal(2.0, both.FastMultiplier);
        Assert.Equal(0.5, both.FlexMultiplier);
        PricingRate flexOnly = pricing.Rows.Get("gpt-flex-only")!.Rates();
        Assert.Equal(1.0, flexOnly.FastMultiplier);
        Assert.Equal(0.25, flexOnly.FlexMultiplier);
    }

    [Fact]
    public void PaidHostProvidersAreInjectedIntoTheEmbeddedSources()
    {
        // build.rs embed_litellm_sources: paidHostProviders is computed from the unfiltered snapshots.
        List<string> paid = EmbeddedSources.LiteLlmSources()!.PaidHostProviders;
        Assert.NotEmpty(paid);
        Assert.Contains("openrouter", paid);
        Assert.Equal(paid.OrderBy(p => p, StringComparer.Ordinal).ToList(), paid);
        Assert.DoesNotContain("ollama", paid);
    }
}
