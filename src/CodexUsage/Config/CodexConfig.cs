using CodexUsage.Common;
using CodexUsage.Pricing;
using CodexUsage.Report;

namespace CodexUsage.Config;

/// <summary>
/// A problem ccusage would report as a usage error (exit code 2): an invalid explicit config, a bad date window or
/// an unknown time zone.
/// </summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>What the caller asked for explicitly (CLI flags); <c>null</c> = not given, so the config layers decide.</summary>
internal sealed record CodexCliOverrides(
    CostMode? Mode = null,
    PricingMode? Pricing = null,
    SpeedOption? Speed = null,
    IsoDate? Since = null,
    IsoDate? Until = null,
    string? TimeZone = null);

/// <summary>
/// How <c>ccusage codex daily|monthly|statusline</c> combines the config layers with the command line:
/// parser.rs (parse_codex_command, parse_extra_command, validate_date_window, resolve_timezone) and
/// source.rs (ReportPricing::for_load).
/// </summary>
internal static class CodexConfig
{
    // The config "report" of each command: `codex daily`, `codex monthly` and `codex statusline`.
    public static string ReportName(ReportKind kind) => kind switch
    {
        ReportKind.Daily => "daily",
        ReportKind.Monthly => "monthly",
        _ => "statusline",
    };

    // Port of discovery.rs: detect_config_command for `codex <report>`
    public static ConfigContext Context(ConfigLoadResult loaded, ReportKind kind)
    {
        string report = ReportName(kind);
        return ConfigContext.ForCommand(loaded, new ConfigCommand($"codex {report}", "codex", report));
    }

    // Port of parser.rs: RootOptions::shared(config, offline_by_default) + the flag application of parse_codex_command.
    // Codex statusline is offline by default (agents.rs: CODEX_STATUSLINE), the daily / monthly reports are not.
    public static (SharedArgs Shared, SpeedOption Speed) ResolveOptions(
        ConfigContext context, bool statusline, CodexCliOverrides cli)
    {
        var shared = SharedArgs.WithDefaults();
        shared.Offline = statusline;
        context.ApplyShared(shared);
        if (cli.Since is { } since)
        {
            shared.Since = since;
        }
        if (cli.Until is { } until)
        {
            shared.Until = until;
        }
        if (cli.Mode is { } mode)
        {
            shared.Mode = mode;
        }
        if (cli.Pricing is { } pricing)
        {
            shared.SelectOffline(pricing == PricingMode.Offline);
        }
        SpeedOption speed = cli.Speed ?? context.AgentOptions("codex").CodexSpeed;
        return (shared, speed);
    }

    // Port of values.rs: validate_date_window (the codex statusline may recover from a bad configured window)
    public static void ValidateDateWindow(
        ConfigContext context, SharedArgs shared, bool statusline, bool sinceFlag, bool untilFlag)
    {
        if (shared.Since is not { } since || shared.Until is not { } until
            || ConfigSchema.CompareDates(since, until) <= 0)
        {
            return;
        }
        string message =
            $"The --since date '{ConfigSchema.FormatDateBound(since)}' is later than the --until date '{ConfigSchema.FormatDateBound(until)}'.";
        if (statusline && !(sinceFlag && untilFlag)
            && context.RecoverStatuslineWindow(shared, sinceFlag, untilFlag, message))
        {
            return;
        }
        throw new ConfigException(message);
    }

    /// <summary>Port of types.rs: ReportTimezone::from_str. False for names jiff would reject.</summary>
    public static bool TryResolveTimezone(string name, out TimeZoneInfo zone)
    {
        try
        {
            zone = DateUtils.ResolveTz(name);
            return true;
        }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException
                                          or ArgumentException or System.Security.SecurityException)
        {
            zone = TimeZoneInfo.Utc;
            return false;
        }
    }

    // Port of values.rs: resolve_timezone. `cliTimeZone` is --timezone; otherwise the config decides; null = system zone.
    public static TimeZoneInfo ResolveTimezone(ConfigContext context, string? cliTimeZone, bool statusline)
    {
        string? value = cliTimeZone ?? context.Timezone();
        if (value is null)
        {
            return DateUtils.ResolveTz(null);
        }
        if (TryResolveTimezone(value, out var zone))
        {
            return zone;
        }
        string field = cliTimeZone is not null
            ? "--timezone"
            : context.TimezoneConfigField() is { } configField
                ? "ccusage config field " + configField
                : "ccusage config field timezone";
        string error =
            $"Invalid value for {field} '{value}'. Expected an IANA timezone name such as UTC or America/New_York, or 'local' for the system timezone.";
        if (!statusline || cliTimeZone is not null)
        {
            throw new ConfigException(error);
        }
        var (recovered, recoverError) = context.RecoverStatuslineTimezone(value, error, name => TryResolveTimezone(name, out _));
        if (recoverError is not null)
        {
            throw new ConfigException(recoverError);
        }
        return recovered is not null ? DateUtils.ResolveTz(recovered) : DateUtils.ResolveTz(null);
    }

    // Port of source.rs: ReportPricing::for_load (Display = no pricing at all) + PricingMap::load_with_overrides
    public static PricingMap? LoadPricing(SharedArgs shared)
    {
        if (shared.Mode == CostMode.Display)
        {
            return null;
        }
        PricingMap map = shared.Offline ? PricingMap.LoadEmbedded() : PricingMap.Load(PricingMode.Online);
        return shared.PricingOverrides.Count == 0 ? map : map.WithUserOverrides(shared.PricingOverrides);
    }
}

/// <summary>Loads the config file a <see cref="ConfigSource"/> selects (discovery.rs: load_config_value).</summary>
internal static class ConfigLoading
{
    public static ConfigLoadResult Load(ConfigSource source, ConfigEnvironment environment) => source switch
    {
        DiscoverConfigSource discover => ConfigDiscovery.LoadConfigValue(null, environment, discover.IncludeWorkingDirectory),
        ExplicitConfigSource explicitSource => ConfigDiscovery.LoadConfigValue(explicitSource.Path, environment, true),
        _ => new ConfigLoadResult(null, null, [], false),
    };

    /// <summary>The candidate <c>ccusage.json</c> paths (existing or not), for a file system watcher.</summary>
    public static IReadOnlyList<string> WatchPaths(ConfigSource source, ConfigEnvironment environment) => source switch
    {
        DiscoverConfigSource discover => ConfigDiscovery
            .DiscoverConfigPaths(environment, discover.IncludeWorkingDirectory)
            .Select(Path.GetFullPath)
            .ToList(),
        ExplicitConfigSource explicitSource => [Path.GetFullPath(explicitSource.Path)],
        _ => [],
    };
}
