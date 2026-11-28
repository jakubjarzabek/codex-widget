namespace CodexUsage.Pricing;

// Port of overrides.rs: Base
internal sealed class OverrideBase
{
    public Row? Authority { get; init; }
    public int? Override { get; init; }
}

// Port of overrides.rs: OverrideRow
internal sealed class OverrideRow
{
    public string Key { get; init; } = "";
    public string Identity { get; init; } = "";
    public OverrideBase? Base { get; set; }
    public List<PricingOverride> Patches { get; } = [];
    public OnceCell<Row> Authoritative { get; } = new();
    public OnceCell<Row> Row { get; } = new();
}

// Port of overrides.rs: Overrides (user pricing overrides from the ccusage config)
internal sealed class Overrides
{
    private readonly Dictionary<string, int> _byIdentity = new(StringComparer.Ordinal);
    // Port of rows.rs: FoldedIndexes for the override keys (key with an uppercase letter -> folded identity -> ids)
    private readonly Dictionary<string, List<int>> _folded = new(StringComparer.Ordinal);
    internal List<OverrideRow> Rows { get; } = [];

    // Port of overrides.rs: Overrides::is_empty
    public bool IsEmpty => Rows.Count == 0;

    // Port of overrides.rs: Overrides::identity_id
    public int? IdentityId(Name name) => IdIdentity(name, false) ?? IdIdentity(name, true);

    private int? ExactId(string identity) => _byIdentity.TryGetValue(identity, out int id) ? id : null;

    // Port of overrides.rs: Overrides::id_identity
    private int? IdIdentity(Name name, bool fold)
    {
        string identity = name.Identity;
        if (!fold)
        {
            return ExactId(identity);
        }
        identity = PricingRows.FoldCase(identity);
        var candidates = new List<int>();
        if (ExactId(identity) is { } exact)
        {
            candidates.Add(exact);
        }
        if (_folded.TryGetValue(identity, out List<int>? folded))
        {
            candidates.AddRange(folded);
        }
        int? best = null;
        foreach (int id in candidates)
        {
            if (best is not { } current || PricingRows.IdentityOrder(name, Rows[id].Key, Rows[current].Key, true) < 0)
            {
                best = id;
            }
        }
        return best;
    }

    // Port of overrides.rs: Overrides::resolved
    public RowMatch? Resolved(int id)
    {
        if (id < 0 || id >= Rows.Count)
        {
            return null;
        }
        OverrideRow slot = Rows[id];
        if (slot.Row.TryGet(out Row? row) && row != null)
        {
            return new RowMatch(id, row);
        }
        if (slot.Authoritative.TryGet(out Row? authoritative) && authoritative != null)
        {
            return new RowMatch(id, authoritative);
        }
        return null;
    }

    // Port of overrides.rs: Overrides::label_id
    public (int Id, bool Folded)? LabelId(string label)
    {
        if (IsEmpty)
        {
            return null;
        }
        foreach (bool fold in new[] { false, true })
        {
            if (LabelIdWithCase(label, fold) is { } id)
            {
                return (id, fold);
            }
        }
        return null;
    }

    // Port of overrides.rs: Overrides::label_id_with_case
    private int? LabelIdWithCase(string label, bool fold)
    {
        Name name = Name.From(label);
        int? Lookup(Name candidate) => IdIdentity(candidate, fold);
        if (Lookup(name) is { } own)
        {
            return own;
        }
        string alias = ModelAliases.ResolveModelName(label);
        if (!string.Equals(alias, label, StringComparison.Ordinal) && Lookup(Name.From(alias)) is { } configured)
        {
            return configured;
        }
        foreach (Name suffix in name.Suffixes())
        {
            if (Lookup(suffix) is { } found)
            {
                return found;
            }
        }
        string model = PricingKeys.UnlabeledModel(label);
        return !string.Equals(model, label, StringComparison.Ordinal) ? LabelIdWithCase(model, fold) : null;
    }

    // Port of overrides.rs: Overrides::shadow
    public int? Shadow(RowMatch found)
    {
        if (IsEmpty)
        {
            return null;
        }
        Name name = Name.From(found.Key);
        string? vendor = found.Row.VendorIdOrNull();
        if (ShadowIdentity(name.Identity, () => vendor?.Length) is { } direct)
        {
            return direct;
        }
        if (IdIdentity(name, true) is { } folded)
        {
            return folded;
        }
        return vendor != null ? IdIdentity(Name.From(vendor), true) : null;
    }

    // Port of overrides.rs: Overrides::shadow_identity
    public int? ShadowIdentity(string identity, Func<int?> vendorLen)
    {
        if (ExactId(identity) is { } exact)
        {
            return exact;
        }
        // NOTE(2026-11-21, #2465): normalization swaps ASCII bytes one for one, so the vendor id uses the same suffix offset.
        return vendorLen() is { } length && length <= identity.Length ? ExactId(identity.Substring(identity.Length - length)) : null;
    }

    // Port of overrides.rs: Overrides::published_tier
    public LongContext? PublishedTier(PricingRows? secondary, int id)
    {
        if (id < 0 || id >= Rows.Count)
        {
            return null;
        }
        OverrideRow slot = Rows[id];
        while (slot.Base?.Override is { } dependency)
        {
            if (dependency < 0 || dependency >= Rows.Count)
            {
                return null;
            }
            slot = Rows[dependency];
        }
        Row? row = slot.Base?.Authority;
        if (row == null)
        {
            if (slot.Base != null)
            {
                return null;
            }
            row = PricingMap.SecondaryBase(secondary, slot.Key);
            if (row == null)
            {
                return null;
            }
        }
        return row.Pricing.LongContext;
    }

    // Port of overrides.rs: Overrides::has_authoritative_base
    public bool? HasAuthoritativeBase(int id)
    {
        if (id < 0 || id >= Rows.Count)
        {
            return null;
        }
        OverrideBase? baseValue = Rows[id].Base;
        while (baseValue?.Override is { } dependency)
        {
            if (dependency < 0 || dependency >= Rows.Count)
            {
                return null;
            }
            baseValue = Rows[dependency].Base;
        }
        return baseValue != null;
    }

    // Port of overrides.rs: Overrides::in_cycle
    public bool InCycle(int id)
    {
        int current = id;
        for (int step = 0; step < Rows.Count; step++)
        {
            if (current < 0 || current >= Rows.Count || Rows[current].Base?.Override is not { } next)
            {
                return false;
            }
            if (next == id)
            {
                return true;
            }
            current = next;
        }
        return false;
    }

    // Used while building (Port of overrides.rs: apply_override_list)
    internal int AddPatch(string key, PricingOverride value)
    {
        string identity = PricingKeys.NormalizedPricingKey(key);
        if (!_byIdentity.TryGetValue(identity, out int id))
        {
            id = Rows.Count;
            _byIdentity[identity] = id;
            Rows.Add(new OverrideRow { Key = key, Identity = identity });
        }
        Rows[id].Patches.Add(value);
        return id;
    }

    internal void BuildFoldedIndex()
    {
        for (int id = 0; id < Rows.Count; id++)
        {
            string key = Rows[id].Key;
            if (PricingRows.HasUppercase(key))
            {
                string folded = PricingRows.FoldedIdentity(key);
                if (!_folded.TryGetValue(folded, out List<int>? list))
                {
                    list = [];
                    _folded[folded] = list;
                }
                list.Add(id);
            }
        }
    }
}
