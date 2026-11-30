using CodexUsage.Aggregate;
using CodexUsage.Cache;
using System.Globalization;
using CodexUsage.Common;
using CodexUsage.Config;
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

/// <param name="ConfigPath">The <c>ccusage.json</c> that was applied, if any.</param>
/// <param name="ConfigError">Warning or error text about the config (an invalid discovered file is skipped, as in ccusage; an
/// invalid explicit file is not applied). <c>null</c> when there is nothing to say.</param>
/// <param name="EffectivePricing">The pricing mode the Today section was computed with.</param>
/// <param name="History">Chart data (today by hour, this month and the last three months by day); filled by
/// <see cref="UsageService.Load"/>, its Day / Month totals are the <see cref="Today"/> / <see cref="MonthToDate"/> sections.</param>
public sealed record UsageSnapshot(
    DateTimeOffset ComputedAt,
    UsageSection Today,
    UsageSection MonthToDate,
    IReadOnlyList<string> UnpricedModels,
    string? ConfigPath = null,
    string? ConfigError = null,
    PricingMode EffectivePricing = PricingMode.Online,
    UsageHistory? History = null);

public sealed class UsageService
{
    private readonly IReadOnlyList<string>? _codexHomes;
    private readonly ConfigSource _config;
    private readonly RolloutCache _rollouts = new();
    private readonly object _loadLock = new();

    internal RolloutCache Rollouts => _rollouts;

    /// <param name="codexHomes"><c>null</c> = resolve from <c>CODEX_HOME</c> / <c>~/.codex</c> on every call.</param>
    /// <param name="config"><c>null</c> = <see cref="ConfigSource.None"/>.</param>
    public UsageService(IReadOnlyList<string>? codexHomes = null, ConfigSource? config = null)
    {
        _codexHomes = codexHomes;
        _config = config ?? ConfigSource.None;
    }

    /// <summary>
    /// Computes today's and month-to-date usage. Blocking and CPU/IO bound: call it off the UI thread.
    /// Numbers match <c>ccusage codex daily</c> / <c>monthly</c> for the same inputs (Today resolves the options with the
    /// <c>daily</c> config layers, MonthToDate with the <c>monthly</c> ones; <c>since</c> / <c>until</c> / <c>last</c> /
    /// <c>noCost</c> and the other display-only options of the config are ignored).
    /// Cost of a full load: the first load on an instance reads every rollout file under the Codex homes (plus a
    /// second read of fork files and their parents for replay planning), parses and dedupes them; it scales with
    /// total session history, not with the month. Later loads on the same instance read only the files whose size or
    /// last-write time changed (and forks whose inherited parent usage changed); the rest comes from an in-memory
    /// cache. Both sections share one read of the files, also when the two layers price differently.
    /// <see cref="UsageSnapshot.History"/> (hourly and daily chart buckets) is built from the same settled events, without extra reads.
    /// </summary>
    /// <param name="timeZone"><c>null</c> = config <c>timezone</c>, then <c>TZ</c> / system local.</param>
    /// <param name="pricing"><c>null</c> = config <c>offline</c>, then online.</param>
    /// <param name="speed"><c>null</c> = config <c>codex.speed</c>, then auto.</param>
    public UsageSnapshot Load(DateTimeOffset now, TimeZoneInfo? timeZone, PricingMode? pricing, SpeedOption? speed)
    {
        var messages = new List<string>();
        var loaded = ConfigLoading.Load(_config, ConfigEnvironment.Current());
        messages.AddRange(loaded.Warnings);

        var dailyOptions = Resolve(loaded, ReportKind.Daily, timeZone, pricing, speed, messages);
        var monthlyOptions = Resolve(loaded, ReportKind.Monthly, timeZone, pricing, speed, messages);

        var today = DateUtils.DateAtIso(now.ToUnixTimeMilliseconds(), dailyOptions.Zone);
        var monthToday = DateUtils.DateAtIso(now.ToUnixTimeMilliseconds(), monthlyOptions.Zone);
        var monthStart = new DateOnly(monthToday.Year, monthToday.Month, 1);

        var sources = CodexHomes.CodexUsageSourcesFromHomes(ResolveHomes());
        PricingMap? dailyMap = CodexConfig.LoadPricing(dailyOptions.Shared);
        PricingMap? monthlyMap = dailyOptions.SamePricing(monthlyOptions)
            ? dailyMap
            : CodexConfig.LoadPricing(monthlyOptions.Shared);
        var dailyPolicy = CodexSpeed.ResolveCodexSpeed(dailyOptions.Speed);
        var monthlyPolicy = CodexSpeed.ResolveCodexSpeed(monthlyOptions.Speed);

        // One pass over the files and the dedupe, then two groupings of the settled events.
        List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> dailySettled, monthlySettled;
        lock (_loadLock)
        {
            dailySettled = Aggregator.LoadSettled(sources, dailyMap, _rollouts);
            monthlySettled = ReferenceEquals(dailyMap, monthlyMap)
                ? dailySettled
                : Aggregator.LoadSettled(sources, monthlyMap, _rollouts);
        }
        var daily = Aggregator.Fold(dailySettled, new ReportWindow(today, today, dailyOptions.Zone), ReportKind.Daily);
        var monthly = Aggregator.Fold(
            monthlySettled, new ReportWindow(monthStart, monthToday, monthlyOptions.Zone), ReportKind.Monthly);

        var todaySection = Section(today, today, daily, today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), dailyMap, dailyPolicy);
        var monthSection = Section(monthStart, monthToday, monthly, monthToday.ToString("yyyy-MM", CultureInfo.InvariantCulture), monthlyMap, monthlyPolicy);
        var unpriced = CodexCost.CodexMissingPricingModels(monthly, monthlyMap);
        var history = History(
            dailySettled, monthlySettled, today, monthToday, monthStart, dailyOptions.Zone, monthlyOptions.Zone,
            todaySection, monthSection, dailyMap, dailyPolicy, monthlyMap, monthlyPolicy);

        return new UsageSnapshot(
            now,
            todaySection,
            monthSection,
            unpriced,
            loaded.File?.Path,
            messages.Count == 0 ? null : string.Join("\n", messages.Distinct(StringComparer.Ordinal)),
            dailyOptions.Shared.Offline ? PricingMode.Offline : PricingMode.Online,
            history);
    }

    private sealed record LayerOptions(SharedArgs Shared, SpeedOption Speed, TimeZoneInfo Zone)
    {
        // Two layers price identically when they would load the same pricing map.
        public bool SamePricing(LayerOptions other)
        {
            return (Shared.Mode == CostMode.Display) == (other.Shared.Mode == CostMode.Display)
                   && Shared.Offline == other.Shared.Offline
                   && Shared.PricingOverrides.Count == other.Shared.PricingOverrides.Count
                   && Shared.PricingOverrides.SequenceEqual(other.Shared.PricingOverrides);
        }
    }

    // Resolves the options of one `codex <report>` command layer. Config problems never throw: they are reported in
    // `messages` and the offending setting falls back to its default.
    private static LayerOptions Resolve(
        ConfigLoadResult loaded, ReportKind kind, TimeZoneInfo? timeZone, PricingMode? pricing, SpeedOption? speed,
        List<string> messages)
    {
        var context = CodexConfig.Context(loaded, kind);
        if (context.ConfigError() is { } error)
        {
            messages.Add(error);
        }
        var (shared, resolvedSpeed) = CodexConfig.ResolveOptions(context, false, new CodexCliOverrides(Pricing: pricing, Speed: speed));
        TimeZoneInfo zone;
        if (timeZone is not null)
        {
            zone = timeZone;
        }
        else
        {
            try
            {
                zone = CodexConfig.ResolveTimezone(context, null, false);
            }
            catch (ConfigException exception)
            {
                messages.Add(exception.Message);
                zone = DateUtils.ResolveTz(null);
            }
        }
        messages.AddRange(context.Warnings.Skip(loaded.Warnings.Count));
        return new LayerOptions(shared, resolvedSpeed, zone);
    }

    private static UsageSection Section(
        DateOnly from, DateOnly to, SortedDictionary<string, CodexGroup> groups, string label,
        PricingMap? map, CodexSpeedPolicy policy)
    {
        if (!groups.TryGetValue(label, out var group))
        {
            return new UsageSection(from, to, 0, 0.0, Array.Empty<ModelUsage>());
        }
        return SectionOf(from, to, group, map, policy);
    }

    private static UsageSection SectionOf(DateOnly from, DateOnly to, CodexGroup group, PricingMap? map, CodexSpeedPolicy policy) =>
        new(from, to, (long)group.TotalTokens, CodexCost.CalculateGroupCost(group, map, policy), ModelsOf(group, map, policy));

    private static List<ModelUsage> ModelsOf(CodexGroup group, PricingMap? map, CodexSpeedPolicy policy)
    {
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
        return models;
    }

    private static UsageBucket BucketOf(
        DateTime start, SortedDictionary<DateTime, CodexGroup> groups, PricingMap? map, CodexSpeedPolicy policy) =>
        groups.TryGetValue(start, out var group)
            ? new UsageBucket(start, (long)group.TotalTokens, CodexCost.CalculateGroupCost(group, map, policy), ModelsOf(group, map, policy))
            : new UsageBucket(start, 0, 0.0, Array.Empty<ModelUsage>());

    // Not a port of ccusage: chart data for the widget (hours of today, days of this month and of the last three months).
    private static UsageHistory History(
        List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> dailySettled,
        List<(CodexUsageKey Key, CodexModel Model, CodexAttribution Attribution)> monthlySettled,
        DateOnly today, DateOnly monthToday, DateOnly monthStart, TimeZoneInfo dailyZone, TimeZoneInfo monthlyZone,
        UsageSection todaySection, UsageSection monthSection,
        PricingMap? dailyMap, CodexSpeedPolicy dailyPolicy, PricingMap? monthlyMap, CodexSpeedPolicy monthlyPolicy)
    {
        var hourGroups = Aggregator.FoldBuckets(
            dailySettled, new ReportWindow(today, today, dailyZone), local => local.Date.AddHours(local.Hour));
        var dayStart = today.ToDateTime(TimeOnly.MinValue);
        var hours = new List<UsageBucket>(24);
        for (int hour = 0; hour < 24; hour++)
        {
            hours.Add(BucketOf(dayStart.AddHours(hour), hourGroups, dailyMap, dailyPolicy));
        }

        var quarterStart = monthStart.DayNumber < new DateOnly(1, 3, 1).DayNumber ? DateOnly.MinValue : monthStart.AddMonths(-2);
        var quarterWindow = new ReportWindow(quarterStart, monthToday, monthlyZone);
        var dayGroups = Aggregator.FoldBuckets(monthlySettled, quarterWindow, local => local.Date);
        var quarterGroups = Aggregator.FoldBuckets(monthlySettled, quarterWindow, _ => DateTime.MinValue);
        var quarterSection = quarterGroups.Count == 0
            ? new UsageSection(quarterStart, monthToday, 0, 0.0, Array.Empty<ModelUsage>())
            : SectionOf(quarterStart, monthToday, quarterGroups.Values.First(), monthlyMap, monthlyPolicy);

        var monthEnd = new DateOnly(monthStart.Year, monthStart.Month, DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
        var days = new List<UsageBucket>();
        var monthDays = new List<UsageBucket>();
        for (var day = quarterStart; ; day = day.AddDays(1))
        {
            var bucket = BucketOf(day.ToDateTime(TimeOnly.MinValue), dayGroups, monthlyMap, monthlyPolicy);
            days.Add(bucket);
            if (day.DayNumber >= monthStart.DayNumber)
            {
                monthDays.Add(bucket);
            }
            if (day == monthEnd)
            {
                break;
            }
        }

        return new UsageHistory(
            new UsagePeriod(todaySection, hours),
            new UsagePeriod(monthSection, monthDays),
            new UsagePeriod(quarterSection, days));
    }

    private List<string> ResolveHomes() =>
        _codexHomes is { } given ? CodexHomes.NormalizeHomes(given) : CodexHomes.CodexHomePaths();

    /// <summary>The session directories that exist right now (for <c>FileSystemWatcher</c>).</summary>
    public IReadOnlyList<string> SessionDirectories() =>
        CodexHomes.CodexUsageSourcesFromHomes(ResolveHomes()).Select(s => s.Dir).Where(Directory.Exists).ToList();

    /// <summary>
    /// The candidate <c>ccusage.json</c> paths of the configured <see cref="ConfigSource"/>, existing or not, in discovery
    /// order (for a <c>FileSystemWatcher</c>). Empty for <see cref="ConfigSource.None"/>.
    /// </summary>
    public IReadOnlyList<string> ConfigWatchPaths() => ConfigLoading.WatchPaths(_config, ConfigEnvironment.Current());
}
