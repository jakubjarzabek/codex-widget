using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of models_dev/catalog.rs: ModelsDevModalities (only the fields the catalog rules read)
internal sealed class ModelsDevModalities
{
    public List<string>? Input { get; init; }
    public List<string>? Output { get; init; }
}

// Port of models_dev/catalog.rs: ModelsDevCatalogRules
internal sealed class ModelsDevCatalogRules
{
    public const byte TrustOwner = 3;
    private const byte TrustPlatform = 2;
    private const byte TrustReseller = 1;

    private readonly HashSet<string> _owners;
    private readonly HashSet<string> _platforms;
    private readonly HashSet<string> _authoredModelIds;
    private readonly HashSet<string> _assetPricedModelIds;
    private readonly List<string> _normalizedAuthoredModelIds;

    private ModelsDevCatalogRules(HashSet<string> owners, HashSet<string> platforms, HashSet<string> authored, HashSet<string> assetPriced)
    {
        _owners = owners;
        _platforms = platforms;
        _authoredModelIds = authored;
        _assetPricedModelIds = assetPriced;
        _normalizedAuthoredModelIds = authored.Select(NormalizedModelsDevModelId).ToList();
        _normalizedAuthoredModelIds.Sort(StringComparer.Ordinal);
    }

    private static readonly Lazy<ModelsDevCatalogRules> Rules = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    // Port of catalog.rs: models_dev_catalog_rules
    public static ModelsDevCatalogRules Get() => Rules.Value;

    private static ModelsDevCatalogRules Load()
    {
        using JsonDocument document = JsonDocument.Parse(EmbeddedSources.ModelsDevCatalogRulesJson());
        HashSet<string> Set(string name) =>
            document.RootElement.GetProperty(name).EnumerateArray().Select(item => item.GetString()!).ToHashSet(StringComparer.Ordinal);
        return new ModelsDevCatalogRules(Set("owners"), Set("platforms"), Set("authoredModelIds"), Set("assetPricedModelIds"));
    }

    // Port of catalog.rs: ModelsDevCatalogRules::rank
    public byte Rank(string providerId)
    {
        if (_owners.Contains(providerId))
        {
            return TrustOwner;
        }
        if (_platforms.Contains(providerId))
        {
            return TrustPlatform;
        }
        return TrustReseller;
    }

    // Port of catalog.rs: ModelsDevCatalogRules::is_owner
    public bool IsOwner(string providerId) => _owners.Contains(providerId);

    // Port of catalog.rs: ModelsDevCatalogRules::is_exact_only
    public bool IsExactOnly(string sourceModelId, string pricingKey) =>
        IsTierVariantOfAuthoredModel(sourceModelId) || IsUnversionedModelsDevModelId(pricingKey);

    // Port of catalog.rs: is_tier_variant_of_authored_model
    private bool IsTierVariantOfAuthoredModel(string sourceModelId)
    {
        if (sourceModelId.Contains('/'))
        {
            return false;
        }
        string normalized = NormalizedModelsDevModelId(sourceModelId);
        return _normalizedAuthoredModelIds.Any(authored =>
            normalized.StartsWith(authored, StringComparison.Ordinal)
            && normalized.Length > authored.Length
            && normalized[authored.Length] == '-');
    }

    // Port of catalog.rs: ModelsDevCatalogRules::is_token_priced
    public bool IsTokenPriced(string sourceModelId, ModelsDevModalities? modalities)
    {
        string normalized = NormalizedModelsDevModelId(sourceModelId);
        if (_assetPricedModelIds.Contains(normalized))
        {
            return false;
        }
        if (_authoredModelIds.Contains(normalized))
        {
            return true;
        }
        if (modalities == null)
        {
            return true;
        }
        bool textOnlyOutput = modalities.Output == null
            || (modalities.Output.Count == 1 && modalities.Output[0] == "text");
        bool acceptsText = modalities.Input == null || modalities.Input.Any(modality => modality == "text");
        return textOnlyOutput && acceptsText;
    }

    // Port of catalog.rs: normalized_models_dev_model_id
    // NOTE: the Rust lowercases with Unicode `to_lowercase`; ToLowerInvariant is used here.
    public static string NormalizedModelsDevModelId(string modelId)
    {
        foreach (char c in modelId)
        {
            if (PricingKeys.IsPricingKeySeparator(c) || (c >= 'A' && c <= 'Z'))
            {
                return PricingKeys.DashPricingKeySeparators(modelId.ToLowerInvariant());
            }
        }
        return modelId;
    }

    // Port of catalog.rs: is_unversioned_models_dev_model_id
    private static bool IsUnversionedModelsDevModelId(string modelId) => !modelId.Any(c => c >= '0' && c <= '9');
}

// Port of models_dev.rs
internal sealed partial class PricingMap
{
    // Port of models_dev.rs: ModelsDevClaim (derived Ord compares fields in declaration order)
    private readonly record struct ModelsDevClaim(byte Trust, bool HasLongContextTier, bool HasCacheRead, bool HasCacheWrite, bool HasContextLimit)
        : IComparable<ModelsDevClaim>
    {
        public int CompareTo(ModelsDevClaim other)
        {
            int result = Trust.CompareTo(other.Trust);
            if (result != 0) return result;
            result = HasLongContextTier.CompareTo(other.HasLongContextTier);
            if (result != 0) return result;
            result = HasCacheRead.CompareTo(other.HasCacheRead);
            if (result != 0) return result;
            result = HasCacheWrite.CompareTo(other.HasCacheWrite);
            if (result != 0) return result;
            return HasContextLimit.CompareTo(other.HasContextLimit);
        }
    }

    private sealed record ModelsDevClaimSlot(ModelsDevClaim Claim, string StoredId, string ProviderId, string SourceKey);

    // Port of models_dev.rs: ModelsDevCostTier
    private sealed class ModelsDevCostTier
    {
        public double? Input;
        public double? Output;
        public double? CacheRead;
        public double? CacheWrite;
        public string? BoundKind;
        public ulong? BoundSize;
        public bool HasBound;
    }

    // Port of models_dev.rs: ModelsDevCost
    private sealed class ModelsDevCost
    {
        public double? Input;
        public double? Output;
        public double? CacheRead;
        public double? CacheWrite;
        public List<ModelsDevCostTier>? Tiers;
    }

    // Port of models_dev.rs: ModelsDevModel
    private sealed class ModelsDevModel
    {
        public string? Id;
        public ModelsDevCost? Cost;
        public bool HasLimit;
        public ulong? LimitContext;
        public ModelsDevModalities? Modalities;
        public bool? ExactOnly;
    }

    private sealed class ModelsDevProvider
    {
        public string? Id;
        public Dictionary<string, ModelsDevModel> Models = new(StringComparer.Ordinal);
    }

    private readonly record struct ModelsDevLongContextRates(ulong Threshold, double? Input, double? Output, double? CacheCreate, double? CacheRead);

    // Port of models_dev.rs: per_token
    // NOTE(2026-08-15, #1541): models.dev publishes prices per million tokens; the resolver requires per-token rates.
    private static double PerToken(double perMillion) => perMillion / 1_000_000.0;

    // Port of models_dev.rs: ModelsDevCost::long_context_tier
    private static ModelsDevLongContextRates? LongContextTier(ModelsDevCost cost)
    {
        if (cost.Tiers == null)
        {
            return null;
        }
        ModelsDevLongContextRates? best = null;
        foreach (ModelsDevCostTier tier in cost.Tiers)
        {
            if (!tier.HasBound || tier.BoundKind != "context")
            {
                continue;
            }
            if (tier.BoundSize is not { } size || size == 0)
            {
                continue;
            }
            var rates = new ModelsDevLongContextRates(
                size,
                tier.Input is { } i ? PerToken(i) : null,
                tier.Output is { } o ? PerToken(o) : null,
                tier.CacheWrite is { } w ? PerToken(w) : null,
                tier.CacheRead is { } r ? PerToken(r) : null);
            // min_by_key: the first minimal threshold wins
            if (best is not { } current || rates.Threshold < current.Threshold)
            {
                best = rates;
            }
        }
        return best;
    }

    // Port of models_dev.rs: models_dev_usable_cost
    private static ModelsDevCost? ModelsDevUsableCost(ModelsDevCatalogRules rules, string sourceModelId, ModelsDevModel model)
    {
        if (!rules.IsTokenPriced(sourceModelId, model.Modalities))
        {
            return null;
        }
        ModelsDevCost? cost = model.Cost;
        if (cost?.Input is not { } input || cost.Output is not { } output)
        {
            return null;
        }
        return input != 0.0 || output != 0.0 ? cost : null;
    }

    // Port of models_dev.rs: PricingMap::load_models_dev_json_missing
    internal int? LoadModelsDevJsonMissing(string json)
    {
        object? raw = ParseModelsDevJson(json);
        if (raw == null)
        {
            return null;
        }
        ModelsDevCatalogRules rules = ModelsDevCatalogRules.Get();
        int loaded;
        if (raw is Dictionary<string, ModelsDevProvider> providers)
        {
            string ProviderId(string key, ModelsDevProvider provider) => provider.Id ?? key;
            // stable_by: rank descending, provider id, then provider key (all comparisons are byte-wise)
            List<KeyValuePair<string, ModelsDevProvider>> ranked = providers
                .OrderByDescending(pair => rules.Rank(ProviderId(pair.Key, pair.Value)))
                .ThenBy(pair => ProviderId(pair.Key, pair.Value), StringComparer.Ordinal)
                .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .ToList();
            var claims = new Dictionary<string, ModelsDevClaimSlot>(StringComparer.Ordinal);
            loaded = 0;
            foreach ((string providerKey, ModelsDevProvider provider) in ranked)
            {
                string providerId = provider.Id ?? providerKey;
                byte trust = rules.Rank(providerId);
                loaded += LoadModelsDevModels(provider.Models, providerId, trust, true, claims);
            }
        }
        else
        {
            var models = (Dictionary<string, ModelsDevModel>)raw;
            loaded = LoadModelsDevModels(models, "", ModelsDevCatalogRules.TrustOwner, false,
                new Dictionary<string, ModelsDevClaimSlot>(StringComparer.Ordinal));
        }
        CurateLongContext();
        return loaded;
    }

    // Port of models_dev.rs: PricingMap::load_models_dev_models
    private int LoadModelsDevModels(
        Dictionary<string, ModelsDevModel> models,
        string providerId,
        byte trust,
        bool deriveExactOnly,
        Dictionary<string, ModelsDevClaimSlot> claims)
    {
        ModelsDevCatalogRules rules = ModelsDevCatalogRules.Get();
        int loadedCount = 0;
        foreach ((string modelKey, ModelsDevModel model) in models.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            ModelsDevCost? cost = ModelsDevUsableCost(rules, modelKey, model);
            if (cost == null)
            {
                continue;
            }
            string? declaredId = !string.IsNullOrEmpty(model.Id) ? model.Id : null;
            bool exactOnly = model.ExactOnly ?? (deriveExactOnly && rules.IsExactOnly(modelKey, declaredId ?? modelKey));
            string sourceKey = modelKey;
            string modelId = !string.IsNullOrEmpty(model.Id) ? model.Id : sourceKey;
            string normalizedId = ModelsDevCatalogRules.NormalizedModelsDevModelId(modelId);
            claims.TryGetValue(normalizedId, out ModelsDevClaimSlot? claimed);
            if (claimed == null && Rows.Get(modelId) != null)
            {
                continue;
            }
            if (cost.Input is not { } input || cost.Output is not { } output)
            {
                continue;
            }
            ulong? contextLimit = model.HasLimit ? model.LimitContext : null;
            ModelsDevLongContextRates? longContext = LongContextTier(cost);
            var claim = new ModelsDevClaim(
                trust,
                longContext.HasValue,
                cost.CacheRead.HasValue,
                cost.CacheWrite.HasValue,
                contextLimit.HasValue);
            bool ReplacesEqualClaim(ModelsDevClaimSlot previous) =>
                previous.Claim.Equals(claim)
                && previous.ProviderId == providerId
                && string.CompareOrdinal(sourceKey, previous.SourceKey) < 0;
            if (claimed != null && (claimed.Claim.CompareTo(claim) > 0 || (claimed.Claim.Equals(claim) && !ReplacesEqualClaim(claimed))))
            {
                continue;
            }
            if (claimed != null && claimed.StoredId != modelId)
            {
                RowsMut().Entries.Remove(claimed.StoredId);
            }
            LongContext? context = longContext is { } rates
                ? new LongContext
                {
                    Threshold = rates.Threshold,
                    Mode = LongContextMode.WholeRequest,
                    Rates = new LongContextRates
                    {
                        Input = rates.Input,
                        Output = rates.Output,
                        CacheCreate = rates.CacheCreate,
                        CacheRead = rates.CacheRead,
                        CacheCreate1h = null,
                    },
                }
                : null;
            RowsMut().Entries.Insert(modelId, new Row
            {
                Pricing = RowPricing.ByKey(
                    Pricing.Empty with
                    {
                        Input = PerToken(input),
                        Output = PerToken(output),
                        CacheCreate = cost.CacheWrite is { } write ? PerToken(write) : null,
                        CacheRead = cost.CacheRead is { } read ? PerToken(read) : null,
                        LongContext = context,
                    },
                    default,
                    RowFunctions.ProviderCacheDefaults(null)),
                ExactOnly = exactOnly,
                WholeRequestTiers = RowFunctions.WholeRequestThreshold(modelId).HasValue,
                ContextLimit = contextLimit,
                Key = "",
                Source = Source.ModelsDev,
                Scope = Scope.Direct,
                VendorStart = null,
                Host = null,
                Schedule = null,
            });
            bool replaced = claims.ContainsKey(normalizedId);
            claims[normalizedId] = new ModelsDevClaimSlot(claim, modelId, providerId, sourceKey);
            if (!replaced)
            {
                loadedCount++;
            }
        }
        ClearFindCache();
        return loadedCount;
    }

    // Port of models_dev.rs: PricingMap::fill_long_context_rates_from_models_dev
    internal void FillLongContextRatesFromModelsDev(PricingMap tiers)
    {
        foreach (Row row in RowsMut().Entries.Rows)
        {
            string model = row.Key;
            RowPricing pricing = row.Pricing;
            LongContextRates previous = pricing.LongContext?.Rates ?? default;
            if (previous.Input.HasValue || previous.Output.HasValue || previous.CacheCreate.HasValue || previous.CacheRead.HasValue)
            {
                continue;
            }
            if (tiers.LongContextPricing(model) is not { } context)
            {
                continue;
            }
            context = context with { Rates = context.Rates with { CacheCreate1h = previous.CacheCreate1h } };
            pricing.LongContext = context;
        }
        ClearFindCache();
    }

    // Port of models_dev.rs: PricingMap::long_context_pricing
    private LongContext? LongContextPricing(string model)
    {
        string baseModel = PricingKeys.ModelWithoutDateSuffix(model);
        string resolved = PricingKeys.PricingAlias(baseModel) ?? baseModel;
        var keys = new List<string> { resolved };
        if (!string.Equals(baseModel, resolved, StringComparison.Ordinal))
        {
            keys.Add(baseModel);
        }
        foreach (string key in keys)
        {
            Row? row = Rows.Get(key);
            if (row == null && Rows.ExactOnlyId(key) is { } exactOnly)
            {
                row = Rows.Get(exactOnly);
            }
            if (row != null)
            {
                // find_map(|key| ...map(|row| row.long_context)).flatten(): the first key that finds a row ends the search
                return row.Pricing.LongContext;
            }
        }
        return null;
    }

    // Port of models_dev.rs: parse_models_dev_json. Returns a provider map, a model map, or null.
    private static object? ParseModelsDevJson(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (JsonProperty property in root.EnumerateObject())
            {
                entries[property.Name] = property.Value;
            }
            try
            {
                if (entries.Values.Any(HasModelsField))
                {
                    if (!entries.Values.All(HasModelsField))
                    {
                        return null;
                    }
                    var providers = new Dictionary<string, ModelsDevProvider>(StringComparer.Ordinal);
                    foreach ((string key, JsonElement entry) in entries)
                    {
                        providers[key] = ParseProvider(entry);
                    }
                    return providers;
                }
                if (!entries.Values.All(HasRequiredCost))
                {
                    return null;
                }
                var models = new Dictionary<string, ModelsDevModel>(StringComparer.Ordinal);
                foreach ((string key, JsonElement entry) in entries)
                {
                    models[key] = ParseModel(entry);
                }
                return models;
            }
            catch (SerdeException)
            {
                return null;
            }
        }
    }

    private static bool HasModelsField(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Object;

    private static bool HasRequiredCost(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty("cost", out JsonElement cost)
        && cost.ValueKind == JsonValueKind.Object
        && cost.TryGetProperty("input", out JsonElement input) && input.ValueKind == JsonValueKind.Number
        && cost.TryGetProperty("output", out JsonElement output) && output.ValueKind == JsonValueKind.Number;

    private static ModelsDevProvider ParseProvider(JsonElement element)
    {
        var provider = new ModelsDevProvider { Id = SerdeNumber.OptionalString(element, "id") };
        foreach (JsonProperty property in element.GetProperty("models").EnumerateObject())
        {
            provider.Models[property.Name] = ParseModel(property.Value);
        }
        return provider;
    }

    private static JsonElement? Object(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new SerdeException("invalid type: expected struct");
        }
        return value;
    }

    private static List<string>? StringList(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new SerdeException("invalid type: expected sequence");
        }
        var list = new List<string>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new SerdeException("invalid type: expected string");
            }
            list.Add(item.GetString()!);
        }
        return list;
    }

    // Port of models_dev.rs: ModelsDevModel deserialisation
    private static ModelsDevModel ParseModel(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new SerdeException("invalid type: expected struct");
        }
        var model = new ModelsDevModel { Id = SerdeNumber.OptionalString(element, "id") };
        if (Object(element, "cost") is { } cost)
        {
            var parsed = new ModelsDevCost
            {
                Input = SerdeNumber.OptionalF64(cost, "input"),
                Output = SerdeNumber.OptionalF64(cost, "output"),
                CacheRead = SerdeNumber.OptionalF64(cost, "cache_read"),
                CacheWrite = SerdeNumber.OptionalF64(cost, "cache_write"),
            };
            if (cost.TryGetProperty("tiers", out JsonElement tiers) && tiers.ValueKind != JsonValueKind.Null)
            {
                if (tiers.ValueKind != JsonValueKind.Array)
                {
                    throw new SerdeException("invalid type: expected sequence");
                }
                parsed.Tiers = [];
                foreach (JsonElement tier in tiers.EnumerateArray())
                {
                    if (tier.ValueKind != JsonValueKind.Object)
                    {
                        throw new SerdeException("invalid type: expected struct");
                    }
                    var costTier = new ModelsDevCostTier
                    {
                        Input = SerdeNumber.OptionalF64(tier, "input"),
                        Output = SerdeNumber.OptionalF64(tier, "output"),
                        CacheRead = SerdeNumber.OptionalF64(tier, "cache_read"),
                        CacheWrite = SerdeNumber.OptionalF64(tier, "cache_write"),
                    };
                    if (Object(tier, "tier") is { } bound)
                    {
                        costTier.HasBound = true;
                        costTier.BoundKind = SerdeNumber.OptionalString(bound, "type");
                        costTier.BoundSize = SerdeNumber.OptionalU64(bound, "size");
                    }
                    parsed.Tiers.Add(costTier);
                }
            }
            model.Cost = parsed;
        }
        if (Object(element, "limit") is { } limit)
        {
            model.HasLimit = true;
            model.LimitContext = SerdeNumber.OptionalU64(limit, "context");
        }
        if (Object(element, "modalities") is { } modalities)
        {
            model.Modalities = new ModelsDevModalities
            {
                Input = StringList(modalities, "input"),
                Output = StringList(modalities, "output"),
            };
        }
        if (element.TryGetProperty("exactOnly", out JsonElement exactOnly) && exactOnly.ValueKind != JsonValueKind.Null)
        {
            if (exactOnly.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new SerdeException("invalid type: expected bool");
            }
            model.ExactOnly = exactOnly.ValueKind == JsonValueKind.True;
        }
        return model;
    }
}
