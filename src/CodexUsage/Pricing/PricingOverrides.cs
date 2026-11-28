using System.Globalization;
using System.Text;

namespace CodexUsage.Pricing;

// Port of overrides.rs (PricingMap half) and of the override parts of pricing.rs.
internal sealed partial class PricingMap
{
    // Port of pricing.rs: PricingMap::override_shadows
    private OnceCell<HashSet<int>> _overrideShadows = new();

    // Derived maps by override content (the widget calls WithUserOverrides on every refresh).
    private readonly Dictionary<string, PricingMap> _derived = new(StringComparer.Ordinal);
    private const int MaxDerivedMaps = 8;

    // Port of pricing.rs: PricingMap::with_user_overrides: a new map sharing this map's base rows plus the overrides.
    // The result is memoised per base map and override content, so repeated refreshes with the same config are cheap.
    public PricingMap WithUserOverrides(IEnumerable<KeyValuePair<string, PricingOverride>> overrides)
    {
        List<KeyValuePair<string, PricingOverride>> values = overrides.ToList();
        if (values.Count == 0)
        {
            return WithUserOverrides();
        }
        string signature = Signature(values);
        lock (_derived)
        {
            if (_derived.TryGetValue(signature, out PricingMap? cached))
            {
                return cached;
            }
            PricingMap map = WithUserOverrides();
            map.ApplyOverrides(values);
            if (_derived.Count >= MaxDerivedMaps)
            {
                _derived.Clear();
            }
            _derived[signature] = map;
            return map;
        }
    }

    private static string Signature(List<KeyValuePair<string, PricingOverride>> values)
    {
        var builder = new StringBuilder();
        foreach (KeyValuePair<string, PricingOverride> pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            PricingOverride value = pair.Value;
            builder.Append(pair.Key.Length).Append(':').Append(pair.Key);
            foreach (object? field in new object?[]
            {
                value.InputCostPerToken, value.OutputCostPerToken, value.CacheCreationInputTokenCost,
                value.CacheCreationInputTokenCostAbove1hr, value.CacheReadInputTokenCost, value.InputCostPerTokenAbove200kTokens,
                value.OutputCostPerTokenAbove200kTokens, value.CacheCreationInputTokenCostAbove200kTokens,
                value.CacheReadInputTokenCostAbove200kTokens, value.MaxInputTokens, value.FastMultiplier, value.FlexMultiplier,
            })
            {
                builder.Append('|').Append(field switch
                {
                    null => "-",
                    double d => BitConverter.DoubleToInt64Bits(d).ToString(CultureInfo.InvariantCulture),
                    ulong u => u.ToString(CultureInfo.InvariantCulture),
                    _ => field.ToString(),
                });
            }
            builder.Append(';');
        }
        return builder.ToString();
    }

    // Port of overrides.rs: PricingMap::apply_overrides / apply_override_list
    internal void ApplyOverrides(IEnumerable<KeyValuePair<string, PricingOverride>> overrides) =>
        ApplyOverrides(overrides.ToList());

    private void ApplyOverrides(List<KeyValuePair<string, PricingOverride>> values)
    {
        if (values.Count == 0)
        {
            return;
        }
        var overrides = new Overrides();
        foreach (KeyValuePair<string, PricingOverride> pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            overrides.AddPatch(pair.Key, pair.Value);
        }
        overrides.BuildFoldedIndex();
        for (int id = 0; id < overrides.Rows.Count; id++)
        {
            overrides.Rows[id].Base = OverrideBaseFor(id, overrides.Rows[id].Key, overrides);
        }
        List<int> inCycle = Enumerable.Range(0, overrides.Rows.Count).Where(overrides.InCycle).ToList();
        foreach (int id in inCycle)
        {
            overrides.Rows[id].Base = OverrideBaseFor(id, overrides.Rows[id].Key, null);
        }
        Overrides = overrides;
        ClearFindCache();
    }

    // Port of overrides.rs: PricingMap::override_base
    private OverrideBase? OverrideBaseFor(int id, string key, Overrides? overrides)
    {
        foreach (bool fold in new[] { false, true })
        {
            OverrideBase? found = PricingKeys.WithNames(key, raw =>
            {
                Name name = Name.From(raw);
                if (!fold && !string.Equals(raw, key, StringComparison.Ordinal)
                    && overrides?.IdentityId(name) is { } dependency && dependency != id)
                {
                    return new OverrideBase { Override = dependency };
                }
                return Rows.AuthoritativeBase(name, fold) is { } authority
                    ? new OverrideBase { Authority = authority.Row.Clone() }
                    : null;
            });
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    // Port of overrides.rs: PricingMap::resolve_override
    internal RowMatch? ResolveOverride(int id, Func<PricingRows?> modelsDev, bool needsFuzzyFlag)
    {
        if (id < 0 || id >= Overrides.Rows.Count)
        {
            return null;
        }
        OverrideRow slot = Overrides.Rows[id];
        if (slot.Row.TryGet(out Row? existing))
        {
            return existing != null ? new RowMatch(id, existing) : null;
        }
        if (Overrides.HasAuthoritativeBase(id) is not { } hasBase)
        {
            return null;
        }
        bool selectCatalogue = needsFuzzyFlag || !hasBase;
        OnceCell<Row> cell = selectCatalogue ? slot.Row : slot.Authoritative;
        Row? row = cell.GetOrInit(() =>
        {
            PricingRows? secondary = selectCatalogue ? modelsDev() : null;
            bool exactOnly = secondary != null && secondary.ContainsExactOnlyIdentity(slot.Key, slot.Identity);
            if (slot.Authoritative.TryGet(out Row? authority) && authority != null)
            {
                Row copy = authority.Clone();
                copy.ExactOnly = exactOnly;
                return copy;
            }
            Row? baseRow;
            if (slot.Base?.Authority is { } authorityRow)
            {
                baseRow = authorityRow;
            }
            else if (slot.Base?.Override is { } dependency)
            {
                RowMatch? resolved = ResolveOverride(dependency, modelsDev, false);
                if (resolved == null)
                {
                    return null;
                }
                baseRow = resolved.Value.Row;
            }
            else
            {
                baseRow = SecondaryBase(secondary, slot.Key);
            }
            Pricing pricing = baseRow != null ? baseRow.Rates() : UncatalogedPricing(slot.Key);
            ulong? contextLimit = baseRow?.ContextLimit;
            bool wholeRequestTiers = baseRow?.WholeRequestTiers ?? false;
            LongContext? inheritedTier = pricing.LongContext;
            if (slot.Base == null)
            {
                pricing = pricing with { LongContext = null };
            }
            int explicitFields = pricing.ExplicitLongRateFields();
            foreach (PricingOverride patch in slot.Patches)
            {
                pricing = pricing.ApplyOverride(patch);
                explicitFields |= pricing.ExplicitFields;
                contextLimit = patch.MaxInputTokens ?? contextLimit;
            }
            pricing = pricing with { ExplicitFields = explicitFields };
            if (pricing.ExplicitLongRateFields() != 0 && pricing.LongContext is { } tier)
            {
                string model = PricingKeys.UnlabeledModel(slot.Key);
                Row? catalogRow = baseRow
                    ?? PricingKeys.WithNames(model, name =>
                        Rows.Authoritative(Name.From(name), true, false, match => match) is { } found ? found.Row : null)
                    ?? SecondaryBase(secondary, model);
                LongContext? publishedTier = inheritedTier;
                if (publishedTier == null)
                {
                    publishedTier = slot.Base?.Override is { } parent
                        ? Overrides.PublishedTier(secondary, parent)
                        : catalogRow?.Pricing.LongContext;
                }
                if (publishedTier is { } published)
                {
                    tier = tier with { Threshold = published.Threshold, Mode = published.Mode };
                }
                wholeRequestTiers = wholeRequestTiers
                    || (catalogRow?.WholeRequestTiers ?? false)
                    || PricingKeys.WithNamesValue(model, name => RowFunctions.WholeRequestOverrideModel(name) ? (bool?)true : null).HasValue;
                if (wholeRequestTiers)
                {
                    tier = tier with { Mode = LongContextMode.WholeRequest };
                }
                pricing = pricing with { LongContext = tier };
            }
            pricing = pricing.ReplaceTierWithExplicitRates();
            if (pricing.LongContext is { } kept && kept.Rates.Marginal() == null)
            {
                pricing = pricing with { LongContext = null };
            }
            return new Row
            {
                Key = slot.Key,
                Source = Source.Override,
                Scope = Scope.Direct,
                VendorStart = RowFunctions.VendorStart(slot.Key, slot.Key),
                Host = null,
                ExactOnly = exactOnly,
                WholeRequestTiers = wholeRequestTiers,
                Schedule = slot.Base != null ? baseRow?.Schedule : null,
                ContextLimit = contextLimit,
                Pricing = RowPricing.From(pricing),
            };
        });
        return row != null ? new RowMatch(id, row) : null;
    }

    // Port of overrides.rs: secondary_base
    internal static Row? SecondaryBase(PricingRows? rows, string key)
    {
        if (rows == null)
        {
            return null;
        }
        foreach (bool fold in new[] { false, true })
        {
            Row? found = PricingKeys.WithNames(key, name => rows.ExactBase(Name.From(name), fold) is { } match ? match.Row : null);
            if (found != null)
            {
                return found;
            }
        }
        return null;
    }

    // Port of overrides.rs: uncataloged_pricing
    private static Pricing UncatalogedPricing(string key)
    {
        SpeedMultipliers speed = SpeedMultipliers.Get();
        string alias = ModelAliases.ResolveModelName(key);
        return speed.ForModel(key).Or(speed.ForModel(alias)).AppliedTo(Pricing.Empty with
        {
            CacheDefaults = RowFunctions.CacheDefaults(PricingKeys.UnlabeledModel(key), null),
        });
    }

    // Port of resolve.rs: PricingMap::has_user_override
    public bool HasUserOverride(string model) => Overrides.LabelId(model) != null;

    // Port of pricing.rs: override_shadows (the set of override ids shadowing a base row)
    private HashSet<int> OverrideShadows() => _overrideShadows.GetOrInit(() =>
    {
        var shadowed = new HashSet<int>();
        foreach ((int id, string key) in Rows.Keys())
        {
            if (Overrides.ShadowIdentity(PricingKeys.NormalizedPricingKey(key), () => Rows.VendorId(id)?.Length) is { } shadow)
            {
                shadowed.Add(shadow);
            }
        }
        return shadowed;
    })!;

    private void ResetOverrideShadows() => _overrideShadows = new OnceCell<HashSet<int>>();
}
