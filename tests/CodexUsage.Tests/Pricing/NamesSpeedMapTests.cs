using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Phase-3 ports of pricing/tests/names.rs and pricing/tests/speed.rs (the parts that need the full PricingMap).
public class NamesSpeedMapTests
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

    // ---- names.rs ----

    [Fact]
    public void BuiltinAliasAppliesToASeparatorRespellingFull()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string canonical, string respelling) in new[]
        {
            ("gpt-5.3-spark", "gpt-5-3-spark"), ("gpt-5.6", "gpt-5-6"), ("gpt-reserve", "gpt@reserve"),
        })
        {
            PricingRate expected = F(pricing, canonical);
            PricingRate actual = F(pricing, respelling);
            Assert.Equal((expected.Input, expected.Output), (actual.Input, actual.Output));
            Assert.Equal(pricing.ContextLimit(canonical), pricing.ContextLimit(respelling));
        }
        PricingRate spark = F(pricing, "gpt-5-3-spark");
        Assert.Equal((1.75e-6, 14e-6), (spark.Input, spark.Output));
        Assert.Equal(128_000UL, pricing.ContextLimit("gpt-5-3-spark"));
    }

    [Fact]
    public void PricingLookupResolvesModelAliases()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-gpt-55", "gpt-5.5"));
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(F(pricing, "gpt-5.5").Input, F(pricing, "private-gpt-55").Input);
        Assert.Equal(1_050_000UL, pricing.ContextLimit("private-gpt-55"));
    }

    [Fact]
    public void PricingLookupPrefersKnownOriginalModelBeforeAlias()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("claude-opus-4-8", "mythos-5"));
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate original = pricing.FindEntry("claude-opus-4-8", MatchKind.Fuzzy)!.Value;
        PricingRate resolved = F(pricing, "claude-opus-4-8");
        Assert.Equal(original.Input, resolved.Input);
        Assert.Equal(pricing.ContextLimitEntry("claude-opus-4-8", MatchKind.Fuzzy), pricing.ContextLimit("claude-opus-4-8"));
    }

    [Fact]
    public void PricingLookupPrefersAnExactAliasTargetOverAFuzzyOriginalMatch()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("claude-opus-5-turbo", "sentinel-exact-target"));
        PricingMap pricing = Json("""
            {
                "claude-opus-5": {"input_cost_per_token": 0.000001, "output_cost_per_token": 0.000002, "max_input_tokens": 123456},
                "sentinel-exact-target": {"input_cost_per_token": 0.000009, "output_cost_per_token": 0.000017, "max_input_tokens": 765432}
            }
            """, 2);
        PricingMap online = Online(pricing);
        int liveLookups = 0;
        Func<PricingMap?> live = () =>
        {
            liveLookups++;
            return null;
        };
        PricingRate resolved = online.FindWithLive("claude-opus-5-turbo", live)!.Value;
        Assert.Equal(9e-6, resolved.Input);
        Assert.Equal(17e-6, resolved.Output);
        Assert.Equal(765_432UL, online.ContextLimitWithLive("claude-opus-5-turbo", live));
        Assert.Equal(0, liveLookups);
    }

    [Fact]
    public void PricingLookupPreservesALiveExactOnlyBuiltinAliasTarget()
    {
        PricingMap pricing = Json("""{"gpt-5.6": {"input_cost_per_token": 0.000001, "output_cost_per_token": 0.000002, "max_input_tokens": 123456}}""", 1);
        var modelsDev = new PricingMap();
        Assert.Equal(1, modelsDev.LoadJson("""{"gpt-5.6-luna": {"input_cost_per_token": 0.000009, "output_cost_per_token": 0.000017, "max_input_tokens": 765432}}"""));
        modelsDev.MarkTestExactOnly("gpt-5.6-luna");
        PricingMap online = Online(pricing);
        PricingRate resolved = online.FindWithLive("gpt-reserve", () => modelsDev)!.Value;
        Assert.Equal(9e-6, resolved.Input);
        Assert.Equal(17e-6, resolved.Output);
        Assert.Equal(765_432UL, online.ContextLimitWithLive("gpt-reserve", () => modelsDev));
    }

    [Fact(Skip = "Needs user pricing overrides (names.rs:190 an_alias_to_a_google_spelling_reaches_the_gemini_row_when_resolving_and_as_an_override_base); the alias-resolution half is covered by AnAliasToAGoogleSpellingReachesTheGeminiRow.")]
    public void AnAliasToAGoogleSpellingReachesTheGeminiRowWhenResolvingAndAsAnOverrideBase() { }

    [Fact]
    public void AnAliasToAGoogleSpellingReachesTheGeminiRow()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-model", "google/gemini-4-argon"));
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRate resolved = pricing.FindAt("private-model", Timestamp("2026-12-02T00:00:00Z"))!.Value;
        Assert.Equal((4.0, 20.0), (resolved.Input * 1e6, resolved.Output * 1e6));
    }

    [Fact]
    public void AConfiguredAliasPricesAModelThatHasItsOwnRate()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("alias-source-model", "alias-target-model"));
        PricingMap pricing = Json("""
            {
                "alias-source-model": {"input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "openai/alias-source-model": {"litellm_provider": "openai", "input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "alias-target-model": {"input_cost_per_token": 7e-6, "output_cost_per_token": 9e-6}
            }
            """, 3);
        PricingRate found = F(pricing, "alias-source-model");
        Assert.Equal((7e-6, 9e-6), (found.Input, found.Output));
        foreach (string reported in new[] { "alias-source-model", "[pi] alias-source-model" })
        {
            var (_, provider) = pricing.ResolveAt(reported,
                [("openai/alias-source-model", MatchKind.StrictExact), ("alias-source-model", MatchKind.Fuzzy)], null)!.Value;
            Assert.Equal((7e-6, 9e-6), (provider.Input, provider.Output));
        }
    }

    [Fact]
    public void AnAliasTargetWithoutAnIdentityPriceFallsBackToTheLoggedId()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("alias-logged-model", "claude-alias-family-9-thinking"));
        PricingMap pricing = Json("""
            {
                "alias-logged-model": {"input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "claude-alias-family-9": {"input_cost_per_token": 7e-6, "output_cost_per_token": 9e-6}
            }
            """, 2);
        Assert.Equal(7e-6, pricing.FindEntry("claude-alias-family-9-thinking", MatchKind.Fuzzy)?.Input);
        PricingRate found = F(pricing, "alias-logged-model");
        Assert.Equal((1e-6, 2e-6), (found.Input, found.Output));
    }

    [Fact]
    public void AnUnpricedAliasTargetIsNotPricedThroughItsOwnAlias()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("chain-own-first", "chain-own-second"), ("chain-own-second", "chain-own-third"));
        PricingMap pricing = Json("""
            {
                "chain-own-first": {"input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6},
                "chain-own-third": {"input_cost_per_token": 7e-6, "output_cost_per_token": 9e-6}
            }
            """, 2);
        PricingRate found = F(pricing, "chain-own-first");
        Assert.Equal((1e-6, 2e-6), (found.Input, found.Output));
        Assert.Equal("chain-own-first", pricing.PricingIdentity("chain-own-first").Name);
    }

    [Fact]
    public void AnAliasTargetPricedOnlyByModelsDevBeatsTheLoggedId()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("md-alias-logged", "md-alias-target"));
        PricingMap primary = Json("""{"md-alias-logged": {"input_cost_per_token": 1e-6, "output_cost_per_token": 2e-6}}""");
        var modelsDev = new PricingMap();
        modelsDev.LoadModelsDevJsonMissing("""{"md-alias-target": {"cost": {"input": 7, "output": 9}}}""");
        PricingMap pricing = Online(primary);
        PricingRate found = pricing.FindWithLive("md-alias-logged", () => modelsDev)!.Value;
        Assert.Equal((7e-6, 9e-6), (found.Input, found.Output));
    }

    [Fact]
    public void AModelsDevRowAndAnAuthoritativeRowAtTheSameIndexAreDifferentRows()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("index-logged", "index-target"), ("index-target", "index-next"));
        PricingMap primary = Json("""{"index-next": {"input_cost_per_token": 3e-6, "output_cost_per_token": 3e-6}}""");
        var modelsDev = new PricingMap();
        modelsDev.LoadModelsDevJsonMissing("""{"index-target": {"cost": {"input": 7, "output": 9}}}""");
        PricingMap pricing = Layered(primary, modelsDev);
        PricedIdentity identity = pricing.PricingIdentity("index-logged");
        PricingRate charged = identity.Handle!.Value.WithRatesAt(null);
        Assert.Equal((7e-6, 9e-6), (charged.Input, charged.Output));
        PricingRate target = F(pricing, "index-target");
        Assert.Equal((3e-6, 3e-6), (target.Input, target.Output));
        Assert.Equal("index-logged", identity.Name);
    }

    [Fact]
    public void PricingIdentityNamesTheAliasTargetWhenItResolvesToTheSameRow()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("gpt-reserve-2", "gpt-5.6-luna"));
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricedIdentity identity = pricing.PricingIdentity("gpt-reserve-2");
        Assert.Equal("gpt-5.6-luna", identity.Name);
        Assert.True(identity.Handle.HasValue);
        Assert.False(identity.Handle!.Value.IsEstimate());
        Assert.Equal("gpt-5.5", pricing.PricingIdentity("gpt-5.5").Name);
        Assert.Null(pricing.PricingIdentity("definitely-not-a-model").Handle);
    }

    // ---- speed.rs ----

    [Fact]
    public void EmbeddedPricingIncludesCodexPriorityMultiplier()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(2.0, F(pricing, "gpt-5.6-sol").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.6-terra").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.6-luna").FastMultiplier);
        Assert.Equal(2.5, F(pricing, "gpt-5.5").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.4").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.3-codex").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-6-astra").FastMultiplier);
        Assert.Equal(0.5, F(pricing, "gpt-6-astra").FlexMultiplier);
    }

    [Fact]
    public void EmbeddedPricingIncludesAllOpenAiFlexModels()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach (string model in new[]
        {
            "gpt-6-astra", "gpt-6.1-sol", "gpt-6.1-terra", "gpt-6-luna", "gpt-6-sol", "gpt-5.6-sol", "gpt-5.6-terra",
            "gpt-5.6-luna", "gpt-5.5", "gpt-5.5-pro", "gpt-5.4", "gpt-5.4-mini", "gpt-5.4-nano", "gpt-5.4-pro", "gpt-5.2",
            "gpt-5.1", "gpt-5", "gpt-5-mini", "gpt-5-nano", "o3", "o4-mini",
        })
        {
            Assert.Equal(0.5, F(pricing, model).FlexMultiplier);
        }
    }

    [Fact]
    public void DatedOpenAiModelsInheritPublishedFastMultipliers()
    {
        var pricing = new PricingMap();
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6-astra-2026-09-24", 2.0), ("gpt-6.1-terra", 2.0), ("gpt-5.4-2026-03-05", 2.0), ("openai/gpt-5.6-sol-20261001", 2.0),
            ("gpt-5.6-terra-2026-10-01", 2.0), ("gpt-5.6-luna-2026-10-01", 2.0), ("global.openai.gpt-5.5-2026-04-23", 2.5),
            ("gpt-5.2-codex-2026-01-14", 1.0), ("gpt-5.4-unsupported", 1.0),
        })
        {
            Assert.Equal(1, pricing.LoadJson("{\"" + model + "\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}"));
            Assert.Equal(expected, pricing.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates.FastMultiplier);
        }
    }

    [Fact]
    public void ResolvesUltrafastMultiplierWithTheStandardPricingEntry()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6.1-sol", 6.0), ("gpt-6-1-sol", 6.0), ("openai/gpt-6-1-sol", 6.0), ("openai@gpt-6-1-sol", 6.0),
            ("gpt-6-1-sol-2026-09-24", 6.0), ("gpt-6-astra", 6.0), ("gpt-6-1-terra", 1.0), ("gpt-6-sol", 1.0),
        })
        {
            Assert.Equal(expected, F(pricing, model).UltrafastMultiplier);
        }
    }

    [Fact]
    public void ResolvesUltrafastMultiplierThroughModelAliases()
    {
        using var aliases = ModelAliases.SetModelAliasesForTests(("private-sol", "gpt-6.1-sol"), ("gpt-6.1-terra", "gpt-6.1-sol"));
        PricingMap pricing = Json("""
            {
                "gpt-6.1-sol": {"input_cost_per_token": 0.000002, "output_cost_per_token": 0.00001},
                "gpt-6.1-terra": {"input_cost_per_token": 0.000001, "output_cost_per_token": 0.000005}
            }
            """, 2);
        PricingRate privateSol = F(pricing, "private-sol");
        Assert.Equal(6.0, privateSol.UltrafastMultiplier);
        Assert.Equal(2e-6, privateSol.Input);
        PricingRate terra = F(pricing, "gpt-6.1-terra");
        Assert.Equal(6.0, terra.UltrafastMultiplier);
        Assert.Equal(2e-6, terra.Input);
    }

    [Fact]
    public void FillsFlexMultiplierOnlyForSupportedOpenAiModelNames()
    {
        var pricing = new PricingMap();
        foreach ((string model, double expected) in new[]
        {
            ("gpt-6-astra-2026-09-24", 0.5), ("gpt-6.1-sol-20260924", 0.5), ("gpt-6.1-terra", 0.5), ("openai/gpt-5.5", 0.5),
            ("openrouter/openai/gpt-5.4-2026-03-05", 0.5), ("azure/gpt-5.2", 0.5), ("openai/gpt-5-mini-2025-08-07", 0.5),
            ("o3-2025-04-16", 0.5), ("openai/o4-mini-2025-04-16", 0.5), ("gpt-5.6", 0.5), ("openai/gpt-reserve", 0.5),
            ("gpt-4.1", 1.0), ("gpt-5-pro", 1.0), ("gpt-5.2-pro", 1.0), ("gpt-5.1-codex", 1.0), ("gpt-5.2-codex", 1.0),
            ("gpt-5.3-codex", 1.0), ("gpt-5.4-mini-extra", 1.0), ("gpt-6-astra-unsupported", 1.0), ("o3-mini", 1.0),
            ("o3-pro", 1.0), ("openai/o4-mini-deep-research", 1.0), ("gpt-unknown", 1.0),
        })
        {
            Assert.Equal(1, pricing.LoadJson("{\"" + model + "\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}"));
            Assert.Equal(expected, pricing.ResolveAt(null, [(model, MatchKind.Exact)], null)!.Value.Rates.FlexMultiplier);
        }
    }

    [Fact]
    public void EmbeddedPricingIncludesClaudeFastMultiplierForProviderModels()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        Assert.Equal(6.0, F(pricing, "anthropic.claude-opus-4-6-v1").FastMultiplier);
        Assert.Equal(6.0, F(pricing, "anthropic.claude-opus-4-7").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "anthropic.claude-opus-4-8").FastMultiplier);
    }

    [Fact]
    public void PreservesAFastModelNameWithoutAStandardSibling()
    {
        PricingRate entry = F(PricingMap.LoadEmbedded(), "qwen2.5-coder-7b-fast");
        Assert.Equal((0.00000003, 0.00000009), (entry.Input, entry.Output));
    }

    [Fact]
    public void FillsCodexFastMultiplierWhenLiteLlmPricingOmitsIt()
    {
        PricingMap pricing = Json("""
            {
                "gpt-5.5": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000030, "cache_read_input_token_cost": 0.0000005},
                "gpt-5.4": {"input_cost_per_token": 0.0000025, "output_cost_per_token": 0.000015, "cache_read_input_token_cost": 0.00000025},
                "gpt-5.3-codex": {"input_cost_per_token": 0.00000175, "output_cost_per_token": 0.000014, "cache_read_input_token_cost": 0.000000175},
                "gpt-5.2-codex": {"input_cost_per_token": 0.00000175, "output_cost_per_token": 0.000014, "cache_read_input_token_cost": 0.000000175},
                "gpt-6-astra": {"input_cost_per_token": 0.000010, "output_cost_per_token": 0.000050, "cache_read_input_token_cost": 0.000001}
            }
            """);
        Assert.Equal(2.5, F(pricing, "gpt-5.5").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.4").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-5.3-codex").FastMultiplier);
        Assert.Equal(1.0, F(pricing, "gpt-5.2-codex").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "gpt-6-astra").FastMultiplier);
        Assert.Equal(0.5, F(pricing, "gpt-6-astra").FlexMultiplier);
    }

    [Fact]
    public void FillsClaudeFastMultiplierWhenLiteLlmPricingOmitsIt()
    {
        PricingMap pricing = Json("""
            {
                "vertex_ai/claude-opus-4-7@default": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025},
                "openrouter/anthropic/claude-opus-4.7": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025},
                "claude-opus-4.7-20260416": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025},
                "claude-opus-4.8-20260528": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025},
                "claude-opus-4-70": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025},
                "vertex_ai/xclaude-opus-4-7@default": {"input_cost_per_token": 0.000005, "output_cost_per_token": 0.000025}
            }
            """);
        Assert.Equal(6.0, F(pricing, "vertex_ai/claude-opus-4-7@default").FastMultiplier);
        Assert.Equal(6.0, F(pricing, "openrouter/anthropic/claude-opus-4.7").FastMultiplier);
        Assert.Equal(6.0, F(pricing, "claude-opus-4.7-20260416").FastMultiplier);
        Assert.Equal(2.0, F(pricing, "claude-opus-4.8-20260528").FastMultiplier);
        Assert.Equal(1.0, F(pricing, "claude-opus-4-70").FastMultiplier);
        Assert.Equal(1.0, F(pricing, "vertex_ai/xclaude-opus-4-7@default").FastMultiplier);
    }
}
