namespace CodexUsage.Pricing;

// Port of row.rs: Source
internal enum Source
{
    Override,
    LiteLlm,
    Curated,
    ModelsDev,
}

// Port of row.rs: Scope
internal enum Scope
{
    Direct,
    Hosted,
}

// Port of row.rs: PublishedRates
internal readonly record struct PublishedRates(
    double FastMultiplier,
    double UltrafastMultiplier,
    double FlexMultiplier,
    CacheDefaults CacheDefaults);

// Port of row.rs: Published (Known | ByKey)
internal sealed class Published
{
    private readonly PublishedRates? _known;
    private readonly PublishedSpeed _speed;
    private readonly CacheDefaults? _cacheFallback;
    private PublishedRates? _resolved;

    private Published(PublishedRates? known, PublishedSpeed speed, CacheDefaults? cacheFallback, PublishedRates? resolved)
    {
        _known = known;
        _speed = speed;
        _cacheFallback = cacheFallback;
        _resolved = resolved;
    }

    public static Published Known(PublishedRates rates) => new(rates, default, null, null);

    public static Published ByKey(PublishedSpeed speed, CacheDefaults cacheFallback) => new(null, speed, cacheFallback, null);

    // Port of row.rs: RowPricing::rates (the `published` match)
    internal PublishedRates Resolve(string key)
    {
        if (_known is { } known)
        {
            return known;
        }
        if (_resolved is { } resolved)
        {
            return resolved;
        }
        PublishedSpeed speed = _speed.Or(SpeedMultipliers.Get().ForModel(key));
        var value = new PublishedRates(
            speed.Fast ?? 1.0,
            speed.Ultrafast ?? 1.0,
            speed.Flex ?? 1.0,
            RowFunctions.ModelCacheDefaults(key) ?? _cacheFallback!);
        _resolved = value;
        return value;
    }

    // Rust derives Clone; a cloned OnceLock keeps its value.
    internal Published Clone() => new(_known, _speed, _cacheFallback, _resolved);
}

// Port of row.rs: RowPricing
internal sealed class RowPricing
{
    public double Input { get; set; }
    public double Output { get; set; }
    public double? CacheCreate { get; set; }
    public double? CacheRead { get; set; }
    public double? CacheCreate1h { get; set; }
    public LongContext? LongContext { get; set; }
    public Published Published { get; set; } = null!;
    public int ExplicitFields { get; set; }

    // Port of row.rs: From<Pricing> for RowPricing
    public static RowPricing From(Pricing rates) => WithPublished(
        rates,
        Published.Known(new PublishedRates(
            rates.FastMultiplier,
            rates.UltrafastMultiplier,
            rates.FlexMultiplier,
            rates.CacheDefaults)));

    // NOTE(2026-11-20, #2342): Derive speed multipliers and cache defaults from the key when a row is first priced, not while loading.
    // Port of row.rs: RowPricing::by_key
    public static RowPricing ByKey(Pricing rates, PublishedSpeed speed, CacheDefaults cacheFallback) =>
        WithPublished(rates, Published.ByKey(speed, cacheFallback));

    // Port of row.rs: RowPricing::with_published
    private static RowPricing WithPublished(Pricing rates, Published published) => new()
    {
        Input = rates.Input,
        Output = rates.Output,
        CacheCreate = rates.CacheCreate,
        CacheRead = rates.CacheRead,
        CacheCreate1h = rates.CacheCreate1h,
        LongContext = rates.LongContext,
        Published = published,
        ExplicitFields = rates.ExplicitFields,
    };

    // Port of row.rs: RowPricing::rates
    public Pricing Rates(string key)
    {
        PublishedRates published = Published.Resolve(key);
        return new Pricing
        {
            Estimated = false,
            Input = Input,
            Output = Output,
            CacheCreate = CacheCreate,
            CacheRead = CacheRead,
            CacheCreate1h = CacheCreate1h,
            LongContext = LongContext,
            FastMultiplier = published.FastMultiplier,
            UltrafastMultiplier = published.UltrafastMultiplier,
            FlexMultiplier = published.FlexMultiplier,
            CacheDefaults = published.CacheDefaults,
            ExplicitFields = ExplicitFields,
            FlatLongContextInFastMode = false,
        };
    }

    public RowPricing Clone()
    {
        var copy = (RowPricing)MemberwiseClone();
        copy.Published = Published.Clone();
        return copy;
    }
}

// Port of row.rs: Row
internal sealed class Row
{
    public string Key { get; set; } = "";
    public RowPricing Pricing { get; set; } = RowPricing.From(CodexUsage.Pricing.Pricing.Empty);
    public Source Source { get; set; } = Source.LiteLlm;
    public PricingSchedule? Schedule { get; set; }
    public ulong? ContextLimit { get; set; }
    public bool ExactOnly { get; set; }
    public bool WholeRequestTiers { get; set; }
    public Scope Scope { get; set; } = Scope.Hosted;

    // Rust NonZeroUsize: 1-based offset of the vendor id within the key (null = None).
    public int? VendorStart { get; set; }
    public byte? Host { get; set; }

    public Row Clone()
    {
        var copy = (Row)MemberwiseClone();
        copy.Pricing = Pricing.Clone();
        return copy;
    }

    // Port of row.rs: Row::rates
    public Pricing Rates() => Pricing.Rates(Key);

    // Port of row.rs: Row::is_free
    public bool IsFree() => Source != Source.Override && Pricing.Input == 0.0 && Pricing.Output == 0.0;

    // Port of row.rs: Row::vendor_id
    public string? VendorIdOrNull()
    {
        if (VendorStart is not { } start)
        {
            return null;
        }
        int offset = start - 1;
        return offset <= Key.Length ? Key.Substring(offset) : null;
    }

    // Port of row.rs: Row::is_bare_hosted
    public bool IsBareHosted(string key) => Scope == Scope.Hosted && !key.Contains('/');

    // Port of row.rs: Row::is_bedrock
    public bool IsBedrock()
    {
        if (Host == PricingData.BedrockHost)
        {
            return true;
        }
        if (Scope != Scope.Hosted)
        {
            return false;
        }
        int slash = Key.IndexOf('/');
        if (slash < 0)
        {
            return false;
        }
        string prefix = Key.Substring(0, slash);
        return prefix == "bedrock_mantle"
            || (RowFunctions.HostListing(prefix) is { } listing && listing.Index == PricingData.BedrockHost);
    }
}

// Port of row.rs: free functions
internal static class RowFunctions
{
    // Port of row.rs: vendor_id
    public static string VendorId(string key, string provider)
    {
        if (key.StartsWith(provider, StringComparison.Ordinal)
            && key.Length > provider.Length
            && key[provider.Length] == '/')
        {
            return key.Substring(provider.Length + 1);
        }
        return key;
    }

    // Port of row.rs: row_scope
    public static (Scope Scope, string? VendorId) RowScope(string key, string provider, IReadOnlyList<string> direct)
    {
        foreach (string id in direct)
        {
            if (string.Equals(id, provider, StringComparison.Ordinal))
            {
                return (Scope.Direct, VendorId(key, provider));
            }
        }
        return (Scope.Hosted, null);
    }

    // Port of row.rs: host_listing
    public static (byte Index, HostListing Listing)? HostListing(string segment) =>
        FindHostListing(segment, listing => listing.Spellings);

    // Port of row.rs: same_host_spelling
    public static bool SameHostSpelling(string left, string right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }
        for (int i = 0; i < left.Length; i++)
        {
            char l = left[i];
            char r = right[i];
            if (!(EqIgnoreAsciiCase(l, r) || (l == '-' && r == '_') || (l == '_' && r == '-')))
            {
                return false;
            }
        }
        return true;
    }

    private static bool EqIgnoreAsciiCase(char a, char b) => ToAsciiLower(a) == ToAsciiLower(b);

    private static char ToAsciiLower(char c) => c >= 'A' && c <= 'Z' ? (char)(c + 32) : c;

    // Port of row.rs: u8::eq_ignore_ascii_case over a whole string
    internal static bool EqIgnoreAsciiCase(string a, string b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            if (!EqIgnoreAsciiCase(a[i], b[i]))
            {
                return false;
            }
        }
        return true;
    }

    // Port of row.rs: find_host_listing
    private static (byte Index, HostListing Listing)? FindHostListing(string segment, Func<HostListing, string[]> spellings)
    {
        for (int i = 0; i < PricingData.Hosts.Length; i++)
        {
            HostListing listing = PricingData.Hosts[i];
            foreach (string spelling in spellings(listing))
            {
                if (SameHostSpelling(segment, spelling))
                {
                    return ((byte)i, listing);
                }
            }
        }
        return null;
    }

    // Port of row.rs: is_host_segment
    public static bool IsHostSegment(string segment)
    {
        LiteLlmSources? sources = EmbeddedSources.LiteLlmSources();
        return !(sources != null && sources.DirectProviders.Any(id => string.Equals(id, segment, StringComparison.Ordinal)));
    }

    // Port of row.rs: host_of_model_id
    public static (byte Index, HostListing Listing)? HostOfModelId(string model)
    {
        int dot = model.IndexOf('.');
        if (dot < 0)
        {
            return null;
        }
        return FindHostListing(model.Substring(0, dot), listing => listing.ModelIdWords);
    }

    // Port of row.rs: bare_host
    public static byte? BareHost(string key, string provider)
    {
        if (key.Contains('/'))
        {
            return null;
        }
        for (int i = 0; i < PricingData.Hosts.Length; i++)
        {
            if (PricingData.Hosts[i].BareProviders.Contains(provider))
            {
                return (byte)i;
            }
        }
        return null;
    }

    // Port of row.rs: vendor_start (always >= 1, so never None)
    public static int VendorStart(string key, string vendorId) => key.Length - vendorId.Length + 1;

    // Port of row.rs: whole_request_threshold
    public static ulong? WholeRequestThreshold(string model)
    {
        string last = PricingKeys.LastSegment(model);
        var parts = new List<string> { last };
        for (int i = 0; i < last.Length; i++)
        {
            if (last[i] == '.' || last[i] == '@')
            {
                parts.Add(last.Substring(i + 1));
            }
        }
        foreach (string part in parts)
        {
            foreach (WholeRequestVendor vendor in PricingData.WholeRequestLongContextVendors)
            {
                foreach (string family in vendor.ModelFamilies)
                {
                    if (part.Length > family.Length
                        && EqIgnoreAsciiCase(part.Substring(0, family.Length), family))
                    {
                        char rest = part[family.Length];
                        if (rest == '-' || rest == '.' || rest == '@')
                        {
                            return vendor.Threshold;
                        }
                    }
                }
            }
        }
        return null;
    }

    // Port of row.rs: whole_request_override_model
    public static bool WholeRequestOverrideModel(string model)
    {
        if (WholeRequestThreshold(model).HasValue)
        {
            return true;
        }
        int slash = model.LastIndexOf('/');
        if (slash < 0)
        {
            return false;
        }
        string ns = PricingKeys.LastSegment(model.Substring(0, slash));
        return PricingData.WholeRequestLongContextVendors.Any(vendor => vendor.Namespaces.Contains(ns));
    }

    // Port of row.rs: cache_defaults
    public static CacheDefaults CacheDefaults(string model, string? provider) =>
        ModelCacheDefaults(model) ?? ProviderCacheDefaults(provider);

    // Port of row.rs: model_cache_defaults
    internal static CacheDefaults? ModelCacheDefaults(string model)
    {
        (int Len, CacheDefaults Defaults)? best = null;
        foreach (string part in model.Split('/'))
        {
            var suffixes = new List<string> { part };
            for (int i = 0; i < part.Length; i++)
            {
                if (part[i] == '.')
                {
                    suffixes.Add(part.Substring(i + 1));
                }
            }
            foreach (string raw in suffixes)
            {
                string suffix = PricingKeys.NormalizedPricingKey(raw);
                (int Len, CacheDefaults Defaults)? found = null;
                foreach ((string prefix, CacheDefaults defaults) in PricingData.CacheDefaultsBySegmentPrefix)
                {
                    if (suffix.Length >= prefix.Length && EqIgnoreAsciiCase(suffix.Substring(0, prefix.Length), prefix))
                    {
                        found = (prefix.Length, defaults);
                        break;
                    }
                }
                if (found == null)
                {
                    foreach ((string key, CacheDefaults defaults) in PricingData.CacheDefaultsBySegment)
                    {
                        if (EqIgnoreAsciiCase(suffix, key))
                        {
                            found = (key.Length, defaults);
                            break;
                        }
                    }
                }
                if (found is not { } candidate)
                {
                    continue;
                }
                // min_by: left.write_x.total_cmp(right.write_x).then_with(|| right_len.cmp(left_len)); first minimum wins.
                if (best is not { } current)
                {
                    best = candidate;
                }
                else
                {
                    int order = PricingConstants.TotalCmp(candidate.Defaults.WriteX, current.Defaults.WriteX);
                    if (order == 0)
                    {
                        order = current.Len.CompareTo(candidate.Len);
                    }
                    if (order < 0)
                    {
                        best = candidate;
                    }
                }
            }
        }
        return best?.Defaults;
    }

    // Port of row.rs: provider_cache_defaults
    public static CacheDefaults ProviderCacheDefaults(string? provider)
    {
        foreach ((string key, CacheDefaults defaults) in PricingData.CacheDefaultsByProvider)
        {
            if (provider != null && string.Equals(key, provider, StringComparison.Ordinal))
            {
                return defaults;
            }
        }
        // NOTE(2026-11-20, #2258): No vendor documents rates for an unidentified model; Anthropic's multipliers are the estimate.
        return PricingData.WritesSurcharged;
    }

    // Port of row.rs: schedule_for
    public static PricingSchedule? ScheduleFor(string model)
    {
        string identity = PricingKeys.NormalizedPricingKey(model);
        foreach ((string id, PricingSchedule schedule) in PricingData.Schedules)
        {
            if (string.Equals(id, identity, StringComparison.Ordinal))
            {
                return schedule;
            }
        }
        return null;
    }
}

// Port of row.rs: Entries
internal sealed class Entries
{
    public List<Row> Rows { get; private set; } = [];
    private Dictionary<string, int> _literal = new(StringComparer.Ordinal);

    // Rust derives Clone.
    public Entries Clone() => new()
    {
        Rows = Rows.Select(row => row.Clone()).ToList(),
        _literal = new Dictionary<string, int>(_literal, StringComparer.Ordinal),
    };

    // Rows sorted by key (the order the embedded table stores them in), as a new Entries.
    public Entries SortedByKey()
    {
        var sorted = new Entries();
        foreach (Row row in Rows.OrderBy(row => row.Key, StringComparer.Ordinal))
        {
            sorted.AppendRow(row);
        }
        return sorted;
    }

    // Port of row.rs: Entries::id
    public int? Id(string key) => _literal.TryGetValue(key, out int id) ? id : null;

    // Port of row.rs: Entries::get
    public Row? Get(string key) => Id(key) is { } id && id < Rows.Count ? Rows[id] : null;

    // Port of row.rs: Entries::insert
    public void Insert(string key, Row row)
    {
        if (Id(key) is { } id && id < Rows.Count)
        {
            row.Key = Rows[id].Key;
            Rows[id] = row;
        }
        else
        {
            Append(key, row);
        }
    }

    // Port of row.rs: Entries::get_or_insert
    public Row? GetOrInsert(string key, Func<Row> create)
    {
        if (Id(key) is { } id)
        {
            return id < Rows.Count ? Rows[id] : null;
        }
        return Append(key, create());
    }

    // Port of row.rs: Entries::append
    private Row Append(string key, Row row)
    {
        row.Key = key;
        return AppendRow(row);
    }

    // Port of row.rs: Entries::append_row
    public Row AppendRow(Row row)
    {
        _literal[row.Key] = Rows.Count;
        Rows.Add(row);
        return row;
    }

    // Port of row.rs: Entries::remove
    public void Remove(string key)
    {
        if (_literal.Remove(key, out int id))
        {
            // Vec::swap_remove
            int last = Rows.Count - 1;
            Rows[id] = Rows[last];
            Rows.RemoveAt(last);
            if (id < Rows.Count)
            {
                _literal[Rows[id].Key] = id;
            }
        }
    }
}
