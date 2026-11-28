using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of pricing.rs: Supplement is declared in BuiltinPricing.cs.

// Port of pricing.rs: PricingMap (construction half; the resolver half is Phase 3)
internal sealed partial class PricingMap
{
    // Port of overrides.rs: Overrides (user overrides are always empty here)
    internal Overrides Overrides { get; private set; } = new();

    // Port of pricing.rs: PricingMap::rows
    internal PricingRows Rows { get; private set; } = new();

    // Port of pricing.rs: PricingMap::models_dev
    internal PricingRows? ModelsDev { get; set; }

    // Port of pricing.rs: PricingMap::enable_models_dev_fallback
    internal bool EnableModelsDevFallback { get; set; }

    // Port of pricing.rs: PricingMap::live_models_dev
    internal OnceCell<PricingRows> LiveModelsDev { get; private set; } = new();

    // Port of pricing.rs: PricingMap::requests (request-level memo of resolver hits)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool Hit, RequestHit Value)> _requests = new();

    // Port of pricing.rs: PricingMap::default
    internal PricingMap()
    {
    }

    private sealed record EmbeddedPair(PricingRows Primary, PricingRows ModelsDev);

    private static readonly Lazy<EmbeddedPair> EmbeddedRows =
        new(BuildEmbeddedRows, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<PricingMap> EmbeddedModelsDevMap =
        new(() => new PricingMap { Rows = EmbeddedRows.Value.ModelsDev }, LazyThreadSafetyMode.ExecutionAndPublication);

    // Port of models_dev.rs: embedded_models_dev_pricing
    internal static PricingMap EmbeddedModelsDevPricing() => EmbeddedModelsDevMap.Value;

    // Port of table.rs: encode_pricing_table followed by decode_pricing_table, done directly:
    // both layers are built from the snapshots exactly as encode_pricing_table does, then stored
    // in key order (the order the decoded table iterates in). The encoding is lossless for every
    // field of Row, so no value is changed by skipping the byte encoding.
    private static EmbeddedPair BuildEmbeddedRows()
    {
        var modelsDev = new PricingMap();
        if (modelsDev.LoadModelsDevJsonMissing(EmbeddedSources.ModelsDevPricingJson()) is null)
        {
            throw new InvalidOperationException("embedded models-dev-pricing.json must parse");
        }
        var map = new PricingMap();
        if (map.LoadJson(EmbeddedSources.FilteredLiteLlmJson()) == 0)
        {
            throw new InvalidOperationException("embedded LiteLLM pricing must load");
        }
        map.CompleteLayers(modelsDev);

        PricingRows primary = map.Rows;
        primary.SortByKey();
        primary.Frozen = true;

        PricingRows secondary = modelsDev.Rows;
        secondary.SortByKey();
        secondary.Secondary = SecondaryIndex.Encode(secondary.Keys().Select(pair => pair.Key));
        secondary.Frozen = true;
        return new EmbeddedPair(primary, secondary);
    }

    // Port of pricing.rs: PricingMap::build_embedded / load_embedded
    private static PricingMap LoadEmbeddedCore()
    {
        EmbeddedPair pair = EmbeddedRows.Value;
        return new PricingMap
        {
            Rows = pair.Primary,
            ModelsDev = pair.ModelsDev,
        };
    }

    // Port of pricing.rs: PricingMap::rows_mut (Arc::make_mut + make_mutable)
    internal PricingRows RowsMut()
    {
        if (Rows.Frozen)
        {
            Rows = Rows.Clone();
        }
        Rows.MakeMutable();
        return Rows;
    }

    // Port of pricing.rs: PricingMap::with_user_overrides (empty override set)
    internal PricingMap WithUserOverrides() => new()
    {
        Rows = Rows,
        Overrides = Overrides,
        ModelsDev = ModelsDev,
        LiveModelsDev = LiveModelsDev.Clone(),
        EnableModelsDevFallback = EnableModelsDevFallback,
    };

    // Port of pricing.rs: PricingMap::clear_find_cache (the resolver caches arrive in Phase 3)
    internal void ClearFindCache()
    {
        _requests.Clear();
        ResetOverrideShadows();
    }

    // Port of pricing.rs: PricingMap::complete_layers
    internal void CompleteLayers(PricingMap embeddedModelsDev)
    {
        PutBuiltinPricing();
        PutCuratedListPrices();
        CurateLongContext();
        FillLongContextRatesFromModelsDev(embeddedModelsDev);
        ModelsDev = embeddedModelsDev.Rows;
        ClearFindCache();
    }

    // Port of pricing.rs: PricingMap::supplement_row
    private Row? SupplementRow(string model, Pricing pricing, ulong? contextLimit, string provider)
    {
        pricing = SpeedMultipliers.Get().ForModel(model).AppliedTo(pricing);
        ClearFindCache();
        string vendorId = RowFunctions.VendorId(model, provider);
        Row? row = RowsMut().Entries.GetOrInsert(model, () => new Row
        {
            Pricing = RowPricing.From(pricing),
            ContextLimit = contextLimit,
            Source = Source.Curated,
            WholeRequestTiers = RowFunctions.WholeRequestThreshold(model).HasValue,
            Scope = Scope.Direct,
            VendorStart = RowFunctions.VendorStart(model, vendorId),
            Schedule = RowFunctions.ScheduleFor(vendorId),
        });
        if (row == null)
        {
            return null;
        }
        row.ContextLimit ??= contextLimit;
        return row;
    }

    // Port of pricing.rs: PricingMap::supplement_pricing
    internal void SupplementPricing(string model, Pricing pricing, ulong? contextLimit, string provider)
    {
        Row? row = SupplementRow(model, pricing, contextLimit, provider);
        if (row == null)
        {
            return;
        }
        row.Pricing.CacheRead ??= pricing.CacheRead;
        row.Pricing.CacheCreate ??= pricing.CacheCreate;
    }

    // Port of pricing.rs: PricingMap::put_builtin_pricing
    internal void PutBuiltinPricing()
    {
        foreach (Supplement supplement in BuiltinPricingTable.BuiltinPricing)
        {
            SupplementPricing(supplement.Model, supplement.Pricing, supplement.ContextLimit, supplement.Provider);
        }
    }

    // Port of pricing.rs: PricingMap::put_curated_list_prices
    internal void PutCuratedListPrices()
    {
        foreach (Supplement supplement in BuiltinPricingTable.CuratedListPrices)
        {
            Pricing curated = supplement.Pricing;
            Row? row = SupplementRow(supplement.Model, curated, supplement.ContextLimit, supplement.Provider);
            if (row == null)
            {
                continue;
            }
            row.Pricing.Input = curated.Input;
            row.Pricing.Output = curated.Output;
            row.Pricing.CacheRead = curated.CacheRead;
            row.Pricing.CacheCreate ??= curated.CacheCreate;
            row.Source = Source.Curated;
            row.Scope = Scope.Direct;
        }
    }

    // Port of pricing.rs: curated_long_context
    internal static CuratedLongContext? CuratedLongContextFor(string key)
    {
        string segment = PricingKeys.LastSegment(key);
        int claude = segment.IndexOf("claude-", StringComparison.Ordinal);
        if (claude < 0)
        {
            return null;
        }
        string model = segment.Substring(claude);
        int colon = model.IndexOf(':');
        if (colon >= 0)
        {
            model = model.Substring(0, colon);
        }
        int versionAt = model.LastIndexOf("-v", StringComparison.Ordinal);
        if (versionAt >= 0)
        {
            string version = model.Substring(versionAt + 2);
            if (version.Length > 0 && version.All(c => c >= '0' && c <= '9'))
            {
                model = model.Substring(0, versionAt);
            }
        }
        model = PricingKeys.NormalizedPricingKey(model);
        string? stripped = null;
        foreach ((string family, string[] words) in PricingData.FamilyPriceNeutralSuffixWords)
        {
            if (!model.StartsWith(family, StringComparison.Ordinal))
            {
                continue;
            }
            foreach (string word in words)
            {
                if (model.EndsWith(word, StringComparison.Ordinal))
                {
                    string head = model.Substring(0, model.Length - word.Length);
                    if (head.EndsWith('-'))
                    {
                        stripped = head.Substring(0, head.Length - 1);
                        break;
                    }
                }
            }
            if (stripped != null)
            {
                break;
            }
        }
        model = PricingKeys.ModelWithoutDateSuffix(stripped ?? model);
        foreach ((string id, CuratedLongContext curated) in PricingData.AnthropicLongContext)
        {
            if (string.Equals(id, model, StringComparison.Ordinal))
            {
                return curated;
            }
        }
        return null;
    }

    // Port of pricing.rs: PricingMap::curate_long_context
    internal void CurateLongContext()
    {
        foreach (Row row in RowsMut().Entries.Rows)
        {
            if (CuratedLongContextFor(row.Key) is not { } curated)
            {
                continue;
            }
            if (Math.Abs(row.Pricing.Input - curated.Input) < PricingConstants.F64Epsilon
                && Math.Abs(row.Pricing.Output - curated.Output) < PricingConstants.F64Epsilon)
            {
                row.Pricing.LongContext = curated.LongContext;
                if (curated.Schedule != null && RowFunctions.ScheduleFor(curated.Schedule) is { } schedule)
                {
                    row.Schedule = schedule;
                }
            }
        }
        ClearFindCache();
    }
}
