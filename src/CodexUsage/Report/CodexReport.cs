using CodexUsage.Aggregate;
using CodexUsage.Common;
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
    /// <summary><c>ccusage codex statusline today --json</c> (golden <c>statusline__today_json</c>)</summary>
    Today,
}

/// <param name="Kind">Report kind.</param>
/// <param name="CodexHomes">Codex home directories, in order. <c>null</c> = resolve from the
/// <c>CODEX_HOME</c> environment variable (comma separated), defaulting to <c>~/.codex</c>.</param>
/// <param name="Now">The current instant (the CLI honours <c>CCUSAGE_TEST_NOW</c>).</param>
/// <param name="TimeZone">IANA or Windows time-zone id for grouping; <c>null</c> = system local.</param>
/// <param name="Pricing">Offline = embedded pricing only; Online = fetch LiteLLM, fall back to embedded.</param>
/// <param name="Speed">The <c>--speed</c> option.</param>
/// <param name="Since">Inclusive lower date bound (<c>--since</c>), in the report time zone.</param>
/// <param name="Until">Inclusive upper date bound (<c>--until</c>), in the report time zone.</param>
public sealed record ReportRequest(
    ReportKind Kind,
    IReadOnlyList<string>? CodexHomes,
    DateTimeOffset Now,
    string? TimeZone = null,
    PricingMode Pricing = PricingMode.Offline,
    SpeedOption Speed = SpeedOption.Auto,
    DateOnly? Since = null,
    DateOnly? Until = null);

public static class CodexReport
{
    /// <summary>
    /// Returns exactly what ccusage writes to stdout for the equivalent command, including the trailing newline.
    /// </summary>
    public static string RenderJson(ReportRequest request)
    {
        // Port of lib.rs: run / statusline.rs: summarize (library entry point)
        var homes = request.CodexHomes is { } given ? CodexHomes.NormalizeHomes(given) : CodexHomes.CodexHomePaths();
        var sources = CodexHomes.CodexUsageSourcesFromHomes(homes);
        var timezone = DateUtils.ResolveTz(request.TimeZone);
        PricingMap pricing = request.Pricing == PricingMode.Offline
            ? PricingMap.LoadEmbedded()
            : PricingMap.Load(request.Pricing);
        var speed = CodexSpeed.ResolveCodexSpeed(request.Speed);

        if (request.Kind == ReportKind.Today)
        {
            // statusline.rs: summarize -- scope "today": since = until = today in the report time zone.
            var today = DateUtils.DateAtIso(request.Now.ToUnixTimeMilliseconds(), timezone);
            var window = new ReportWindow(today, today, timezone);
            var groups = Aggregator.LoadGroupsFromSources(sources, window, ReportKind.Daily, pricing);
            return StatuslineToday.Render(groups, pricing, speed);
        }
        else
        {
            var window = new ReportWindow(ToIso(request.Since), ToIso(request.Until), timezone);
            var groups = Aggregator.LoadGroupsFromSources(sources, window, request.Kind, pricing);
            return CodexJson.RenderReport(groups, request.Kind, pricing, speed);
        }
    }

    internal static IsoDate? ToIso(DateOnly? date) =>
        date is { } d ? new IsoDate(d.Year, (uint)d.Month, (uint)d.Day) : null;
}
