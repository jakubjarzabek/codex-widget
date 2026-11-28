using System.Text;

namespace CodexUsage.Pricing;

// Port of rows.rs: Lookup
internal enum Lookup
{
    Pricing,
    DirectPricing,
    Context,
    Paid,
}

internal static class LookupExtensions
{
    // Port of rows.rs: Lookup::includes
    public static bool Includes(this Lookup lookup, Row row) => lookup switch
    {
        Lookup.Pricing => true,
        Lookup.DirectPricing => !row.IsBedrock(),
        Lookup.Context => row.ContextLimit.HasValue,
        Lookup.Paid => !row.IsFree(),
        _ => throw new ArgumentOutOfRangeException(nameof(lookup)),
    };
}

// Port of rows.rs: RowMatch
internal readonly record struct RowMatch(int Id, Row Row)
{
    public string Key => Row.Key;
}

// Port of cache.rs: Name (the candidate-cache backed identity variants collapse into a plain pair;
// the cache is a pure optimisation, Phase 3 may add it back).
internal readonly record struct Name(string Raw, string Identity)
{
    // Port of cache.rs: Name::new + normalized
    public static Name From(string text) => new(text, PricingKeys.NormalizedPricingKey(text));

    // Port of cache.rs: Name::suffixes
    public IEnumerable<Name> Suffixes()
    {
        string identity = Identity;
        for (int offset = 0; offset < Raw.Length; offset++)
        {
            if (Raw[offset] != '/')
            {
                continue;
            }
            string raw = Raw.Substring(offset + 1);
            int slash = identity.IndexOf('/');
            if (slash < 0)
            {
                yield break;
            }
            identity = identity.Substring(slash + 1);
            yield return new Name(raw, identity);
        }
    }
}

// Port of rows.rs: Index
internal enum RowIndex
{
    Identity = 0,
    VendorId = 1,
    BareHosted = 2,
}

// Port of secondary_index.rs: SecondaryIndex (bloom filter over the folded key suffixes of a deferred catalogue).
// The Rust hashes UTF-8 bytes; so does this port.
internal sealed class SecondaryIndex
{
    private const int FilterBytes = 8192;
    internal const int IndexBytes = FilterBytes + 1;

    private readonly byte[] _bytes;

    private SecondaryIndex(byte[] bytes) => _bytes = bytes;

    // Port of secondary_index.rs: SecondaryIndex::encode (+ new)
    public static SecondaryIndex Encode(IEnumerable<string> keys)
    {
        var index = new byte[IndexBytes];
        foreach (string key in keys)
        {
            if (key.Length == 0)
            {
                index[FilterBytes] |= 1;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(key);
            // NOTE(2026-11-21, #2465): index every qualified suffix so a negative result can safely skip the inflate.
            foreach (int start in QualifierBoundaries(bytes))
            {
                foreach (int bit in Bits(bytes, start))
                {
                    index[bit / 8] |= (byte)(1 << (bit % 8));
                }
            }
        }
        return new SecondaryIndex(index);
    }

    // Port of secondary_index.rs: SecondaryIndex::may_contain
    public bool MayContain(string key) => MayContain(Encoding.UTF8.GetBytes(key), 0, -1);

    private bool MayContain(byte[] bytes, int start, int end)
    {
        foreach (int bit in Bits(bytes, start, end))
        {
            if ((_bytes[bit / 8] & (1 << (bit % 8))) == 0)
            {
                return false;
            }
        }
        return true;
    }

    // Port of secondary_index.rs: SecondaryIndex::may_match_fuzzy
    public bool MayMatchFuzzy(string key)
    {
        if (_bytes[FilterBytes] != 0)
        {
            return true;
        }
        byte[] bytes = Encoding.UTF8.GetBytes(key);
        foreach (int start in QualifierBoundaries(bytes))
        {
            if (MayContain(bytes, start, -1))
            {
                return true;
            }
            // suffix.char_indices().skip(1).filter(starts_price_neutral_suffix(byte at end)).any(may_contain(suffix[..end]))
            for (int end = start + 1; end < bytes.Length; end++)
            {
                if (IsContinuation(bytes[end]))
                {
                    continue;
                }
                if (PricingKeys.StartsPriceNeutralSuffix((char)bytes[end]) && bytes[end] < 0x80 && MayContain(bytes, start, end))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsContinuation(byte value) => (value & 0xC0) == 0x80;

    // Port of secondary_index.rs: qualifier_boundaries
    private static IEnumerable<int> QualifierBoundaries(byte[] key)
    {
        yield return 0;
        // key.char_indices().map(start).skip(1).chain((!key.is_empty()).then_some(key.len())).filter(is_qualifier_end(key[start - 1]))
        for (int start = 1; start <= key.Length; start++)
        {
            if (start < key.Length && IsContinuation(key[start]))
            {
                continue;
            }
            byte previous = key[start - 1];
            if (previous >= 0x80 || PricingKeys.IsQualifierEnd((char)previous))
            {
                yield return start;
            }
        }
    }

    // Port of secondary_index.rs: bits (FNV-1a over folded_identity bytes)
    private static IEnumerable<int> Bits(byte[] bytes, int start, int end = -1)
    {
        if (end < 0)
        {
            end = bytes.Length;
        }
        ulong hash = 0xcbf29ce484222325UL;
        for (int i = start; i < end; i++)
        {
            byte b = bytes[i];
            byte folded = b == (byte)'.' || b == (byte)'@' ? (byte)'-' : (b >= (byte)'A' && b <= (byte)'Z' ? (byte)(b + 32) : b);
            hash = (hash ^ folded) * 0x100000001b3UL;
        }
        for (int index = 0; index < 4; index++)
        {
            yield return (int)((hash >> (16 * index)) & (FilterBytes * 8 - 1));
        }
    }
}

// Port of rows.rs: RowIndexes
internal sealed class RowIndexes
{
    public Dictionary<string, List<int>> ByIdentity { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<int>> ByVendorId { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<int>> BareHosted { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, List<int>> Sensitive(RowIndex index) => index switch
    {
        RowIndex.Identity => ByIdentity,
        RowIndex.VendorId => ByVendorId,
        _ => BareHosted,
    };
}

// Port of rows.rs: FoldedIndexes (as identity dictionaries instead of sorted id vectors; the Rust search
// returns the contiguous run of equal folded identities, which is the same id set)
internal sealed class FoldedIndexes
{
    public Dictionary<string, List<int>>[] Maps { get; } =
    [
        new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal),
    ];
}

// Port of rows.rs: PricingRows (live entries only; the Rust "embedded" table variants decode to the same
// rows in key order, so they are represented by sorted entries plus an optional SecondaryIndex)
internal sealed class PricingRows
{
    public Entries Entries { get; private set; } = new();

    // Set for the models.dev fallback catalogue (Rust: EmbeddedSource::Deferred).
    public SecondaryIndex? Secondary { get; set; }

    // A frozen instance is shared (Rust Arc); PricingMap clones it before mutating.
    public bool Frozen { get; set; }

    private readonly object _gate = new();
    private RowIndexes? _indexes;
    private FoldedIndexes? _folded;
    private Dictionary<string, int?>? _exactOnlyByIdentity;

    public PricingRows Clone() => new()
    {
        Entries = Entries.Clone(),
        Secondary = Secondary,
    };

    // Port of rows.rs: PricingRows::make_mutable (drops the derived indexes)
    public void MakeMutable()
    {
        lock (_gate)
        {
            _indexes = null;
            _folded = null;
            _exactOnlyByIdentity = null;
        }
    }

    // Replaces the entries with a copy sorted by key, as the embedded table stores them.
    // NOTE: ordinal UTF-16 order; Rust sorts by UTF-8 bytes (differs only for supplementary-plane characters).
    public void SortByKey()
    {
        Entries = Entries.SortedByKey();
        MakeMutable();
    }

    // Port of rows.rs: PricingRows::may_contain
    private bool MayContain(string key) => Secondary?.MayContain(key) ?? true;

    // Port of rows.rs: PricingRows::may_match_fuzzy
    public bool MayMatchFuzzy(string key) => Secondary?.MayMatchFuzzy(key) ?? true;

    // Port of rows.rs: PricingRows::get
    public Row? Get(string key)
    {
        if (!MayContain(key))
        {
            return null;
        }
        return RowAt(Entries.Id(key));
    }

    // Port of rows.rs: PricingRows::literal
    private RowMatch? Literal(string key, Lookup lookup)
    {
        int? id = Entries.Id(key);
        if (id is null)
        {
            return null;
        }
        RowMatch? found = At(id.Value);
        return found is { } match && lookup.Includes(match.Row) ? found : null;
    }

    // Port of rows.rs: PricingRows::at
    public RowMatch? At(int id) => RowAt(id) is { } row ? new RowMatch(id, row) : null;

    private Row? RowAt(int? id) => id is { } value && value >= 0 && value < Entries.Rows.Count ? Entries.Rows[value] : null;

    // Port of rows.rs: PricingRows::vendor_id
    public string? VendorId(int id) => Entries.Rows[id].VendorIdOrNull();

    public int Count => Entries.Rows.Count;

    // Port of rows.rs: PricingRows::matches
    public IEnumerable<RowMatch> Matches()
    {
        for (int id = 0; id < Entries.Rows.Count; id++)
        {
            yield return new RowMatch(id, Entries.Rows[id]);
        }
    }

    // Port of rows.rs: PricingRows::keys
    public IEnumerable<(int Id, string Key)> Keys()
    {
        for (int id = 0; id < Entries.Rows.Count; id++)
        {
            yield return (id, Entries.Rows[id].Key);
        }
    }

    // Port of rows.rs: Index::for_key
    internal static RowIndex IndexForKey(RowMatch found) =>
        found.Row.IsBareHosted(found.Key) ? RowIndex.BareHosted : RowIndex.Identity;

    // Port of rows.rs: Index::key
    private static string IndexKey(RowIndex index, RowMatch found) =>
        index == RowIndex.VendorId
            ? VendorLookupId(found) ?? throw new InvalidOperationException("vendor index contains vendor IDs")
            : found.Key;

    // Port of rows.rs: vendor_lookup_id
    internal static string? VendorLookupId(RowMatch found)
    {
        Row row = found.Row;
        string? id = row.Scope == Scope.Direct && row.IsFree()
            ? PricingKeys.LastSegment(found.Key)
            : row.VendorIdOrNull();
        return id != null && !string.Equals(id, found.Key, StringComparison.Ordinal) ? id : null;
    }

    // Port of rows.rs: has_uppercase
    internal static bool HasUppercase(string key)
    {
        foreach (char c in key)
        {
            if (c >= 'A' && c <= 'Z')
            {
                return true;
            }
        }
        return false;
    }

    // Port of rows.rs: fold_case
    internal static string FoldCase(string identity) => HasUppercase(identity) ? AsciiLower(identity) : identity;

    internal static string AsciiLower(string value)
    {
        var chars = value.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= 'A' && chars[i] <= 'Z')
            {
                chars[i] = (char)(chars[i] + 32);
            }
        }
        return new string(chars);
    }

    // Port of rows.rs: folded_identity (separators -> '-', ASCII lowercase)
    internal static string FoldedIdentity(string key)
    {
        var chars = key.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            chars[i] = PricingKeys.IsPricingKeySeparator(c) ? '-' : (c >= 'A' && c <= 'Z' ? (char)(c + 32) : c);
        }
        return new string(chars);
    }

    // Port of rows.rs: identity_order. Compare as (bool, key) with ordinal key order.
    internal static int IdentityOrder(Name name, string keyA, string keyB, bool fold)
    {
        bool a = fold && !PricingRowsHelpers.EqIgnoreAsciiCase(keyA, name.Raw);
        bool b = fold && !PricingRowsHelpers.EqIgnoreAsciiCase(keyB, name.Raw);
        int byBool = a.CompareTo(b);
        return byBool != 0 ? byBool : string.CompareOrdinal(keyA, keyB);
    }

    private RowIndexes Indexes()
    {
        lock (_gate)
        {
            if (_indexes is { } existing)
            {
                return existing;
            }
            var indexes = new RowIndexes();
            // NOTE(2026-11-21): a vendor id, a suffix of its key, normalizes to the same suffix of the normalized key.
            foreach (RowMatch found in Matches())
            {
                string identity = PricingKeys.NormalizedPricingKey(found.Key);
                Dictionary<string, List<int>> map = found.Row.IsBareHosted(found.Key) ? indexes.BareHosted : indexes.ByIdentity;
                Push(map, identity, found.Id);
                if (VendorLookupId(found) is { } id)
                {
                    Push(indexes.ByVendorId, identity.Substring(identity.Length - id.Length), found.Id);
                }
            }
            _indexes = indexes;
            return indexes;
        }
    }

    private FoldedIndexes Folded()
    {
        lock (_gate)
        {
            if (_folded is { } existing)
            {
                return existing;
            }
            // Port of rows.rs: FoldedIndexes::build
            var folded = new FoldedIndexes();
            foreach (RowMatch found in Matches())
            {
                if (HasUppercase(found.Key))
                {
                    Push(folded.Maps[(int)IndexForKey(found)], FoldedIdentity(found.Key), found.Id);
                }
                if (VendorLookupId(found) is { } id && HasUppercase(id))
                {
                    Push(folded.Maps[(int)RowIndex.VendorId], FoldedIdentity(id), found.Id);
                }
            }
            _folded = folded;
            return folded;
        }
    }

    private static void Push(Dictionary<string, List<int>> map, string key, int id)
    {
        if (!map.TryGetValue(key, out List<int>? list))
        {
            list = [];
            map[key] = list;
        }
        list.Add(id);
    }

    // Port of rows.rs: PricingRows::search_index
    private List<RowMatch> SearchIndex(string identity, RowIndex index, bool fold)
    {
        var result = new List<RowMatch>();
        RowIndexes indexes = Indexes();
        if (indexes.Sensitive(index).TryGetValue(identity, out List<int>? sensitive))
        {
            foreach (int id in sensitive)
            {
                if (At(id) is { } match)
                {
                    result.Add(match);
                }
            }
        }
        if (fold && Folded().Maps[(int)index].TryGetValue(identity, out List<int>? folded))
        {
            foreach (int id in folded)
            {
                if (At(id) is { } match)
                {
                    result.Add(match);
                }
            }
        }
        return result;
    }

    // Port of rows.rs: PricingRows::authoritative
    public RowMatch? Authoritative(Name name, bool hosted, bool fold, Func<RowMatch, RowMatch?> visible) =>
        AuthoritativeOnIndex(name, hosted, fold, visible);

    // Port of rows.rs: PricingRows::authoritative_base
    public RowMatch? AuthoritativeBase(Name name, bool fold)
    {
        if (!MayContain(name.Raw))
        {
            return null;
        }
        return AuthoritativeOnIndex(name, false, fold, match => match);
    }

    // Port of rows.rs: PricingRows::authoritative_on_index
    private RowMatch? AuthoritativeOnIndex(Name name, bool hosted, bool fold, Func<RowMatch, RowMatch?> visible)
    {
        RowMatch? literal = fold ? null : Literal(name.Raw, Lookup.Pricing);
        if (literal is { } lit && !lit.Row.IsBareHosted(lit.Key) && visible(lit) is { } shown)
        {
            return shown;
        }
        string identity = fold ? FoldCase(name.Identity) : name.Identity;

        List<(string Key, RowMatch Found)> Matches(RowIndex index)
        {
            var list = new List<(string, RowMatch)>();
            foreach (RowMatch raw in SearchIndex(identity, index, fold))
            {
                if (visible(raw) is { } found)
                {
                    list.Add((raw.Key, found));
                }
            }
            return list;
        }

        RowMatch? ByKey(RowIndex select)
        {
            (string Key, RowMatch Found)? best = null;
            foreach ((string key, RowMatch found) in Matches(select))
            {
                if (best is not { } current || IdentityOrder(name, key, current.Key, fold) < 0)
                {
                    best = (key, found);
                }
            }
            return best?.Found;
        }

        if (ByKey(RowIndex.Identity) is { } byIdentity)
        {
            return byIdentity;
        }

        List<(string Key, RowMatch Found)> vendorRows = Matches(RowIndex.VendorId);
        if (vendorRows.Count > 0)
        {
            (string key, RowMatch first) = vendorRows[0];
            var best = (Key: key, Found: first);
            bool ambiguous = false;
            Pricing firstRates = first.Row.Rates();
            for (int i = 1; i < vendorRows.Count; i++)
            {
                if (vendorRows[i].Found.Row.Rates() != firstRates)
                {
                    ambiguous = true;
                    break;
                }
                if (string.CompareOrdinal(vendorRows[i].Key, best.Key) < 0)
                {
                    best = (vendorRows[i].Key, vendorRows[i].Found);
                }
            }
            if (!ambiguous)
            {
                return best.Found;
            }
        }

        if (hosted)
        {
            if (literal is { } bare && bare.Row.IsBareHosted(bare.Key) && visible(bare) is { } visibleBare)
            {
                return visibleBare;
            }
            return ByKey(RowIndex.BareHosted);
        }
        return null;
    }

    // Port of rows.rs: PricingRows::host_row
    public RowMatch? HostRow(Name name, byte host, Lookup lookup, bool fold) =>
        ExactOnIndex(name, lookup, fold, host);

    // Port of rows.rs: PricingRows::exact
    public RowMatch? Exact(Name name, Lookup lookup, bool fold) => ExactOnIndex(name, lookup, fold, null);

    // Port of rows.rs: PricingRows::exact_base
    public RowMatch? ExactBase(Name name, bool fold) => ExactOnIndex(name, Lookup.Pricing, fold, null);

    // Port of rows.rs: PricingRows::exact_on_index
    private RowMatch? ExactOnIndex(Name name, Lookup lookup, bool fold, byte? host)
    {
        if (!MayContain(name.Raw))
        {
            return null;
        }
        bool OnHost(RowMatch found) => host is null || found.Row.Host == host;
        if (!fold && Literal(name.Raw, lookup) is { } literal && OnHost(literal))
        {
            return literal;
        }
        string identity = fold ? FoldCase(name.Identity) : name.Identity;
        RowIndex index = host.HasValue ? RowIndex.BareHosted : RowIndex.Identity;
        RowMatch? best = null;
        foreach (RowMatch found in SearchIndex(identity, index, fold))
        {
            if (!(lookup.Includes(found.Row) && OnHost(found)))
            {
                continue;
            }
            if (best is not { } current || IdentityOrder(name, found.Key, current.Key, fold) < 0)
            {
                best = found;
            }
        }
        return best;
    }

    private Dictionary<string, int?> ExactOnlyByIdentity()
    {
        lock (_gate)
        {
            if (_exactOnlyByIdentity is { } existing)
            {
                return existing;
            }
            var index = new Dictionary<string, int?>(StringComparer.Ordinal);
            foreach (RowMatch found in Matches())
            {
                if (!found.Row.ExactOnly)
                {
                    continue;
                }
                string identity = PricingKeys.NormalizedPricingKey(found.Key);
                // and_modify(|value| *value = None).or_insert(Some(id))
                index[identity] = index.ContainsKey(identity) ? null : found.Id;
            }
            _exactOnlyByIdentity = index;
            return index;
        }
    }

    // Port of rows.rs: PricingRows::contains_exact_only_identity
    public bool ContainsExactOnlyIdentity(string key, string identity)
    {
        if (!MayContain(identity))
        {
            return false;
        }
        return (Entries.Get(key)?.ExactOnly ?? false) || ExactOnlyByIdentity().ContainsKey(identity);
    }

    // Port of rows.rs: PricingRows::exact_only_id
    public string? ExactOnlyId(string key)
    {
        if (!MayContain(key))
        {
            return null;
        }
        string identity = PricingKeys.NormalizedPricingKey(key);
        if (!ExactOnlyByIdentity().TryGetValue(identity, out int? id) || id is null)
        {
            return null;
        }
        return At(id.Value)?.Key;
    }
}

internal static class PricingRowsHelpers
{
    internal static bool EqIgnoreAsciiCase(string a, string b) => RowFunctions.EqIgnoreAsciiCase(a, b);
}
