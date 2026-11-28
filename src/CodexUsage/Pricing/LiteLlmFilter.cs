using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of ccusage-pricing-snapshots/src/litellm_filter.rs
internal static class LiteLlmFilter
{
    private static readonly string[] LoadedFields =
    [
        "input_cost_per_token",
        "output_cost_per_token",
        "cache_creation_input_token_cost",
        "cache_creation_input_token_cost_above_1hr",
        "cache_creation_input_token_cost_above_1hr_above_200k_tokens",
        "cache_read_input_token_cost",
        "input_cost_per_token_above_200k_tokens",
        "output_cost_per_token_above_200k_tokens",
        "cache_creation_input_token_cost_above_200k_tokens",
        "cache_read_input_token_cost_above_200k_tokens",
        "max_input_tokens",
        "litellm_provider",
    ];

    // Port of litellm_filter.rs: filter_pricing_json. The output keeps the original number text of each kept
    // field; the Rust re-serialises the parsed numbers, which round-trips to the same f64 (build.rs checks it).
    public static string? FilterPricingJson(string json, LiteLlmSources sources)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            // BTreeMap<String, Value>: later duplicates win, iteration is ordinal key order.
            var filtered = new SortedDictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
            var provider_specific = new Dictionary<string, (JsonElement? Fast, JsonElement? Flex)>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                string model = property.Name;
                JsonElement pricing = property.Value;
                if (pricing.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                string? provider = StringProperty(pricing, "litellm_provider");
                string? mode = StringProperty(pricing, "mode");
                if (!sources.Embedded.Any(rule => IsAdmitted(rule, model, provider, mode)))
                {
                    continue;
                }
                var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (string field in LoadedFields)
                {
                    if (LastProperty(pricing, field) is { } value && value.ValueKind != JsonValueKind.Null)
                    {
                        fields[field] = value;
                    }
                }
                JsonElement? fast = null;
                JsonElement? flex = null;
                if (LastProperty(pricing, "provider_specific_entry") is { ValueKind: JsonValueKind.Object } entry)
                {
                    if (LastProperty(entry, "fast") is { } f && f.ValueKind != JsonValueKind.Null)
                    {
                        fast = f;
                    }
                    if (LastProperty(entry, "flex") is { } x && x.ValueKind != JsonValueKind.Null)
                    {
                        flex = x;
                    }
                }
                if (fields.ContainsKey("input_cost_per_token") && fields.ContainsKey("output_cost_per_token"))
                {
                    filtered[model] = fields;
                    provider_specific[model] = (fast, flex);
                }
                else
                {
                    // `filtered.insert` only happens for complete rows; an earlier duplicate stays.
                }
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach ((string model, Dictionary<string, JsonElement> fields) in filtered)
                {
                    writer.WritePropertyName(model);
                    writer.WriteStartObject();
                    foreach (string name in fields.Keys.Concat(["provider_specific_entry"]).Distinct().OrderBy(k => k, StringComparer.Ordinal))
                    {
                        if (name == "provider_specific_entry")
                        {
                            (JsonElement? fast, JsonElement? flex) = provider_specific[model];
                            if (fast is null && flex is null)
                            {
                                continue;
                            }
                            writer.WritePropertyName(name);
                            writer.WriteStartObject();
                            if (fast is { } fastValue)
                            {
                                writer.WritePropertyName("fast");
                                fastValue.WriteTo(writer);
                            }
                            if (flex is { } flexValue)
                            {
                                writer.WritePropertyName("flex");
                                flexValue.WriteTo(writer);
                            }
                            writer.WriteEndObject();
                            continue;
                        }
                        writer.WritePropertyName(name);
                        fields[name].WriteTo(writer);
                    }
                    writer.WriteEndObject();
                }
                writer.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    // serde_json Map semantics for duplicate keys: the last value wins.
    private static JsonElement? LastProperty(JsonElement element, string name)
    {
        JsonElement? found = null;
        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.NameEquals(name))
            {
                found = property.Value;
            }
        }
        return found;
    }

    private static string? StringProperty(JsonElement element, string name) =>
        LastProperty(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    // Port of litellm_filter.rs: paid_host_providers
    public static List<string>? PaidHostProviders(string litellmJson, string modelsDevJson)
    {
        try
        {
            using JsonDocument litellm = JsonDocument.Parse(litellmJson);
            using JsonDocument modelsDev = JsonDocument.Parse(modelsDevJson);
            if (litellm.RootElement.ValueKind != JsonValueKind.Object || modelsDev.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            // Port of the `positive` closure: Value::as_f64().unwrap_or(0.0) > 0.0 for either field
            static bool Positive(JsonElement rates, string first, string second) =>
                PositiveField(rates, first) || PositiveField(rates, second);

            var providers = new SortedSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in litellm.RootElement.EnumerateObject())
            {
                JsonElement row = property.Value;
                if (row.ValueKind == JsonValueKind.Object
                    && Positive(row, "input_cost_per_token", "output_cost_per_token")
                    && StringProperty(row, "litellm_provider") is { } provider)
                {
                    providers.Add(provider);
                }
            }
            foreach (JsonProperty property in modelsDev.RootElement.EnumerateObject())
            {
                JsonElement row = property.Value;
                if (row.ValueKind == JsonValueKind.Object
                    && LastProperty(row, "cost") is { ValueKind: JsonValueKind.Object } cost
                    && Positive(cost, "input", "output")
                    && StringProperty(row, "provider") is { } provider)
                {
                    providers.Add(provider);
                }
            }
            return providers.ToList();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static bool PositiveField(JsonElement rates, string field)
    {
        if (LastProperty(rates, field) is { ValueKind: JsonValueKind.Number } value)
        {
            return JsonValues.ToF64(value) > 0.0;
        }
        return false;
    }

    // Port of litellm_filter.rs: is_admitted
    internal static bool IsAdmitted(EmbeddedRule rule, string key, string? provider, string? mode)
    {
        string prefix = rule.KeyPrefix ?? "";
        return (rule.Key == null || string.Equals(rule.Key, key, StringComparison.Ordinal))
            && key.StartsWith(prefix, StringComparison.Ordinal)
            && (rule.Provider == null || string.Equals(provider, rule.Provider, StringComparison.Ordinal))
            && (!rule.Unqualified || key.IndexOf('/', prefix.Length) < 0)
            && (rule.Modes == null || rule.Modes.Any(allowed => string.Equals(allowed, mode, StringComparison.Ordinal)));
    }
}
