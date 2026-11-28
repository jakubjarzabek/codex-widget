using CodexUsage.Aggregate;
using CodexUsage.Common;
using CodexUsage.Config;
using CodexUsage.Paths;
using CodexUsage.Pricing;
using CodexUsage.Speed;

namespace CodexUsage.Report;

public enum ReportKind
{
    /// <summary><c>ccusage codex daily --json</c></summary>
    Daily,
    /// <summary><c>ccusage codex monthly --json</c></summary>
    Monthly,
    /// <summary><c>ccusage codex statusline --json</c> (golden <c>statusline__today_json</c>)</summary>
    Today,
}

/// <summary>Where <c>ccusage.json</c> comes from.</summary>
public abstract record ConfigSource
{
    internal ConfigSource()
    {
    }

    /// <summary>Ignore <c>ccusage.json</c> (hermetic; tests).</summary>
    public static readonly ConfigSource None = new NoConfigSource();

    /// <summary>
    /// ccusage discovery: <c>&lt;cwd&gt;/.ccusage/ccusage.json</c> (only when <paramref name="includeWorkingDirectory"/>), then
    /// <c>ccusage.json</c> in each Claude config dir (<c>CLAUDE_CONFIG_DIR</c> list, else <c>$XDG_CONFIG_HOME/claude</c> or
    /// <c>~/.config/claude</c>, then <c>~/.claude</c>). The first file that exists wins; an unparseable one is skipped with a warning.
    /// </summary>
    public static ConfigSource Discover(bool includeWorkingDirectory) => new DiscoverConfigSource(includeWorkingDirectory);

    /// <summary><c>--config &lt;path&gt;</c>: a missing or invalid file is a fatal error, like in ccusage.</summary>
    public static ConfigSource Explicit(string path) => new ExplicitConfigSource(path);
}

internal sealed record NoConfigSource : ConfigSource;

internal sealed record DiscoverConfigSource(bool IncludeWorkingDirectory) : ConfigSource;

internal sealed record ExplicitConfigSource(string Path) : ConfigSource;

/// <param name="Kind">Report kind.</param>
/// <param name="CodexHomes">Codex home directories, in order. <c>null</c> = resolve from the
/// <c>CODEX_HOME</c> environment variable (comma separated), defaulting to <c>~/.codex</c>.</param>
/// <param name="Now">The current instant (the CLI honours <c>CCUSAGE_TEST_NOW</c>).</param>
/// <param name="TimeZone">IANA or Windows time-zone id for grouping (<c>--timezone</c>); <c>null</c> = config layer, then <c>TZ</c> / system local.</param>
/// <param name="Pricing">Offline = embedded pricing only (<c>--offline</c>); Online = fetch LiteLLM, fall back to embedded
/// (<c>--no-offline</c>); <c>null</c> = config <c>offline</c>, then the command default (online; the statusline is offline by default).</param>
/// <param name="Speed">The <c>--speed</c> option; <c>null</c> = config <c>codex.speed</c>, then auto.</param>
/// <param name="Since">Inclusive lower date bound (<c>--since</c>), in the report time zone; <c>null</c> = config <c>since</c>.</param>
/// <param name="Until">Inclusive upper date bound (<c>--until</c>), in the report time zone; <c>null</c> = config <c>until</c>.</param>
/// <param name="Mode">The <c>--mode</c> cost mode; <c>null</c> = config <c>mode</c>, then auto.</param>
/// <param name="Config">The <c>ccusage.json</c> source; <c>null</c> = <see cref="ConfigSource.None"/>.</param>
public sealed record ReportRequest(
    ReportKind Kind,
    IReadOnlyList<string>? CodexHomes,
    DateTimeOffset Now,
    string? TimeZone = null,
    PricingMode? Pricing = null,
    SpeedOption? Speed = null,
    DateOnly? Since = null,
    DateOnly? Until = null,
    CostMode? Mode = null,
    ConfigSource? Config = null);

/// <summary>The stdout text of a report plus what ccusage would print on stderr.</summary>
/// <param name="Json">Exactly what ccusage writes to stdout.</param>
/// <param name="ConfigPath">The <c>ccusage.json</c> that was applied, if any.</param>
/// <param name="Warnings">Config warnings (ccusage prints each as <c>WARN {warning}</c> on stderr).</param>
public sealed record RenderedReport(string Json, string? ConfigPath, IReadOnlyList<string> Warnings);

public static class CodexReport
{
    /// <summary>
    /// Returns exactly what ccusage writes to stdout for the equivalent command, including the trailing newline.
    /// Throws <see cref="ConfigException"/> where ccusage would exit with a usage error (invalid <c>--config</c>
    /// file, since later than until, unknown time zone).
    /// </summary>
    public static string RenderJson(ReportRequest request) => Render(request).Json;

    /// <summary>Same as <see cref="RenderJson"/>, also returning the config path and warnings.</summary>
    public static RenderedReport Render(ReportRequest request)
    {
        // Port of lib.rs: run / statusline.rs: summarize (library entry point)
        bool statusline = request.Kind == ReportKind.Today;
        var environment = ConfigEnvironment.Current();
        var loaded = ConfigLoading.Load(request.Config ?? ConfigSource.None, environment);
        var context = CodexConfig.Context(loaded, request.Kind);
        if (context.ConfigError() is { } configError)
        {
            throw new ConfigException(configError);
        }
        var (shared, speedOption) = CodexConfig.ResolveOptions(
            context,
            statusline,
            new CodexCliOverrides(request.Mode, request.Pricing, request.Speed, ToDay(request.Since), ToDay(request.Until)));
        CodexConfig.ValidateDateWindow(context, shared, statusline, request.Since is not null, request.Until is not null);
        var timezone = CodexConfig.ResolveTimezone(context, request.TimeZone, statusline);

        var homes = request.CodexHomes is { } given ? CodexHomes.NormalizeHomes(given) : CodexHomes.CodexHomePaths();
        var sources = CodexHomes.CodexUsageSourcesFromHomes(homes);
        PricingMap? pricing = CodexConfig.LoadPricing(shared);
        var speed = CodexSpeed.ResolveCodexSpeed(speedOption);

        JsonValue output;
        if (statusline)
        {
            // statusline.rs: summarize -- scope "range" when a window is configured, else "today" (since = until = today).
            string scope = "range";
            var window = new ReportWindow(shared.Since, shared.Until, timezone);
            if (shared.Since is null && shared.Until is null)
            {
                var today = DateUtils.DateAtIso(request.Now.ToUnixTimeMilliseconds(), timezone);
                window = new ReportWindow(today, today, timezone);
                scope = "today";
            }
            var groups = Aggregator.LoadGroupsFromSources(sources, window, ReportKind.Daily, pricing);
            output = StatuslineToday.Summarize(groups, pricing, speed, scope, null, shared.Mode);
        }
        else
        {
            var window = new ReportWindow(shared.Since, shared.Until, timezone);
            var groups = Aggregator.LoadGroupsFromSources(sources, window, request.Kind, pricing);
            output = CodexJson.ReportFromGroups(groups, request.Kind, pricing, speed, shared.Mode);
        }
        if (shared.NoCost)
        {
            StripCostJson(output);
        }
        return new RenderedReport(JsonOutput.ToPrettyOutput(output), loaded.File?.Path, context.Warnings);
    }

    // Port of output/json.rs: strip_cost_json (config `noCost`)
    private static void StripCostJson(JsonValue value)
    {
        switch (value)
        {
            case JsonObject obj:
                obj.Remove("totalCost");
                obj.Remove("costUSD");
                obj.Remove("cost");
                obj.Remove("storedCost");
                foreach (JsonValue child in obj.Map.Values)
                {
                    StripCostJson(child);
                }
                break;
            case JsonArray array:
                foreach (JsonValue child in array.Items)
                {
                    StripCostJson(child);
                }
                break;
        }
    }

    private static IsoDate? ToDay(DateOnly? date) => ToIso(date);

    internal static IsoDate? ToIso(DateOnly? date) =>
        date is { } d ? new IsoDate(d.Year, (uint)d.Month, (uint)d.Day) : null;
}
