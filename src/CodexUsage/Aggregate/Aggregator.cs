using System.Globalization;
using CodexUsage.Cache;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Paths;
using CodexUsage.Pricing;
using CodexUsage.Replay;
using CodexUsage.Report;

namespace CodexUsage.Aggregate;

// Port of ccusage-core window.rs: ReportWindow (since/until as days in the report time zone)
internal sealed record ReportWindow(DateOnly? Since, DateOnly? Until, TimeZoneInfo Timezone)
{
    public static ReportWindow Unbounded(TimeZoneInfo timezone) => new(null, null, timezone);

    private static int Cmp(DateOnly a, DateOnly b)
    {
        int c = a.Year.CompareTo(b.Year);
        if (c != 0) return c;
        c = a.Month.CompareTo(b.Month);
        return c != 0 ? c : a.Day.CompareTo(b.Day);
    }

    // Port of window.rs: ReportWindow::contains_day
    public bool ContainsDay(DateOnly day) =>
        (Since is not { } since || Cmp(day, since) >= 0) && (Until is not { } until || Cmp(day, until) <= 0);
}

// Port of aggregate.rs (unbounded path: aggregate_discovered without the date-bound pre-filter)
internal static class Aggregator
{
    // Port of aggregate.rs: load_groups_from_sources_with_diagnostics
    public static SortedDictionary<string, CodexGroup> LoadGroupsFromSources(
        IReadOnlyList<CodexUsageSource> sources, ReportWindow window, ReportKind kind, PricingMap? pricing) =>
        Fold(LoadSettled(sources, pricing), window, kind);

    // Port of aggregate.rs: aggregate_discovered (everything before `seen.fold`).
    public static List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> LoadSettled(
        IReadOnlyList<CodexUsageSource> sources, PricingMap? pricing, RolloutCache? cache = null)
    {
        var seen = new CodexDedupe(pricing);
        var groups = CodexHomes.CollectDedupedCodexUsageFiles(sources);
        var files = groups.SelectMany(g => g.Files).OrderBy(f => f.Index).ToList();

        cache?.Retain(files);

        var loaded = new List<(CodexUsageFile File, CodexSessionMetadata? Metadata)>();
        foreach (var file in files)
        {
            var metadata = FoldRollout(seen, null, sources[file.Group], file.Path, file.Index, cache);
            loaded.Add((file, metadata));
        }
        bool hasForks = loaded.Any(l => l.Metadata is { } m && m.IsFork());
        if (hasForks)
        {
            var replayFiles = new List<CodexReplayFile>();
            var forks = new List<CodexUsageFile>();
            foreach (var (file, metadata) in loaded)
            {
                var dir = sources[file.Group].Dir;
                if (metadata is { } m && m.IsFork())
                {
                    forks.Add(file);
                }
                if (metadata is not null)
                {
                    replayFiles.Add(new CodexReplayFile(file.Path, dir, metadata));
                }
            }
            var replay = CodexReplayPlan.Create(replayFiles, null, cache);
            seen.RecordLineageEdges(replay.LineageEdges());
            foreach (var file in forks)
            {
                FoldRollout(seen, replay, sources[file.Group], file.Path, file.Index, cache);
            }
        }
        return seen.Settle();
    }

    // Port of aggregate.rs: fold_rollout
    internal static CodexSessionMetadata? FoldRollout(
        CodexDedupe seen, CodexReplayPlan? replay, CodexUsageSource source, string path, int index,
        RolloutCache? cache = null)
    {
        var provenance = new CodexEventProvenance(index, source.ConfiguredTier);
        void Visit(CodexTokenUsageEvent @event)
        {
            if (replay is not null && replay.IsReplayedCompaction(path, @event.ResponseId))
            {
                return;
            }
            seen.Record(@event, provenance);
        }
        CodexSessionMetadata? metadata;
        if (cache is not null)
        {
            var cached = replay is not null
                ? cache.ReadFork(source.Dir, path, replay.ForkReplay(path))
                : cache.ReadUnlessFork(source.Dir, path);
            foreach (var @event in cached.Events)
            {
                Visit(@event);
            }
            metadata = cached.Metadata;
        }
        else
        {
            metadata = replay is not null
                ? SessionParser.VisitCodexSessionFileWithMetadata(source.Dir, path, replay.ForkReplay(path), Visit)
                : SessionParser.VisitCodexSessionFileUnlessFork(source.Dir, path, Visit);
        }
        if (metadata is not null)
        {
            seen.RecordLineage(provenance, metadata);
        }
        return replay is null ? metadata : null;
    }

    // Port of dedupe.rs: CodexDedupe::fold (+ accumulate.rs: codex_period_for / CodexPeriod::label)
    public static SortedDictionary<string, CodexGroup> Fold(
        List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> settled,
        ReportWindow window,
        ReportKind kind)
    {
        var groups = new Dictionary<DateOnly, CodexGroup>();
        foreach (var (key, model, attribution) in settled)
        {
            var date = DateUtils.DateAtIso(key.Timestamp, window.Timezone);
            if (!window.ContainsDay(date))
                continue;
            
            var period = kind == ReportKind.Monthly ? new DateOnly(date.Year, date.Month, 1) : date;
            
            if (!groups.TryGetValue(period, out var group)) 
                groups[period] = group = new CodexGroup();
            Accumulate.AccumulateCodexUsageIntoGroup(group, key.Usage, model, key.Timestamp, attribution);
        }
        var labeled = new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal);
        foreach (var (period, group) in groups)
        {
            string label = period.ToString(kind == ReportKind.Monthly ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
            labeled[label] = group;
        }
        return labeled;
    }

    // Not a port of ccusage: chart buckets for the widget's usage window.
    public static SortedDictionary<DateTime, CodexGroup> FoldBuckets(
        List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> settled,
        ReportWindow window,
        Func<DateTime, DateTime> bucketStart)
    {
        var groups = new SortedDictionary<DateTime, CodexGroup>();
        foreach (var (key, model, attribution) in settled)
        {
            var local = DateUtils.LocalAt(key.Timestamp, window.Timezone);
            if (!window.ContainsDay(DateOnly.FromDateTime(local)))
                continue;

            var start = bucketStart(local);
            if (!groups.TryGetValue(start, out var group))
                groups[start] = group = new CodexGroup();
            Accumulate.AccumulateCodexUsageIntoGroup(group, key.Usage, model, key.Timestamp, attribution);
        }
        return groups;
    }
}
