using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of litellm_filter.rs: one entry of litellm-sources.json `embedded`
internal sealed class EmbeddedRule
{
    public string? Key { get; init; }
    public string? KeyPrefix { get; init; }
    public string? Provider { get; init; }
    public bool Unqualified { get; init; }

    // null = no usable `modes` array; entries that are not strings are represented by null.
    public List<string?>? Modes { get; init; }
}

// Port of embedded.rs: LiteLlmSources (litellm_sources)
internal sealed class LiteLlmSources
{
    public List<string> DirectProviders { get; init; } = [];
    public List<string> ZeroTokenRateUnpricedProviders { get; init; } = [];
    public List<string> PaidHostProviders { get; set; } = [];
    public List<EmbeddedRule> Embedded { get; init; } = [];
}

// Port of embedded.rs + build.rs: what the Rust build embeds, produced here at runtime from the same inputs.
// build.rs: `paidHostProviders` is computed from the unfiltered LiteLLM snapshot and the models.dev snapshot and
// injected into litellm-sources.json; the LiteLLM snapshot is then filtered with the `embedded` rules.
internal static class EmbeddedSources
{
    private static readonly Lazy<Snapshot> Data = new(BuildSnapshot, LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed record Snapshot(LiteLlmSources? Sources, string FilteredLiteLlmJson, string ModelsDevJson);

    // Port of embedded.rs: litellm_sources
    public static LiteLlmSources? LiteLlmSources() => Data.Value.Sources;

    // The filtered LiteLLM snapshot (Rust: ccusage_pricing_snapshots::LITELLM_PRICING).
    public static string FilteredLiteLlmJson() => Data.Value.FilteredLiteLlmJson;

    // The models.dev snapshot (Rust: ccusage_pricing_snapshots::MODELS_DEV_PRICING).
    public static string ModelsDevPricingJson() => Data.Value.ModelsDevJson;

    // Port of embedded.rs: models_dev_catalog_rules_json
    public static string ModelsDevCatalogRulesJson() => SpeedMultipliers.ReadResource("models-dev-catalog-rules.json");

    private static Snapshot BuildSnapshot()
    {
        LiteLlmSources? sources = Parse(SpeedMultipliers.ReadResource("litellm-sources.json"));
        string litellm = SpeedMultipliers.ReadResource("litellm-pricing.json");
        string modelsDev = SpeedMultipliers.ReadResource("models-dev-pricing.json");
        if (sources == null)
        {
            return new Snapshot(null, "{}", modelsDev);
        }
        sources.PaidHostProviders = LiteLlmFilter.PaidHostProviders(litellm, modelsDev)
            ?? throw new InvalidOperationException("list paid hosts");
        string filtered = LiteLlmFilter.FilterPricingJson(litellm, sources)
            ?? throw new InvalidOperationException("filter LiteLLM pricing JSON");
        return new Snapshot(sources, filtered, modelsDev);
    }

    internal static LiteLlmSources? Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            // serde: `directProviders` is required, the other lists default to empty.
            if (!root.TryGetProperty("directProviders", out JsonElement direct))
            {
                return null;
            }
            return new LiteLlmSources
            {
                DirectProviders = Strings(direct) ?? throw new JsonException(),
                ZeroTokenRateUnpricedProviders = root.TryGetProperty("zeroTokenRateUnpricedProviders", out JsonElement zero)
                    ? Strings(zero) ?? throw new JsonException() : [],
                PaidHostProviders = root.TryGetProperty("paidHostProviders", out JsonElement paid)
                    ? Strings(paid) ?? throw new JsonException() : [],
                Embedded = root.TryGetProperty("embedded", out JsonElement embedded) ? Rules(embedded) : [],
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<EmbeddedRule> Rules(JsonElement embedded)
    {
        var rules = new List<EmbeddedRule>();
        if (embedded.ValueKind != JsonValueKind.Array)
        {
            return rules;
        }
        foreach (JsonElement rule in embedded.EnumerateArray())
        {
            string? Field(string name) =>
                rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;
            List<string?>? modes = null;
            if (rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty("modes", out JsonElement modesElement)
                && modesElement.ValueKind == JsonValueKind.Array)
            {
                modes = modesElement.EnumerateArray()
                    .Select(mode => mode.ValueKind == JsonValueKind.String ? mode.GetString() : null)
                    .ToList();
            }
            rules.Add(new EmbeddedRule
            {
                Key = Field("key"),
                KeyPrefix = Field("keyPrefix"),
                Provider = Field("provider"),
                Unqualified = rule.ValueKind == JsonValueKind.Object
                    && rule.TryGetProperty("unqualified", out JsonElement unq) && unq.ValueKind == JsonValueKind.True,
                Modes = modes,
            });
        }
        return rules;
    }

    private static List<string>? Strings(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return null;
        }
        var list = new List<string>();
        foreach (JsonElement item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            list.Add(item.GetString()!);
        }
        return list;
    }
}
