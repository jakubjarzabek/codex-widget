using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of litellm.rs
internal sealed partial class PricingMap
{
    // Port of litellm.rs: LiteLlmPricing
    private sealed class LiteLlmPricing
    {
        public double? InputCostPerToken;
        public double? OutputCostPerToken;
        public double? CacheCreationInputTokenCost;
        public double? CacheCreationInputTokenCostAbove1hr;
        public double? CacheCreationInputTokenCostAbove1hrAbove200kTokens;
        public double? CacheReadInputTokenCost;
        public double? InputCostPerTokenAbove200kTokens;
        public double? OutputCostPerTokenAbove200kTokens;
        public double? CacheCreationInputTokenCostAbove200kTokens;
        public double? CacheReadInputTokenCostAbove200kTokens;
        public ulong? MaxInputTokens;
        public string? LitellmProvider;
        public double? ProviderSpecificFast;
        public double? ProviderSpecificFlex;
        public bool HasProviderSpecificEntry;
    }

    // Port of litellm.rs: PricingMap::load_json
    public int LoadJson(string json)
    {
        LiteLlmSources? sources = EmbeddedSources.LiteLlmSources();
        if (sources == null)
        {
            return 0;
        }
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return 0;
            }
            // FxHashMap<String, Value>: a later duplicate replaces an earlier one. Rust iterates in hash order;
            // the order is unobservable for the embedded path (rows are stored sorted) and is document order here.
            var raw = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (!raw.ContainsKey(property.Name))
                {
                    order.Add(property.Name);
                }
                raw[property.Name] = property.Value;
            }

            int loadedCount = 0;
            foreach (string model in order)
            {
                LiteLlmPricing? pricing = ParseLiteLlmPricing(raw[model]);
                if (pricing == null)
                {
                    continue;
                }
                if (pricing.InputCostPerToken is not { } input)
                {
                    continue;
                }
                if (pricing.OutputCostPerToken is not { } output)
                {
                    continue;
                }
                string? provider = pricing.LitellmProvider;
                (Scope scope, string? vendorId) = provider != null
                    ? RowFunctions.RowScope(model, provider, sources.DirectProviders)
                    : (Scope.Hosted, null);
                bool free = input == 0.0 && output == 0.0;
                if (free && scope == Scope.Hosted && !model.Contains('/'))
                {
                    continue;
                }
                if (free && provider != null && sources.ZeroTokenRateUnpricedProviders.Any(id => string.Equals(id, provider, StringComparison.Ordinal)))
                {
                    continue;
                }

                PublishedSpeed providerSpecific = pricing.HasProviderSpecificEntry
                    ? new PublishedSpeed { Fast = pricing.ProviderSpecificFast, Ultrafast = null, Flex = pricing.ProviderSpecificFlex }
                    : default;
                CacheDefaults cacheFallback = RowFunctions.ProviderCacheDefaults(provider);
                PricingSchedule? schedule = vendorId != null ? RowFunctions.ScheduleFor(vendorId) : null;
                int? vendorStart = vendorId != null ? RowFunctions.VendorStart(model, vendorId) : null;
                byte? host = provider != null && scope == Scope.Hosted ? RowFunctions.BareHost(model, provider) : null;
                ulong? wholeRequestThreshold = RowFunctions.WholeRequestThreshold(model);
                Row? row = RowsMut().Entries.GetOrInsert(model, () => new Row());
                if (row == null)
                {
                    continue;
                }
                row.Source = Source.LiteLlm;
                row.Scope = scope;
                row.WholeRequestTiers = wholeRequestThreshold.HasValue;
                row.Schedule = schedule;
                row.VendorStart = vendorStart;
                row.Host = host;
                row.ContextLimit = pricing.MaxInputTokens ?? row.ContextLimit;

                LongContext? longContext = new LongContextRates
                {
                    Input = pricing.InputCostPerTokenAbove200kTokens,
                    Output = pricing.OutputCostPerTokenAbove200kTokens,
                    CacheCreate = pricing.CacheCreationInputTokenCostAbove200kTokens,
                    CacheRead = pricing.CacheReadInputTokenCostAbove200kTokens,
                    CacheCreate1h = pricing.CacheCreationInputTokenCostAbove1hrAbove200kTokens,
                }.Marginal();
                if (longContext is { } context && wholeRequestThreshold is { } threshold)
                {
                    longContext = context with { Mode = LongContextMode.WholeRequest, Threshold = threshold };
                }
                row.Pricing = RowPricing.ByKey(
                    Pricing.Empty with
                    {
                        Input = input,
                        Output = output,
                        CacheCreate = pricing.CacheCreationInputTokenCost,
                        CacheRead = pricing.CacheReadInputTokenCost,
                        CacheCreate1h = pricing.CacheCreationInputTokenCostAbove1hr,
                        LongContext = longContext,
                    },
                    providerSpecific,
                    cacheFallback);
                loadedCount++;
            }
            ClearFindCache();
            return loadedCount;
        }
    }

    // Port of litellm.rs: parse_litellm_pricing (serde_json::from_value::<LiteLlmPricing>, then input and output required)
    private static LiteLlmPricing? ParseLiteLlmPricing(JsonElement value)
    {
        try
        {
            if (value.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            // Value maps keep the last duplicate; JsonElement.TryGetProperty returns the last one as well.
            var pricing = new LiteLlmPricing
            {
                InputCostPerToken = JsonValues.OptionalF64(value, "input_cost_per_token"),
                OutputCostPerToken = JsonValues.OptionalF64(value, "output_cost_per_token"),
                CacheCreationInputTokenCost = JsonValues.OptionalF64(value, "cache_creation_input_token_cost"),
                CacheCreationInputTokenCostAbove1hr = JsonValues.OptionalF64(value, "cache_creation_input_token_cost_above_1hr"),
                CacheCreationInputTokenCostAbove1hrAbove200kTokens = JsonValues.OptionalF64(value, "cache_creation_input_token_cost_above_1hr_above_200k_tokens"),
                CacheReadInputTokenCost = JsonValues.OptionalF64(value, "cache_read_input_token_cost"),
                InputCostPerTokenAbove200kTokens = JsonValues.OptionalF64(value, "input_cost_per_token_above_200k_tokens"),
                OutputCostPerTokenAbove200kTokens = JsonValues.OptionalF64(value, "output_cost_per_token_above_200k_tokens"),
                CacheCreationInputTokenCostAbove200kTokens = JsonValues.OptionalF64(value, "cache_creation_input_token_cost_above_200k_tokens"),
                CacheReadInputTokenCostAbove200kTokens = JsonValues.OptionalF64(value, "cache_read_input_token_cost_above_200k_tokens"),
                MaxInputTokens = JsonValues.OptionalU64(value, "max_input_tokens"),
                LitellmProvider = JsonValues.OptionalString(value, "litellm_provider"),
            };
            if (value.TryGetProperty("provider_specific_entry", out JsonElement entry) && entry.ValueKind != JsonValueKind.Null)
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }
                pricing.HasProviderSpecificEntry = true;
                pricing.ProviderSpecificFast = JsonValues.OptionalF64(entry, "fast");
                pricing.ProviderSpecificFlex = JsonValues.OptionalF64(entry, "flex");
            }
            return pricing.InputCostPerToken.HasValue && pricing.OutputCostPerToken.HasValue ? pricing : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
