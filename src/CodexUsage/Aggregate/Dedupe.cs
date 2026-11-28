using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Replay;

namespace CodexUsage.Aggregate;

// Port of dedupe.rs: CodexUsageKey (StringId -> int index into the model interner)
internal readonly record struct CodexUsageKey(long Timestamp, int Model, CodexRawUsage Usage, uint Occurrence);

// Port of dedupe.rs: CodexFileOccurrences
internal sealed class CodexFileOccurrences
{
    public uint Total;
    public uint Recordless;

    // Port of dedupe.rs: CodexFileOccurrences::add
    public (uint Occurrence, uint Total) Add(bool recorded)
    {
        uint occurrence = Recordless;
        Total++;
        Recordless += recorded ? 0u : 1u;
        return (occurrence, Total);
    }
}

// Port of dedupe.rs: CodexEventProvenance
internal sealed class CodexEventProvenance
{
    public readonly uint FileIndex;
    public readonly CodexServiceTier? ConfiguredTier;
    public readonly Dictionary<CodexUsageKey, CodexFileOccurrences> Occurrences = new();
    public readonly Dictionary<string, int> Models = new(StringComparer.Ordinal);
    public int? Session;

    public CodexEventProvenance(int fileIndex, CodexServiceTier? configuredTier)
    {
        FileIndex = fileIndex < 0 || fileIndex > int.MaxValue ? uint.MaxValue : (uint)fileIndex;
        ConfiguredTier = configuredTier;
    }
}

// Port of dedupe.rs: CodexAttribution
internal sealed class CodexAttribution
{
    public uint FileIndex;
    public uint RolloutCount;
    public int Session;
    public string LastActivity = "";
    public bool IsFallback;
    public CodexServiceTier? ServiceTier;
    public ConfiguredTiers ConfiguredTiers;

    // Port of dedupe.rs: CodexAttribution::new
    public static CodexAttribution New(CodexTokenUsageEvent @event, CodexEventProvenance provenance, int session) => new()
    {
        FileIndex = provenance.FileIndex,
        RolloutCount = 0,
        Session = session,
        LastActivity = @event.LastActivity,
        IsFallback = @event.IsFallbackModel,
        ServiceTier = @event.ServiceTier,
        ConfiguredTiers = ConfiguredTiers.From(provenance.ConfiguredTier),
    };

    // Port of dedupe.rs: CodexAttribution::pricing_tiers
    public (CodexServiceTier? Tier, ConfiguredTiers? Candidates) PricingTiers()
    {
        var tier = ServiceTier ?? ConfiguredTiers.Single();
        ConfiguredTiers? candidates = tier is null && ConfiguredTiers.IsMixed ? ConfiguredTiers : null;
        return (tier, candidates);
    }

    // Port of dedupe.rs: CodexAttribution::merge. `incoming` is consumed.
    public bool Merge(CodexAttribution incoming)
    {
        ServiceTier = CodexServiceTiers.Merge(ServiceTier, incoming.ServiceTier);
        ConfiguredTiers.Merge(incoming.ConfiguredTiers);
        RolloutCount = Math.Max(RolloutCount, incoming.RolloutCount);
        if (incoming.FileIndex >= FileIndex)
        {
            return false;
        }
        incoming.ServiceTier = ServiceTier;
        incoming.ConfiguredTiers = ConfiguredTiers;
        incoming.RolloutCount = RolloutCount;
        // *self = incoming
        FileIndex = incoming.FileIndex;
        RolloutCount = incoming.RolloutCount;
        Session = incoming.Session;
        LastActivity = incoming.LastActivity;
        IsFallback = incoming.IsFallback;
        ServiceTier = incoming.ServiceTier;
        ConfiguredTiers = incoming.ConfiguredTiers;
        return true;
    }
}

internal sealed class CodexResponseUsage
{
    public CodexUsageKey Key;
    public required CodexAttribution Attribution;
}

internal sealed class CodexRecordedUsage
{
    public required string Id;
    public required CodexAttribution Attribution;
}

// Port of dedupe.rs: CodexLineage
internal sealed class CodexLineage
{
    public readonly Dictionary<int, string> Threads = new();
    public readonly Dictionary<string, string> Parents = new(StringComparer.Ordinal);

    // Port of dedupe.rs: CodexLineage::add_parent (entry().or_insert_with)
    public void AddParent(string thread, string parent) => Parents.TryAdd(thread, parent);

    // Port of dedupe.rs: CodexLineage::ancestors
    public List<string> Ancestors(int session)
    {
        var ancestors = new List<string>();
        string? thread = Threads.TryGetValue(session, out var t) ? t : null;
        while (thread is not null && Parents.TryGetValue(thread, out var parent))
        {
            if (ancestors.Contains(parent, StringComparer.Ordinal))
            {
                break;
            }
            ancestors.Add(parent);
            thread = parent;
        }
        return ancestors;
    }

    // Port of dedupe.rs: CodexLineage::fork_depths
    // NOTE(2026-11-20, #2208): see the Rust note: matches at the same fork depth never descend from one another, so each depth counts once.
    public List<int> ForkDepths(IReadOnlyList<int> sessions, IReadOnlyList<int> related)
    {
        var threads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in sessions.Concat(related))
        {
            if (Threads.TryGetValue(session, out var thread))
            {
                threads.Add(thread);
            }
        }
        return sessions.Select(session => Ancestors(session).Count(a => threads.Contains(a))).ToList();
    }

    // Port of dedupe.rs: CodexLineage::collapse_copies
    public List<CodexAttribution> CollapseCopies(List<CodexAttribution> attributions, IReadOnlyList<int> related)
    {
        var sessions = attributions.Select(a => a.Session).ToList();
        var depths = ForkDepths(sessions, related);
        var requests = new List<(int Level, CodexAttribution Request)>();
        for (int i = 0; i < depths.Count; i++)
        {
            int index = requests.FindIndex(r => r.Level == depths[i]);
            if (index >= 0)
            {
                requests[index].Request.Merge(attributions[i]);
            }
            else
            {
                requests.Add((depths[i], attributions[i]));
            }
        }
        return requests.Select(r => r.Request).ToList();
    }
}

// Port of dedupe.rs: CodexDedupeMap
internal sealed class CodexDedupeMap
{
    public Dictionary<CodexUsageKey, CodexAttribution> Usage = new();
    public Dictionary<string, CodexResponseUsage> Responses = new(StringComparer.Ordinal);
    public Dictionary<CodexUsageKey, List<CodexRecordedUsage>> Recorded = new();
    public Dictionary<CodexUsageKey, List<CodexAttribution>> OtherSessions = new();

    // Port of dedupe.rs: CodexDedupeMap::record_legacy
    public void RecordLegacy(CodexUsageKey key, CodexAttribution attribution)
    {
        if (!Usage.TryGetValue(key, out var existing))
        {
            Usage[key] = attribution;
            return;
        }
        if (existing.Session == attribution.Session)
        {
            existing.Merge(attribution);
            return;
        }
        if (!OtherSessions.TryGetValue(key, out var sessions))
        {
            OtherSessions[key] = sessions = new List<CodexAttribution>();
        }
        var found = sessions.Find(s => s.Session == attribution.Session);
        if (found is not null)
        {
            found.Merge(attribution);
        }
        else
        {
            sessions.Add(attribution);
        }
    }

    // Port of dedupe.rs: CodexDedupeMap::into_usage
    public IEnumerable<(CodexUsageKey Key, CodexAttribution Attribution)> IntoUsage(CodexLineage lineage)
    {
        var usage = Usage;
        var otherSessions = OtherSessions;
        var pairingSessions = new Dictionary<CodexUsageKey, List<int>>();
        // NOTE(2026-11-20, #2366): A recordless occurrence can only be a copy of a named request at the same fork depth.
        foreach (var (signature, requests) in Recorded)
        {
            var recordless = new List<(uint Occurrence, int Session, uint RolloutCount)>();
            var standIn = signature;
            while (usage.TryGetValue(standIn, out var item))
            {
                recordless.Add((standIn.Occurrence, item.Session, item.RolloutCount));
                if (otherSessions.TryGetValue(standIn, out var others))
                {
                    foreach (var a in others)
                    {
                        recordless.Add((standIn.Occurrence, a.Session, a.RolloutCount));
                    }
                }
                standIn = standIn with { Occurrence = standIn.Occurrence + 1 };
            }
            if (recordless.Count == 0)
            {
                continue;
            }
            var sessions = requests.Select(r => r.Attribution.Session)
                .Concat(recordless.Select(r => r.Session)).ToList();
            var depths = lineage.ForkDepths(sessions, Array.Empty<int>());
            var namedDepths = depths.GetRange(0, requests.Count);
            var recordlessDepths = depths.GetRange(requests.Count, depths.Count - requests.Count);
            var depthOf = new Dictionary<int, int>();
            for (int i = 0; i < recordless.Count; i++)
            {
                depthOf[recordless[i].Session] = recordlessDepths[i];
            }
            var levels = recordlessDepths.Distinct().OrderBy(x => x).ToList();
            foreach (int depth in levels)
            {
                int named = namedDepths.Count(level => level == depth);
                if (named == 0)
                {
                    continue;
                }
                var atDepth = new List<(uint Occurrence, int Session, uint RolloutCount)>();
                for (int i = 0; i < recordless.Count; i++)
                {
                    if (recordlessDepths[i] == depth)
                    {
                        atDepth.Add(recordless[i]);
                    }
                }
                uint recordlessCount = atDepth.Count == 0 ? 0 : atDepth.Max(o => o.Occurrence + 1);
                uint maxInRollout = 0;
                for (int i = 0; i < requests.Count; i++)
                {
                    if (namedDepths[i] == depth)
                    {
                        maxInRollout = Math.Max(maxInRollout, requests[i].Attribution.RolloutCount);
                    }
                }
                foreach (var o in atDepth)
                {
                    maxInRollout = Math.Max(maxInRollout, o.RolloutCount);
                }
                uint namedCount = (uint)named;
                uint unmatched = maxInRollout > namedCount ? maxInRollout - namedCount : 0;
                uint paired = recordlessCount > unmatched ? recordlessCount - unmatched : 0;
                bool Copy(CodexAttribution a) => depthOf.TryGetValue(a.Session, out var d) && d == depth;
                for (uint occurrence = 0; occurrence < paired; occurrence++)
                {
                    standIn = standIn with { Occurrence = occurrence };
                    if (usage.TryGetValue(standIn, out var existing) && Copy(existing))
                    {
                        usage.Remove(standIn);
                    }
                    if (otherSessions.TryGetValue(standIn, out var list))
                    {
                        list.RemoveAll(a => Copy(a));
                        if (list.Count == 0)
                        {
                            otherSessions.Remove(standIn);
                        }
                    }
                }
            }
            pairingSessions[signature] = sessions;
        }
        var recordlessMatches = new List<(CodexUsageKey, CodexAttribution)>();
        foreach (var (key, sessions) in otherSessions.ToList())
        {
            var matches = new List<CodexAttribution>();
            if (usage.Remove(key, out var first))
            {
                matches.Add(first);
            }
            matches.AddRange(sessions);
            // NOTE(2026-11-20, #2366): Settlement measures fork depth against every session that matched the signature during pairing.
            IReadOnlyList<int> related = pairingSessions.TryGetValue(key with { Occurrence = 0 }, out var rel)
                ? rel
                : Array.Empty<int>();
            foreach (var attribution in lineage.CollapseCopies(matches, related))
            {
                recordlessMatches.Add((key, attribution));
            }
        }
        var result = new List<(CodexUsageKey, CodexAttribution)>();
        foreach (var (k, v) in usage)
        {
            result.Add((k, v));
        }
        result.AddRange(recordlessMatches);
        foreach (var (signature, requests) in Recorded)
        {
            foreach (var request in requests)
            {
                result.Add((signature, request.Attribution));
            }
        }
        foreach (var record in Responses.Values)
        {
            result.Add((record.Key, record.Attribution));
        }
        return result;
    }
}

// Port of dedupe.rs: CodexDedupe (single map; no sharding)
internal sealed class CodexDedupe
{
    private readonly Pricing.PricingMap? _pricing;
    private readonly CodexDedupeMap _map = new();
    private readonly CodexModels _models = new();
    private readonly StringInterner<string> _sessions = new();
    private readonly CodexLineage _lineage = new();

    public CodexDedupe(Pricing.PricingMap? pricing) => _pricing = pricing;

    // Port of dedupe.rs: CodexDedupe::record
    public void Record(CodexTokenUsageEvent @event, CodexEventProvenance provenance)
    {
        int session;
        if (provenance.Session is { } existing)
        {
            session = existing;
        }
        else
        {
            session = _sessions.Intern(@event.SessionId, () => @event.SessionId);
            provenance.Session = session;
        }
        var key = new CodexUsageKey(@event.Timestamp, InternModel(provenance, @event.Model), @event.RawUsage(), 0);
        var attribution = CodexAttribution.New(@event, provenance, session);
        if (@event.ResponseId is { } response)
        {
            if (_map.Responses.TryGetValue(response, out var record))
            {
                if (record.Attribution.Merge(attribution))
                {
                    record.Key = key;
                }
            }
            else
            {
                _map.Responses[response] = new CodexResponseUsage { Key = key, Attribution = attribution };
            }
        }
        else
        {
            bool recorded = @event.RecordResponseId is not null;
            if (!provenance.Occurrences.TryGetValue(key, out var occurrences))
            {
                provenance.Occurrences[key] = occurrences = new CodexFileOccurrences();
            }
            var (occurrence, rolloutCount) = occurrences.Add(recorded);
            attribution.RolloutCount = rolloutCount;
            if (!recorded)
            {
                key = key with { Occurrence = occurrence };
            }
            if (@event.RecordResponseId is { } id)
            {
                if (!_map.Recorded.TryGetValue(key, out var requests))
                {
                    _map.Recorded[key] = requests = new List<CodexRecordedUsage>();
                }
                var request = requests.Find(r => string.Equals(r.Id, id, StringComparison.Ordinal));
                if (request is not null)
                {
                    request.Attribution.Merge(attribution);
                }
                else
                {
                    requests.Add(new CodexRecordedUsage { Id = id, Attribution = attribution });
                }
            }
            else
            {
                _map.RecordLegacy(key, attribution);
            }
        }
    }

    // Port of dedupe.rs: CodexDedupe::record_lineage
    public void RecordLineage(CodexEventProvenance provenance, CodexSessionMetadata metadata)
    {
        if (metadata.SessionId is not { } thread)
        {
            return;
        }
        if (provenance.Session is { } session)
        {
            _lineage.Threads[session] = thread;
        }
        if (metadata.LineageParentId is { } parent)
        {
            _lineage.AddParent(thread, parent);
        }
    }

    // Port of dedupe.rs: CodexDedupe::record_lineage_edges
    public void RecordLineageEdges(IEnumerable<(string, string)> edges)
    {
        foreach (var (thread, parent) in edges)
        {
            _lineage.AddParent(thread, parent);
        }
    }

    // Port of dedupe.rs: CodexDedupe::intern_model
    private int InternModel(CodexEventProvenance provenance, string logged)
    {
        if (provenance.Models.TryGetValue(logged, out var id))
        {
            return id;
        }
        id = _models.Intern(logged, _pricing);
        provenance.Models[logged] = id;
        return id;
    }

    // Port of dedupe.rs: CodexDedupe::fold. `onUsage` receives every settled (key, model, attribution).
    // Settles once (consumes the map) and returns the settled usage so several groupings can be folded from it.
    public List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> Settle()
    {
        var settled = new List<(CodexUsageKey, CodexModel, CodexAttribution)>();
        foreach (var (key, attribution) in _map.IntoUsage(_lineage))
        {
            settled.Add((key, _models.Resolved.Values[key.Model], attribution));
        }
        return settled;
    }
}
