using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/resolver.rs. Tests that configure user pricing overrides (out of scope) keep only their
// override-free parts; the dropped parts are named in comments.
public class ResolverTests
{
    private static PricingRate F(PricingMap map, string model) => map.Find(model)!.Value;

    private static PricingMap Json(string json, int? expected = null)
    {
        var map = new PricingMap();
        int loaded = map.LoadJson(json);
        if (expected is { } count)
        {
            Assert.Equal(count, loaded);
        }
        return map;
    }

    private static PricingMap ModelsDev(string json)
    {
        var map = new PricingMap();
        map.LoadModelsDevJsonMissing(json);
        return map;
    }

    [Fact]
    public void CaseInsensitiveIdentityBeatsAHostedFuzzyHit()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        string model = "GLM-4.7";
        var found = pricing.Explain(model, [(model, MatchKind.Fuzzy)])!.Value;
        Assert.Equal("glm-4.7", found.RowKey);
        PricingRate rates = F(pricing, model);
        Assert.Equal((0.60e-6, 2.20e-6), (rates.Input, rates.Output));
    }

    [Fact]
    public void CaseSensitiveHostedIdentityBeatsAFoldedVendorMatch()
    {
        PricingMap primary = Json("""
            {"deepseek/deepseek-fixture.1": {
                "litellm_provider": "deepseek", "input_cost_per_token": 1,
                "output_cost_per_token": 2, "max_input_tokens": 1000
            }}
            """);
        PricingMap hosted = ModelsDev("""
            {
                "host/DeepSeek-Fixture.1": {
                    "cost": {"input": 9000000, "output": 10000000}, "limit": {"context": 2000}
                },
                "host/Case-Only.1": {
                    "cost": {"input": 3000000, "output": 4000000}, "limit": {"context": 3000}
                }
            }
            """);
        PricingMap pricing = Layered(primary, hosted);
        foreach ((string model, double input, ulong limit) in new[]
        {
            ("host/DeepSeek-Fixture.1", 9.0, 2000UL),
            ("host/DeepSeek-Fixture-1", 9.0, 2000UL),
            ("DEEPSEEK-FIXTURE.1", 1.0, 1000UL),
            ("host/case-only.1", 3.0, 3000UL),
        })
        {
            Assert.Equal(input, F(pricing, model).Input);
            Assert.Equal(limit, pricing.ContextLimit(model));
        }
    }

    [Fact]
    public void CaseFallbackKeepsTheDirectVendorsSchedule()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        string model = "DEEPSEEK-V4-PRO";
        long instant = Timestamp("2026-11-17T03:00:00Z");
        var (_, rates) = pricing.ResolveOnRouteAt(model, [(model, MatchKind.Fuzzy)], BillingRoute.Direct("deepseek"), instant)!.Value;
        Assert.Equal((1.32e-6, 3.96e-6), (rates.Input, rates.Output));
    }

    [Fact]
    public void VendorSpellingsBillTheVendorRowAndTheBedrockSpellingBillsBedrock()
    {
        PricingMap pricing = Json("""
            {
                "deepseek/deepseek-v3.2": {
                    "litellm_provider": "deepseek",
                    "input_cost_per_token": 0.00000028,
                    "output_cost_per_token": 0.00000040
                },
                "deepseek.v3.2": {
                    "litellm_provider": "bedrock_converse",
                    "input_cost_per_token": 0.00000062,
                    "output_cost_per_token": 0.00000185
                }
            }
            """);
        foreach ((string model, double input, double output) in new[]
        {
            ("deepseek-v3-2", 0.28e-6, 0.40e-6),
            ("deepseek-v3.2", 0.28e-6, 0.40e-6),
            ("deepseek/deepseek-v3.2", 0.28e-6, 0.40e-6),
            ("deepseek.v3.2", 0.62e-6, 1.85e-6),
        })
        {
            PricingRate price = F(pricing, model);
            Assert.Equal((input, output), (price.Input, price.Output));
        }
    }

    [Fact]
    public void DirectVendorRequestsDoNotUseBedrockRowsForDottedIds()
    {
        string model = "deepseek.v4.flash";
        (string, MatchKind)[] directCandidates = [("deepseek/deepseek.v4.flash", MatchKind.Exact), (model, MatchKind.Fuzzy)];
        (string, MatchKind)[] candidates = [(model, MatchKind.Fuzzy)];
        foreach (string hostKey in new[] { "deepseek.v4.flash", "bedrock/deepseek.v4.flash" })
        {
            var pricing = new PricingMap();
            Assert.Equal(1, pricing.LoadJson("{\"" + hostKey + "\":{\"litellm_provider\":\"bedrock\",\"input_cost_per_token\":2,\"output_cost_per_token\":2}}"));
            Assert.Null(pricing.ResolveOnRouteAt(model, candidates, BillingRoute.Direct("deepseek"), null));
            Assert.Null(pricing.ResolveAt(model, directCandidates, null));
            Assert.Equal(2.0, F(pricing, model).Input);
            Assert.Equal(1, pricing.LoadJson("{\"deepseek/deepseek.v4.flash\":{\"litellm_provider\":\"deepseek\",\"input_cost_per_token\":1,\"output_cost_per_token\":1}}"));
            Assert.Equal(2.0, pricing.ResolveOnRouteAt(model, candidates, BillingRoute.Foreign, null)!.Value.Rates.Input);
            Assert.Equal(1.0, pricing.ResolveOnRouteAt(model, candidates, BillingRoute.Direct("deepseek"), null)!.Value.Rates.Input);
        }
    }

    [Fact]
    public void LoggedHostPrecedesInferenceFromADottedModelId()
    {
        PricingMap pricing = Json("""
            {
                "deepseek.v3.2":{"litellm_provider":"bedrock_converse","input_cost_per_token":2,"output_cost_per_token":2},
                "azure/deepseek.v3.2":{"litellm_provider":"azure","input_cost_per_token":3,"output_cost_per_token":3},
                "azure/DeepSeek.v3.1":{"litellm_provider":"azure","input_cost_per_token":4,"output_cost_per_token":4},
                "deepseek.v3.1":{"litellm_provider":"bedrock_converse","input_cost_per_token":2,"output_cost_per_token":2},
                "deepseek.v3":{"litellm_provider":"bedrock_converse","input_cost_per_token":2,"output_cost_per_token":2}
            }
            """);
        foreach ((string model, MatchKind kind, double expected) in new[]
        {
            ("deepseek.v3.2", MatchKind.Exact, 3.0),
            ("deepseek.v3.1", MatchKind.StrictExact, 4.0),
            ("deepseek.v3", MatchKind.Exact, 2.0),
        })
        {
            (string, MatchKind)[] candidates = [(model, MatchKind.Fuzzy), ("azure/" + model, kind)];
            Assert.Equal(expected, pricing.ResolveAt(model, candidates, null)!.Value.Rates.Input);
        }
    }

    [Fact]
    public void MixedCaseDottedIdsAndHostPrefixesSelectTheSameListing()
    {
        PricingMap pricing = Json("""
            {
                "bedrock/Amazon.Nova":{"litellm_provider":"bedrock","input_cost_per_token":2,"output_cost_per_token":2},
                "nova":{"input_cost_per_token":1,"output_cost_per_token":1}
            }
            """);
        foreach (string model in new[] { "AmAzOn-BeDrOcK/Amazon.Nova", "Amazon.Nova" })
        {
            (string, MatchKind)[] candidates = [("nova", MatchKind.Fuzzy), (model, MatchKind.Fuzzy)];
            Assert.Equal(2.0, pricing.ResolveAt(model, candidates, null)!.Value.Rates.Input);
        }
    }

    [Fact]
    public void AllMatchKindsPreferTheSameIdOverLongerPrimaryKeys()
    {
        PricingMap primary = Json("""
            {
                "sample-1.5-pro": {"input_cost_per_token": 9, "output_cost_per_token": 9},
                "sample-1.5": {"input_cost_per_token": 1, "output_cost_per_token": 1}
            }
            """);
        PricingMap embedded = Json("""{"o1": {"input_cost_per_token": 15, "output_cost_per_token": 60}}""");
        primary.LoadJson("""{"azure/o1-mini": {"input_cost_per_token": 1.21, "output_cost_per_token": 4.84}}""");
        primary.CompleteLayers(embedded);
        foreach (MatchKind kind in new[] { MatchKind.StrictExact, MatchKind.Exact, MatchKind.Fuzzy })
        {
            string model = kind == MatchKind.StrictExact ? "sample-1.5" : "sample-1-5";
            Assert.Equal(1.0, primary.ResolveAt(null, [(model, kind)], null)!.Value.Rates.Input);
        }
        foreach (MatchKind kind in new[] { MatchKind.Exact, MatchKind.Fuzzy })
        {
            Assert.Equal(15.0, primary.ResolveAt(null, [("o1", kind)], null)!.Value.Rates.Input);
        }
    }

    [Fact]
    public void StrictCandidatesOnlyAdmitLiteralPrimaryKeys()
    {
        var pricing = new PricingMap();
        PricingMap embedded = Json("""
            {
                "reseller/model-1.5": {"input_cost_per_token": 8, "output_cost_per_token": 9},
                "model-1.5": {"input_cost_per_token": 1, "output_cost_per_token": 2}
            }
            """);
        pricing.CompleteLayers(embedded);
        var (matched, rates) = pricing.ResolveAt(null, [("reseller/model-1.5", MatchKind.StrictExact), ("model-1.5", MatchKind.Fuzzy)], null)!.Value;
        Assert.Equal("model-1.5", matched);
        Assert.Equal(1.0, rates.Input);
    }

    [Fact]
    public void SameIdentityInTheFallbackBeatsADistinctVendorModel()
    {
        PricingMap pricing = Json("""{"deepseek-v3.2": {"litellm_provider":"deepseek","input_cost_per_token": 1, "output_cost_per_token": 2}}""");
        PricingMap embedded = Json("""{"reseller/deepseek-v3.2-speciale": {"input_cost_per_token": 8, "output_cost_per_token": 9}}""");
        pricing.CompleteLayers(embedded);
        Assert.Equal(8.0, F(pricing, "reseller/deepseek-v3.2-speciale").Input);
    }

    [Fact]
    public void DirectPricingKeepsTheFallbackRowForDistinctVariants()
    {
        PricingMap pricing = Json("""{"deepseek-v4-flash": {"input_cost_per_token": 1, "output_cost_per_token": 2}}""");
        PricingMap embedded = Json("""{"reseller/deepseek-v4-flash-0731": {"input_cost_per_token": 8, "output_cost_per_token": 9}}""");
        pricing.CompleteLayers(embedded);
        Assert.Equal(1.0, F(pricing, "deepseek-v4-flash").Input);
        Assert.Equal(8.0, F(pricing, "reseller/deepseek-v4-flash-0731").Input);
    }

    [Fact]
    public void NormalizedModelIdKeepsProviderQualification()
    {
        var pricing = new PricingMap();
        PricingMap embedded = Json("""
            {
                "deepseek-v3-1": {"input_cost_per_token": 1, "output_cost_per_token": 2},
                "deepseek/deepseek-v3.1": {"input_cost_per_token": 8, "output_cost_per_token": 9}
            }
            """);
        pricing.CompleteLayers(embedded);
        Assert.Equal(8.0, F(pricing, "deepseek/deepseek-v3-1").Input);
    }

    [Fact]
    public void BareHostedRowsPriceEachSeparatorSpellingWhenNoDirectRowExists()
    {
        PricingMap pricing = Json("""
            {
                "deepseek.v3.2": {"litellm_provider":"bedrock_converse","input_cost_per_token": 0.62, "output_cost_per_token": 1.85},
                "free-hosted": {"litellm_provider":"bedrock","input_cost_per_token": 0, "output_cost_per_token": 0}
            }
            """);
        foreach (string model in new[] { "deepseek.v3.2", "deepseek-v3-2", "deepseek-v3.2" })
        {
            PricingRate price = F(pricing, model);
            Assert.Equal(0.62, price.Input);
            Assert.Equal(1.85, price.Output);
        }
        Assert.Null(pricing.Find("free-hosted"));
    }

    [Fact]
    public void FreeHostedRowsAnswerOnlyTheirQualifiedIdentity()
    {
        PricingMap table = Json("""
            {
                "host/free-1.5": {"litellm_provider":"host","input_cost_per_token":0,"output_cost_per_token":0,"max_input_tokens":123},
                "bare-free": {"litellm_provider":"host","input_cost_per_token":0,"output_cost_per_token":0},
                "unnamed-free": {"input_cost_per_token":0,"output_cost_per_token":0}
            }
            """, 1);
        foreach (string name in new[] { "host/free-1.5", "host/free-1-5" })
        {
            var (model, rate) = table.ResolveAt(name, [(name, MatchKind.Fuzzy)], null)!.Value;
            Assert.Equal(name, model);
            Assert.Equal((0.0, 0.0), (rate.Input, rate.Output));
            Assert.Equal(123UL, table.ContextLimit(name));
        }
        foreach (string name in new[] { "bare-free", "unnamed-free", "free-1.5", "nest/host/free-1.5", "host/free-1.5-extra" })
        {
            Assert.Null(table.Find(name));
            Assert.Null(table.ContextLimit(name));
        }
    }

    [Fact]
    public void LiveDirectProviderRowAnswersTheUnqualifiedModelId()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        pricing.RefreshLiteLlm(load => Assert.True(load("""
            {
                "xai/grok-code-fast-1": {"litellm_provider":"xai","input_cost_per_token":1e-6,"output_cost_per_token":2e-6}
            }
            """)));
        string model = "grok-code-fast-1";
        var found = pricing.Explain(model, [(model, MatchKind.Exact)])!.Value;
        Assert.Equal((HitKind.AuthoritativeIdentity, "xai/grok-code-fast-1"), (found.Step, found.RowKey));
        PricingRate rate = F(pricing, model);
        Assert.Equal((1e-6, 2e-6), (rate.Input, rate.Output));
    }

    [Fact]
    public void FreeVendorRowBehindAPathYieldsToTheIdsOwnListing()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        string model = "novita/glm-4.7-flash";
        (string, MatchKind)[] candidates = [("openrouter/novita/glm-4.7-flash", MatchKind.Exact), (model, MatchKind.Fuzzy)];
        var found = pricing.Explain(model, candidates)!.Value;
        Assert.Equal((HitKind.ModelsDevIdentity, model), (found.Step, found.RowKey));
        var (_, rates) = pricing.ResolveAt(model, candidates, null)!.Value;
        Assert.True(Math.Abs(rates.Input - 0.0707e-6) < 1e-15);
        Assert.True(Math.Abs(rates.Output - 0.404e-6) < 1e-15);

        foreach ((string name, double input, double output, HitKind step, string row) in new[]
        {
            ("novita/glm-4.7-flash", 0.0707e-6, 0.404e-6, HitKind.ModelsDevIdentity, "novita/glm-4.7-flash"),
            ("z-ai/glm-4.7-flash", 0.13225e-6, 0.529e-6, HitKind.ModelsDevIdentity, "z-ai/glm-4.7-flash"),
            ("@cf/zai-org/glm-4.7-flash", 0.0605e-6, 0.4e-6, HitKind.ModelsDevIdentity, "@cf/zai-org/glm-4.7-flash"),
            ("openrouter/z-ai/glm-4.7-flash", 0.13225e-6, 0.529e-6, HitKind.ModelsDevIdentity, "z-ai/glm-4.7-flash"),
            ("kyma/glm-4.7-flash", 0.08e-6, 0.478e-6, HitKind.ModelsDevIdentity, "glm-4.7-flash"),
            ("glm-4.7-flash", 0.0, 0.0, HitKind.AuthoritativeIdentity, "zai/glm-4.7-flash"),
            ("zai/glm-4.7-flash", 0.0, 0.0, HitKind.AuthoritativeIdentity, "zai/glm-4.7-flash"),
        })
        {
            foreach (MatchKind kind in new[] { MatchKind.Exact, MatchKind.Fuzzy })
            {
                (string, MatchKind)[] single = [(name, kind)];
                var (_, rate) = pricing.ResolveAt(name, single, null)!.Value;
                var explained = pricing.Explain(name, single)!.Value;
                Assert.Equal((step, row), (explained.Step, explained.RowKey));
                Assert.True(Math.Abs(rate.Input - input) < 1e-15, name + " " + kind + ": " + rate.Input);
                Assert.True(Math.Abs(rate.Output - output) < 1e-15, name + " " + kind + ": " + rate.Output);
            }
        }
    }

    [Fact]
    public void VendorPathSuffixAndSameIdentityOutrankFuzzyMatches()
    {
        PricingMap primary = Json("""{"sample": {"litellm_provider":"openai","input_cost_per_token": 1, "output_cost_per_token": 2}}""");
        PricingMap embedded = ModelsDev("""
            {
                "vendor-sample": { "cost": { "input": 3000000, "output": 4000000 } },
                "vendor/sample": { "cost": { "input": 3000000, "output": 4000000 } },
                "sample-tier": { "cost": { "input": 5000000, "output": 6000000 }, "exactOnly": true },
                "unrelated-9": { "cost": { "input": 7000000, "output": 8000000 } }
            }
            """);
        PricingMap pricing = Layered(primary, embedded);
        Assert.Equal(1.0, F(pricing, "vendor/sample").Input);
        Assert.Equal(3.0, F(pricing, "vendor-sample").Input);
        Assert.Equal(1.0, pricing.ResolveAt(null, [("vendor/sample", MatchKind.Exact)], null)!.Value.Rates.Input);
        Assert.Equal(5.0, F(pricing, "sample-tier").Input);
        Assert.Equal(7.0, F(pricing, "unrelated-9").Input);
    }

    [Fact]
    public void OrderedCandidatesKeepFreePricesAndPerCandidateMatchKinds()
    {
        PricingMap pricing = Json("""
            {
                "free": {"litellm_provider":"openai","input_cost_per_token": 0, "output_cost_per_token": 0},
                "paid": {"input_cost_per_token": 1, "output_cost_per_token": 2},
                "provider/paid-version": {"input_cost_per_token": 9, "output_cost_per_token": 10}
            }
            """);
        var (matched, free) = pricing.ResolveAt(null, [("free", MatchKind.Fuzzy), ("paid", MatchKind.Fuzzy)], null)!.Value;
        Assert.Equal("free", matched);
        Assert.Equal(0.0, free.Input);
        var (matchedPaid, paid) = pricing.ResolveAt(null, [("provider/paid", MatchKind.Exact), ("paid", MatchKind.Fuzzy)], null)!.Value;
        Assert.Equal("paid", matchedPaid);
        Assert.Equal(1.0, paid.Input);
        var (matchedPrice, price) = pricing.ResolveAt(null, [("provider/paid", MatchKind.Fuzzy), ("paid", MatchKind.Fuzzy)], null)!.Value;
        Assert.Equal("paid", matchedPrice);
        Assert.Equal(1.0, price.Input);
    }

    [Fact]
    public void RespelledAdapterIdsUseTheirOwnListRates()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, double input, double output) in new[]
        {
            ("gpt-5-1", 1.25, 10.0), ("gpt-5-1-codex", 1.25, 10.0), ("gpt-5-2", 1.75, 14.0), ("gpt-5-4", 2.5, 15.0),
            ("gpt-5-5", 5.0, 30.0), ("gpt-5-6", 4.0, 20.0), ("gpt-4-1", 2.0, 8.0), ("gemini-2-5-flash", 0.3, 2.5),
            ("gemini-3-5-flash", 1.5, 9.0), ("glm-4-7", 0.6, 2.2), ("deepseek/deepseek.v4.flash", 0.3, 1.2),
            ("deepseek/deepseek.v4.pro", 1.32, 3.96),
        })
        {
            PricingRate rates = pricing.ResolveAt(null, [(model, MatchKind.Fuzzy)], null)!.Value.Rates;
            PricingRate direct = F(pricing, model);
            Assert.Equal((direct.Input, direct.Output), (rates.Input, rates.Output));
            Assert.True(Math.Abs(rates.Input * 1e6 - input) < 1e-9, model);
            Assert.True(Math.Abs(rates.Output * 1e6 - output) < 1e-9, model);
        }
    }

    [Fact]
    public void ExactCandidateKindsKeepTheSameModelAndRespelledOverrides()
    {
        // The user-override half of the Rust test (with_user_overrides on claude-sonnet-4-5) is out of scope.
        PricingMap pricing = PricingMap.LoadEmbedded();
        pricing = pricing.WithUserOverrides();
        pricing.LoadJson("""{"gpt-5-5":{"input_cost_per_token":0.000005,"output_cost_per_token":0.00003}}""");
        foreach (MatchKind kind in new[] { MatchKind.Exact, MatchKind.StrictExact })
        {
            PricingRate price = pricing.ResolveAt(null, [("gpt-5-5", kind)], null)!.Value.Rates;
            Assert.Equal(5e-6, price.Input);
            Assert.Equal(30e-6, price.Output);
        }
        PricingMap primary = Json("""{"sample-pro":{"input_cost_per_token":9,"output_cost_per_token":18}}""");
        PricingMap embedded = ModelsDev("""{"sample":{"cost":{"input":1000000,"output":2000000}}}""");
        PricingMap layered = Layered(primary, embedded);
        PricingRate sample = layered.ResolveAt(null, [("sample", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal(1.0, sample.Input);
        Assert.Equal(2.0, sample.Output);
    }

    [Fact]
    public void StrictCandidatesUseAuthoritativeIdentitiesWithoutPathSuffixes()
    {
        PricingMap primary = Json("""{"sample":{"litellm_provider":"openai","input_cost_per_token":1,"output_cost_per_token":2},"grok-4-1-x":{"input_cost_per_token":3,"output_cost_per_token":4}}""");
        PricingMap embedded = ModelsDev("""{"vendor/sample":{"cost":{"input":3000000,"output":4000000}}}""");
        PricingMap pricing = Layered(primary, embedded);
        Assert.Equal(1.0, pricing.ResolveAt(null, [("vendor/sample", MatchKind.Exact)], null)!.Value.Rates.Input);
        Assert.Null(pricing.ResolveAt(null, [("vendor/sample", MatchKind.StrictExact)], null));
        Assert.Equal(3.0, pricing.ResolveAt(null, [("grok-4.1-x", MatchKind.StrictExact)], null)!.Value.Rates.Input);
        Assert.Equal(3.0, pricing.ResolveAt(null, [("grok-4.1-x", MatchKind.Exact)], null)!.Value.Rates.Input);
    }

    [Fact]
    public void ResolverTableVendorFreeRowsOnlyAnswerTheirIdentityOrSegment()
    {
        PricingMap map = Json("""
            {
                "plan-2.5": {"litellm_provider":"zai","input_cost_per_token": 1,"output_cost_per_token":2},
                "zai/plan-2.5-flash": {"litellm_provider":"zai","input_cost_per_token": 0,"output_cost_per_token":0},
                "host/plan-2.5-flash": {"litellm_provider":"reseller","input_cost_per_token": 0,"output_cost_per_token":0}
            }
            """);
        foreach ((string name, double input, double output) in new[] { ("plan-2.5-flash", 0.0, 0.0), ("zai/plan-2-5-flash", 0.0, 0.0) })
        {
            PricingRate rates = F(map, name);
            Assert.Equal((input, output), (rates.Input, rates.Output));
        }
        Assert.Null(map.Find("openrouter/plan-2-5-flash"));
        PricingRate unknown = F(map, "foreign/plan-2-5-flash");
        Assert.Equal((0.0, 0.0, false), (unknown.Input, unknown.Output, unknown.Estimated));
        Assert.Null(map.Find("plan-2.5-flash-20260101"));
        PricingRate hosted = map.ResolveAt(null, [("host/plan-2.5-flash", MatchKind.StrictExact)], null)!.Value.Rates;
        Assert.Equal((0.0, 0.0), (hosted.Input, hosted.Output));
    }

    [Fact]
    public void ResolverTableSegmentMatches()
    {
        PricingMap map = PricingMap.LoadEmbedded();
        foreach ((string model, double input, double output) in new[]
        {
            ("deepseek-v4p1-flash", 0.3e-6, 1.2e-6),
            ("glm-5p3", 1.4e-6, 4.4e-6),
        })
        {
            PricingRate entry = F(map, model);
            Assert.True(Math.Abs(entry.Input - input) < 1e-12, model);
            Assert.True(Math.Abs(entry.Output - output) < 1e-12, model);
        }
    }

    [Fact]
    public void ResolverRow23BareIdReachesTheDirectVendorRow()
    {
        var found = PricingMap.LoadEmbedded().Explain(null, [("deepseek-v3.2", MatchKind.StrictExact)])!.Value;
        Assert.Equal(HitKind.AuthoritativeIdentity, found.Step);
        Assert.Equal("deepseek/deepseek-v3.2", found.RowKey);
    }

    [Fact]
    public void ConflictingDirectVendorRatesDoNotAnswerByVendorId()
    {
        PricingMap pricing = Json("""
            {
                "openai/twin-1": {"litellm_provider":"openai","input_cost_per_token":1,"output_cost_per_token":1},
                "anthropic/twin-1": {"litellm_provider":"anthropic","input_cost_per_token":2,"output_cost_per_token":2}
            }
            """, 2);
        Assert.Null(pricing.ResolveAt(null, [("twin-1", MatchKind.Exact)], null));
        Assert.Equal(1.0, F(pricing, "openai/twin-1").Input);
        Assert.Equal(2.0, F(pricing, "anthropic/twin-1").Input);
    }

    [Fact]
    public void ResolverTable()
    {
        // R1_45_reported_override and R9_48_override_inherits_same_model need user overrides (out of scope).
        PricingMap pricing = Json("""
            {
                "fixture-2.5": {"input_cost_per_token":2,"output_cost_per_token":3},
                "zai/desk-model-2.5": {"litellm_provider":"zai","input_cost_per_token":3,"output_cost_per_token":4},
                "catalogue/same-longer": {"input_cost_per_token":4,"output_cost_per_token":5},
                "standard/tiny-model-3": {"input_cost_per_token":5,"output_cost_per_token":6},
                "other/catalogue/tiny-model-3-preview": {"input_cost_per_token":6,"output_cost_per_token":7},
                "zai/free-niche-model": {"litellm_provider":"zai","input_cost_per_token":0,"output_cost_per_token":0},
                "deepseek/deepseek-v4-flash": {"litellm_provider":"deepseek","input_cost_per_token":1,"output_cost_per_token":2},
                "gpt-cache-fixture": {"input_cost_per_token":8,"output_cost_per_token":9},
                "override-base": {"litellm_provider":"zai","input_cost_per_token":9,"output_cost_per_token":10},
                "zai/override-base": {"litellm_provider":"zai","input_cost_per_token":10,"output_cost_per_token":11},
                "embedding-only": {"input_cost_per_token":11,"output_cost_per_token":0},
                "provider/embedding-with-output": {"input_cost_per_token":12,"output_cost_per_token":13}
            }
            """);
        PricingMap modelsDev = ModelsDev("""{"provider/same":{"cost":{"input":7,"output":8}}}""");
        PricingMap layered = Layered(pricing, modelsDev);
        MatchKind fuzzy = MatchKind.Fuzzy;
        MatchKind strict = MatchKind.StrictExact;
        var cases = new (string Case, string Label, (string, MatchKind)[] Candidates, HitKind Step, double Input, double Output)[]
        {
            ("R2_10_separator_identity", "fixture-2-5", [("fixture-2-5", fuzzy)], HitKind.AuthoritativeIdentity, 2.0, 3.0),
            ("R3_authoritative_path_suffix", "reseller/zai/desk-model-2-5", [("reseller/zai/desk-model-2-5", fuzzy)], HitKind.AuthoritativeSuffix, 3.0, 4.0),
            ("R4_73_later_identity_beats_fuzzy", "same", [("same", fuzzy), ("provider/same", fuzzy)], HitKind.ModelsDevIdentity, 7e-6, 8e-6),
            ("R5_71_fuzzy_segment", "tiny-model-3", [("tiny-model-3", fuzzy)], HitKind.AuthoritativeFuzzy, 5.0, 6.0),
            ("R7_34_vendor_schedule", "deepseek-v4-flash", [("deepseek-v4-flash", fuzzy)], HitKind.AuthoritativeIdentity, 0.15e-6, 0.6e-6),
            ("R8_9_vendor_cache_default", "gpt-cache-fixture", [("gpt-cache-fixture", fuzzy)], HitKind.AuthoritativeIdentity, 8.0, 9.0),
            ("R10_94_zero_output_keeps_selected_row", "embedding-only", [("embedding-only", strict), ("provider/embedding-with-output", fuzzy)], HitKind.AuthoritativeIdentity, 11.0, 0.0),
        };
        Assert.Null(layered.ResolveAt("openrouter/free-niche-model", [("openrouter/free-niche-model", fuzzy)], null));
        long instant = Timestamp("2026-11-17T10:00:00Z");
        foreach (var (name, label, candidates, step, input, output) in cases)
        {
            PricingRate rates = layered.ResolveAt(label, candidates, instant)!.Value.Rates;
            Assert.True(Math.Abs(rates.Input - input) < 1e-12, name + ": " + rates.Input);
            Assert.True(Math.Abs(rates.Output - output) < 1e-12, name + ": " + rates.Output);
            Assert.Equal(step, layered.Explain(label, candidates)!.Value.Step);
        }
        Assert.Equal(8.0, F(layered, "gpt-cache-fixture").CacheCreationRate());
    }

    [Fact]
    public void ResolverTable14QualifiedGoogleFlashUsesGooglesOwnRow()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        string model = "google/gemini-2.5-flash";
        PricingRate entry = F(pricing, model);
        Assert.Equal((0.0000003, 0.0000025), (entry.Input, entry.Output));
        var resolved = pricing.Explain(model, [(model, MatchKind.Fuzzy)])!.Value;
        Assert.Equal((HitKind.AuthoritativeIdentity, "gemini/gemini-2.5-flash"), (resolved.Step, resolved.RowKey));
    }

    [Fact]
    public void ARouterPathReachesTheModelsDevRowOfTheVendorIdBehindIt()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, string row) in new[]
        {
            ("openrouter/anthropic/claude-opus-4.8-fast", "anthropic/claude-opus-4.8-fast"),
            ("openrouter/openai/gpt-6.2-sol-fast", "openai/gpt-6.2-sol-fast"),
            ("openrouter/deepseek/deepseek-v4-flash-0731", "deepseek/deepseek-v4-flash-0731"),
            ("openrouter/deepseek/deepseek-v4-pro-0813", "deepseek/deepseek-v4-pro-0813"),
        })
        {
            var found = pricing.Explain(model, [(model, MatchKind.Fuzzy)])!.Value;
            Assert.Equal((HitKind.ModelsDevIdentity, row), (found.Step, found.RowKey));
            Assert.Equal(pricing.Find(row), pricing.Find(model));
        }
    }

    [Fact]
    public void AVendorsFreeRowThroughAPaidHostBillsAMarkedEstimateOfThePaidListing()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string label, (string, MatchKind)[] candidates, double input, double output, bool estimated) in new[]
        {
            ("kyma/glm-4.7-flash", new[] { ("kyma/glm-4.7-flash", MatchKind.Fuzzy) }, 0.08, 0.478, true),
            ("glm-4.7-flash", new[] { ("glm-4.7-flash", MatchKind.Fuzzy), ("openrouter/glm-4.7-flash", MatchKind.Exact) }, 0.08, 0.478, true),
            ("glm-4.7-flash", new[] { ("glm-4.7-flash", MatchKind.Fuzzy) }, 0.0, 0.0, false),
            ("glm-4.5-flash", new[] { ("glm-4.5-flash", MatchKind.Fuzzy), ("zai_coding_plan/glm-4.5-flash", MatchKind.Exact) }, 0.0, 0.0, false),
            ("glm-4-7-flash", new[] { ("glm-4-7-flash", MatchKind.Fuzzy), ("openrouter/zai/glm-4-7-flash", MatchKind.Fuzzy) }, 0.0, 0.0, false),
        })
        {
            PricingRate rates = pricing.ResolveAt(label, candidates, null)!.Value.Rates;
            Assert.True(Math.Abs(rates.Input * 1e6 - input) < 1e-9 && Math.Abs(rates.Output * 1e6 - output) < 1e-9, label);
            Assert.Equal(estimated, rates.Estimated);
        }
    }

    [Fact]
    public void AVendorsFreeRowThroughAPaidHostReportsMissingPricingWithoutAPaidListing()
    {
        PricingMap pricing = Json("""{"zai/glm-unlisted-flash": {"litellm_provider": "zai", "input_cost_per_token": 0, "output_cost_per_token": 0}}""");
        Assert.Null(pricing.ResolveAt("kyma/glm-unlisted-flash", [("kyma/glm-unlisted-flash", MatchKind.Fuzzy)], null));
        PricingRate own = pricing.ResolveAt("glm-unlisted-flash", [("glm-unlisted-flash", MatchKind.Fuzzy)], null)!.Value.Rates;
        Assert.Equal((0.0, 0.0, false), (own.Input, own.Output, own.Estimated));
    }

    [Fact]
    public void AVendorsFreeRowStaysFreeWithoutAKnownPaidHost()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string label, (string, MatchKind)[] candidates) in new[]
        {
            ("[pi] zai/glm-4.7-flash", new[] { ("[pi] zai/glm-4.7-flash", MatchKind.StrictExact), ("zai/glm-4.7-flash", MatchKind.Fuzzy) }),
            ("[openclaw] zai/glm-4.7-flash", new[] { ("[openclaw] zai/glm-4.7-flash", MatchKind.StrictExact), ("zai/glm-4.7-flash", MatchKind.Fuzzy) }),
            ("glm-4.7-flash", new[] { ("glm-4.7-flash", MatchKind.Fuzzy), ("ollama/glm-4.7-flash", MatchKind.Exact) }),
            ("glm-4.7-flash", new[] { ("glm-4.7-flash", MatchKind.Fuzzy), ("lmstudio/glm-4.7-flash", MatchKind.Exact) }),
            ("vllm/glm-4.7-flash", new[] { ("vllm/glm-4.7-flash", MatchKind.Fuzzy) }),
        })
        {
            PricingRate rates = pricing.ResolveAt(label, candidates, null)!.Value.Rates;
            Assert.Equal((0.0, 0.0, false), (rates.Input, rates.Output, rates.Estimated));
        }
        PricingRate labeled = pricing.ResolveAt("[pi] kyma/glm-4.7-flash",
            [("[pi] kyma/glm-4.7-flash", MatchKind.StrictExact), ("kyma/glm-4.7-flash", MatchKind.Fuzzy)], null)!.Value.Rates;
        Assert.True(labeled.Estimated && labeled.Input > 0.0);
    }

    [Fact]
    public void ANamedHostsOwnFreeRowAnswersBeforeThePaidEstimate()
    {
        PricingMap pricing = Json("""
            {
                "zai/plan-2.5-flash": {"litellm_provider": "zai", "input_cost_per_token": 0, "output_cost_per_token": 0},
                "openrouter/plan-2.5-flash": {"litellm_provider": "openrouter", "input_cost_per_token": 0, "output_cost_per_token": 0},
                "novita/plan-2.5-flash": {"litellm_provider": "novita", "input_cost_per_token": 0.000001, "output_cost_per_token": 0.000002}
            }
            """);
        PricingRate own = pricing.ResolveAt("plan-2.5-flash", [("plan-2.5-flash", MatchKind.Fuzzy), ("openrouter/plan-2.5-flash", MatchKind.Exact)], null)!.Value.Rates;
        Assert.Equal((0.0, 0.0, false), (own.Input, own.Output, own.Estimated));
    }
}
