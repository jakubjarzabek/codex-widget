using CodexUsage.Aggregate;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Paths;
using CodexUsage.Pricing;
using CodexUsage.Report;
using CodexUsage.Speed;

namespace CodexUsage;

public enum PricingMode
{
    Offline,
    Online,
}

/// <summary>The <c>--speed</c> option: auto uses the Codex <c>config.toml</c> service tier.</summary>
public enum SpeedOption
{
    Auto,
    Standard,
    Flex,
    Fast,
}

/// <param name="IsFallback">The model was inferred (no <c>turn_context</c> model), shown with "≈".</param>
/// <param name="MissingPricing">No price row was found; cost is 0, shown as "no price".</param>
public sealed record ModelUsage(
    string Model,
    long InputTokens,
    long CachedInputTokens,
    long CacheCreationTokens,
    long OutputTokens,
    long ReasoningOutputTokens,
    long TotalTokens,
    double CostUsd,
    bool IsFallback,
    bool MissingPricing);

/// <summary>Usage for a date range in the report time zone (inclusive). Models sorted by ordinal name.</summary>
public sealed record UsageSection(
    DateOnly From,
    DateOnly To,
    long TotalTokens,
    double CostUsd,
    IReadOnlyList<ModelUsage> Models);

public sealed record UsageSnapshot(
    DateTimeOffset ComputedAt,
    UsageSection Today,
    UsageSection MonthToDate,
    IReadOnlyList<string> UnpricedModels);

public sealed class UsageService
{
    private readonly IReadOnlyList<string>? _codexHomes;

    /// <param name="codexHomes"><c>null</c> = resolve from <c>CODEX_HOME</c> / <c>~/.codex</c> on every call.</param>
    public UsageService(IReadOnlyList<string>? codexHomes = null) => _codexHomes = codexHomes;

    /// <summary>
    /// Computes today's and month-to-date usage. Blocking and CPU/IO bound: call it off the UI thread.
    /// Numbers match <c>ccusage codex daily</c> / <c>monthly</c> for the same inputs.
    /// Cost of a full load: every rollout file under the Codex homes is read once (plus a second read of fork
    /// files and their parents for replay planning), parsed and deduped; it scales with total session history,
    /// not with the month. The files are read once for both sections.
    /// </summary>
    public UsageSnapshot Load(DateTimeOffset now, TimeZoneInfo? timeZone, PricingMode pricing, SpeedOption speed)
    {
        var tz = timeZone ?? DateUtils.ResolveTz(null);
        var todayIso = DateUtils.DateAtIso(now.ToUnixTimeMilliseconds(), tz);
        var today = todayIso.ToDateOnly();
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var monthStartIso = new IsoDate(todayIso.Year, todayIso.Month, 1);

        var sources = CodexHomes.CodexUsageSourcesFromHomes(ResolveHomes());
        PricingMap map = pricing == PricingMode.Offline ? PricingMap.LoadEmbedded() : PricingMap.Load(pricing);
        var policy = CodexSpeed.ResolveCodexSpeed(speed);

        // One pass over the files and the dedupe, then two groupings of the settled events.
        var settled = Aggregator.LoadSettled(sources, map);
        var daily = Aggregator.Fold(settled, new ReportWindow(todayIso, todayIso, tz), ReportKind.Daily);
        var monthly = Aggregator.Fold(settled, new ReportWindow(monthStartIso, todayIso, tz), ReportKind.Monthly);

        var todaySection = Section(today, today, daily, todayIso.ToString(), map, policy);
        var monthSection = Section(
            monthStart, today, monthly, DateUtils.Pad(todayIso.Year, 4) + "-" + DateUtils.Pad(todayIso.Month, 2), map, policy);
        var unpriced = CodexCost.CodexMissingPricingModels(monthly, map);
        return new UsageSnapshot(now, todaySection, monthSection, unpriced);
    }

    private static UsageSection Section(
        DateOnly from, DateOnly to, SortedDictionary<string, CodexGroup> groups, string label,
        PricingMap map, CodexSpeedPolicy policy)
    {
        if (!groups.TryGetValue(label, out var group))
        {
            return new UsageSection(from, to, 0, 0.0, Array.Empty<ModelUsage>());
        }
        var models = new List<ModelUsage>();
        foreach (var (name, usage) in group.Models)
        {
            models.Add(new ModelUsage(
                name,
                (long)CodexCost.NonCachedInputTokens(usage.Usage.InputTokens, usage.Usage.CachedInputTokens, usage.Usage.CacheCreationTokens),
                (long)usage.Usage.CachedInputTokens,
                (long)usage.Usage.CacheCreationTokens,
                (long)usage.Usage.OutputTokens,
                (long)usage.ReasoningOutputTokens,
                (long)usage.TotalTokens,
                CodexCost.CalculateCodexModelCost(name, usage, map, policy),
                usage.IsFallback,
                CodexCost.CodexModelMissingPricing(name, usage, map)));
        }
        return new UsageSection(from, to, (long)group.TotalTokens, CodexCost.CalculateGroupCost(group, map, policy), models);
    }

    private List<string> ResolveHomes() =>
        _codexHomes is { } given ? CodexHomes.NormalizeHomes(given) : CodexHomes.CodexHomePaths();

    /// <summary>The session directories that exist right now (for <c>FileSystemWatcher</c>).</summary>
    public IReadOnlyList<string> SessionDirectories() =>
        CodexHomes.CodexUsageSourcesFromHomes(ResolveHomes()).Select(s => s.Dir).Where(Directory.Exists).ToList();
}
