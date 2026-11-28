using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Paths;
using CodexUsage.Pricing;
using CodexUsage.Replay;
using CodexUsage.Report;

namespace CodexUsage.Aggregate;

// Port of ccusage-core window.rs: ReportWindow (since/until as days in the report time zone)
internal sealed record ReportWindow(IsoDate? Since, IsoDate? Until, TimeZoneInfo Timezone)
{
    public static ReportWindow Unbounded(TimeZoneInfo timezone) => new(null, null, timezone);

    private static int Cmp(IsoDate a, IsoDate b)
    {
        int c = a.Year.CompareTo(b.Year);
        if (c != 0) return c;
        c = a.Month.CompareTo(b.Month);
        return c != 0 ? c : a.Day.CompareTo(b.Day);
    }

    // Port of window.rs: ReportWindow::contains_day
    public bool ContainsDay(IsoDate day) =>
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
        IReadOnlyList<CodexUsageSource> sources, PricingMap? pricing)
    {
        var seen = new CodexDedupe(pricing);
        var groups = CodexHomes.CollectDedupedCodexUsageFiles(sources);
        var files = groups.SelectMany(g => g.Files).OrderBy(f => f.Index).ToList();

        var loaded = new List<(CodexUsageFile File, CodexSessionMetadata? Metadata)>();
        foreach (var file in files)
        {
            var metadata = FoldRollout(seen, null, sources[file.Group], file.Path, file.Index);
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
            var replay = CodexReplayPlan.Create(replayFiles);
            seen.RecordLineageEdges(replay.LineageEdges());
            foreach (var file in forks)
            {
                FoldRollout(seen, replay, sources[file.Group], file.Path, file.Index);
            }
        }
        return seen.Settle();
    }

    // Port of aggregate.rs: fold_rollout
    internal static CodexSessionMetadata? FoldRollout(
        CodexDedupe seen, CodexReplayPlan? replay, CodexUsageSource source, string path, int index)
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
        var metadata = replay is not null
            ? SessionParser.VisitCodexSessionFileWithMetadata(source.Dir, path, replay.ForkReplay(path), Visit)
            : SessionParser.VisitCodexSessionFileUnlessFork(source.Dir, path, Visit);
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
        var groups = new Dictionary<IsoDate, CodexGroup>();
        foreach (var (key, model, attribution) in settled)
        {
            var date = DateUtils.DateAtIso(key.Timestamp, window.Timezone);
            if (!window.ContainsDay(date))
            {
                continue;
            }
            var period = kind == ReportKind.Monthly ? date with { Day = 1 } : date;
            if (!groups.TryGetValue(period, out var group))
            {
                groups[period] = group = new CodexGroup();
            }
            Accumulate.AccumulateCodexUsageIntoGroup(group, key.Usage, model, key.Timestamp, attribution);
        }
        var labeled = new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal);
        foreach (var (period, group) in groups)
        {
            string label = kind == ReportKind.Monthly
                ? DateUtils.Pad(period.Year, 4) + "-" + DateUtils.Pad(period.Month, 2)
                : period.ToString();
            labeled[label] = group;
        }
        return labeled;
    }
}
