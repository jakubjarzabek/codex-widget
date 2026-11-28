using CodexUsage.Common;
using CodexUsage.Pricing;
using CodexUsage.Report;

namespace CodexUsage.Config;

internal enum SortOrder
{
    Desc,
    Asc,
}

internal enum ColorChoice
{
    Auto,
    Always,
    Never,
}

/// <summary>Port of ccusage-cli types.rs: SharedArgs (the fields the config layers can set).</summary>
internal sealed class SharedArgs
{
    public IsoDate? Since { get; set; }
    public IsoDate? Until { get; set; }
    public bool Json { get; set; }
    public CostMode Mode { get; set; } = CostMode.Auto;
    public bool Debug { get; set; }
    public ulong DebugSamples { get; set; }
    public SortOrder? Order { get; set; }
    public bool Breakdown { get; set; }
    public bool Offline { get; set; }
    public bool OfflineSelected { get; set; }
    public ColorChoice Color { get; set; }
    public string? Jq { get; set; }
    public bool Compact { get; set; }
    public bool SingleThread { get; set; }
    public bool NoCost { get; set; }
    public SortedDictionary<string, PricingOverride> PricingOverrides { get; set; } = new(StringComparer.Ordinal);

    // Port of types.rs: SharedArgs::with_defaults
    public static SharedArgs WithDefaults() => new() { Mode = CostMode.Auto, DebugSamples = 5 };

    // Port of types.rs: SharedArgs::select_offline
    public void SelectOffline(bool offline)
    {
        Offline = offline;
        OfflineSelected = offline;
    }
}

/// <summary>Port of ccusage-cli types.rs: AgentOptions (as ResolvedAgentOptions; only the Codex speed matters here).</summary>
internal sealed record ResolvedAgentOptions(SpeedOption CodexSpeed = SpeedOption.Auto);

/// <summary>Port of config.rs: ConfigCommand</summary>
internal sealed record ConfigCommand(string Raw, string? Agent, string Report);

/// <summary>
/// Port of config.rs: ConfigContext (one loaded config file seen as the options of one command).
/// Not ported: pi stores, context thresholds, dependency views for unified reports, claude/pi/openclaw agent options.
/// </summary>
internal sealed class ConfigContext
{
    public ConfigCommand Command { get; }
    public string? Error { get; private set; }
    public SortedDictionary<string, Layer> Layers { get; }
    public List<string> Warnings { get; }

    /// <summary>The file that supplied the layers and whether it was selected with <c>--config</c> (strict).</summary>
    public (string Path, bool Strict)? ConfigOrigin { get; private set; }

    private ConfigContext(ConfigCommand command, SortedDictionary<string, Layer> layers, List<string> warnings)
    {
        Command = command;
        Layers = layers;
        Warnings = warnings;
    }

    /// <summary>For tests: a context over already parsed layers (the test helper <c>context(...)</c>).</summary>
    public static ConfigContext FromLayers(
        ConfigCommand command, SortedDictionary<string, Layer> layers, string? error = null, List<string>? warnings = null,
        (string Path, bool Strict)? origin = null) =>
        new(command, layers, warnings ?? []) { Error = error, ConfigOrigin = origin };

    // Port of config.rs: ConfigContext::from_args
    public static ConfigContext FromArgs(IReadOnlyList<string> args, ConfigEnvironment environment)
    {
        var command = ConfigCommands.Detect(args);
        if (args.Any(arg => arg is "-h" or "--help" or "-v" or "-V" or "--version"))
        {
            return Empty(command);
        }
        if (ConfigCommands.CommandTokens(args).FirstOrDefault() == "telemetry")
        {
            return Empty(command);
        }
        string? explicitPath = ConfigDiscovery.ScanConfigPath(args);
        var loaded = ConfigDiscovery.LoadConfigValue(explicitPath, environment, includeWorkingDirectory: true);
        return ForCommand(loaded, command);
    }

    /// <summary>
    /// The context of <paramref name="command"/> over an already loaded config
    /// (the second half of <c>from_args</c>: errors of a discovered file become warnings for <c>statusline</c>).
    /// </summary>
    public static ConfigContext ForCommand(ConfigLoadResult loaded, ConfigCommand command)
    {
        var context = new ConfigContext(command, new SortedDictionary<string, Layer>(StringComparer.Ordinal), [.. loaded.Warnings])
        {
            Error = loaded.Error,
        };
        if (!loaded.Explicit && command.Report == "statusline" && context.Error is { } error)
        {
            context.Warnings.Add(error);
            context.Error = null;
        }
        if (loaded.File is { } file)
        {
            foreach (var (path, layer) in file.Layers)
            {
                context.Layers[path] = layer;
            }
            context.ConfigOrigin = (file.Path, loaded.Explicit);
        }
        return context;
    }

    private static ConfigContext Empty(ConfigCommand command) =>
        new(command, new SortedDictionary<string, Layer>(StringComparer.Ordinal), []);

    // Port of config.rs: ConfigContext::option_paths
    public List<string> OptionPaths()
    {
        string report = Command.Report;
        var paths = new List<string> { "defaults" };
        if (Command.Agent is { } agent)
        {
            paths.AddRange(
            [
                $"commands.{report}",
                $"commands.{Command.Raw}",
                $"commands.{agent}:{report}",
                $"{agent}.defaults",
                $"{agent}.commands.{report}",
            ]);
        }
        else
        {
            paths.Add($"commands.{Command.Raw}");
        }
        return paths;
    }

    // Port of config.rs: ConfigContext::option_maps
    public List<Layer> OptionMaps()
    {
        if (Layers.Count == 0)
        {
            return [];
        }
        return OptionPaths().Where(Layers.ContainsKey).Select(path => Layers[path]).ToList();
    }

    // Port of config.rs: ConfigContext::timezone_setting
    // (shared.timezone and statusline.timezone read the same `timezone` key, so one lookup serves both.)
    public (string Path, string Value)? TimezoneSetting()
    {
        var paths = OptionPaths();
        for (int index = paths.Count - 1; index >= 0; index--)
        {
            if (Layers.TryGetValue(paths[index], out var layer) && layer.GetString("timezone") is { } value)
            {
                return (paths[index], value);
            }
        }
        return null;
    }

    // Port of apply.rs: CliConfig::timezone
    public string? Timezone() => TimezoneSetting()?.Value;

    // Port of apply.rs: CliConfig::timezone_config_field
    public string? TimezoneConfigField()
    {
        if (ConfigOrigin is not { } origin || TimezoneSetting() is not { } setting)
        {
            return null;
        }
        return $"{origin.Path}: {setting.Path}.timezone";
    }

    // Port of apply.rs: CliConfig::config_error (the pi store part is not ported)
    public string? ConfigError()
    {
        if (Error is not null)
        {
            return Error;
        }
        if (Command.Report != "statusline")
        {
            foreach (var layer in OptionMaps())
            {
                if (layer.DateError is { } dateError)
                {
                    return dateError;
                }
            }
        }
        return null;
    }

    // Port of config.rs: warn_discovered_statusline_field
    private bool WarnDiscoveredStatuslineField(string path, string field, string message)
    {
        if (ConfigOrigin is not { Strict: false } origin)
        {
            return false;
        }
        Warnings.Add($"Invalid ccusage config field: {origin.Path}: {path}.{field}: {message}");
        return true;
    }

    // Port of apply.rs: CliConfig::recover_statusline_timezone. `isValid` stands for `value.parse::<ReportTimezone>()`.
    public (string? Timezone, string? Error) RecoverStatuslineTimezone(
        string rejected, string error, Func<string, bool> isValid)
    {
        var paths = OptionPaths();
        for (int index = paths.Count - 1; index >= 0; index--)
        {
            string path = paths[index];
            if (!Layers.TryGetValue(path, out var layer) || layer.GetString("timezone") is not { } value)
            {
                continue;
            }
            if (value != rejected && isValid(value))
            {
                return (value, null);
            }
            string message = $"unknown IANA timezone '{value}'";
            if (!WarnDiscoveredStatuslineField(path, "timezone", message))
            {
                return (null, error);
            }
        }
        return (null, null);
    }

    private static int? LastIndexWith(List<(string Path, Layer Layer)> layers, string key)
    {
        int index = layers.FindLastIndex(entry => entry.Layer.Get(key) is not null);
        return index >= 0 ? index : null;
    }

    // Port of apply.rs: CliConfig::recover_statusline_window
    public bool RecoverStatuslineWindow(SharedArgs shared, bool sinceFlag, bool untilFlag, string message)
    {
        if (ConfigOrigin is not { Strict: false } origin)
        {
            return false;
        }
        var layers = new List<(string Path, Layer Layer)>();
        foreach (string path in OptionPaths())
        {
            if (Layers.TryGetValue(path, out var layer))
            {
                layers.Add((path, layer));
            }
        }
        int? since = null;
        int? until = null;
        if (!sinceFlag)
        {
            since = LastIndexWith(layers, "since");
        }
        if (!untilFlag)
        {
            until = LastIndexWith(layers, "until");
        }
        if (since is null && until is null)
        {
            return false;
        }
        int firstSource = Math.Min(since ?? int.MaxValue, until ?? int.MaxValue);
        string sincePath = since is { } si ? $"{layers[si].Path}.since" : "--since";
        string untilPath = until is { } ui ? $"{layers[ui].Path}.until" : "--until";

        void Warn(string field, string pairedWith, string text) =>
            Warnings.Add($"Invalid ccusage config field: {origin.Path}: {field}: {text} (paired with {pairedWith})");

        var (warnField, paired) = sinceFlag ? (untilPath, sincePath) : (sincePath, untilPath);
        Warn(warnField, paired, message);

        (IsoDate Since, IsoDate Until)? fallback = null;
        for (int index = firstSource - 1; index >= 0; index--)
        {
            var (path, layer) = layers[index];
            if (layer.GetDate("since") is not { } layerSince || layer.GetDate("until") is not { } layerUntil)
            {
                continue;
            }
            if (ConfigSchema.CompareDates(layerSince, layerUntil) > 0)
            {
                Warn(
                    $"{path}.since",
                    $"{path}.until",
                    $"The --since date '{ConfigSchema.FormatDateBound(layerSince)}' is later than the --until date '{ConfigSchema.FormatDateBound(layerUntil)}'.");
                continue;
            }
            bool compatible =
                (!sinceFlag || shared.Since is not { } flagSince || ConfigSchema.CompareDates(flagSince, layerUntil) <= 0)
                && (!untilFlag || shared.Until is not { } flagUntil || ConfigSchema.CompareDates(layerSince, flagUntil) <= 0);
            if (compatible)
            {
                fallback = (layerSince, layerUntil);
                break;
            }
        }
        if (!sinceFlag)
        {
            shared.Since = fallback?.Since;
        }
        if (!untilFlag)
        {
            shared.Until = fallback?.Until;
        }
        return true;
    }

    // Port of apply.rs: CliConfig::agent_options (codex only)
    public ResolvedAgentOptions AgentOptions(string agent)
    {
        var resolved = new ResolvedAgentOptions();
        if (agent != "codex")
        {
            return resolved;
        }
        foreach (var options in OptionMaps())
        {
            if (options.GetString("speed") is { } speed)
            {
                resolved = resolved with { CodexSpeed = ParseSpeed(speed) };
            }
        }
        return resolved;
    }

    // Port of convert.rs: From<ConfigCodexSpeed> for CodexSpeed
    private static SpeedOption ParseSpeed(string speed) => speed switch
    {
        "standard" => SpeedOption.Standard,
        "fast" => SpeedOption.Fast,
        "flex" => SpeedOption.Flex,
        _ => SpeedOption.Auto,
    };

    // Port of apply.rs: apply_config_to_shared (pi stores excluded)
    public void ApplyShared(SharedArgs shared)
    {
        foreach (var options in OptionMaps())
        {
            ApplySharedOptions(shared, options);
        }
    }

    // Port of apply.rs: apply_shared_options
    private static void ApplySharedOptions(SharedArgs shared, Layer options)
    {
        if (options.GetDate("since") is { } since)
        {
            shared.Since = since;
        }
        if (options.GetDate("until") is { } until)
        {
            shared.Until = until;
        }
        if (options.GetBool("json") is { } json)
        {
            shared.Json = json;
        }
        if (options.GetString("mode") is { } mode)
        {
            shared.Mode = mode switch
            {
                "calculate" => CostMode.Calculate,
                "display" => CostMode.Display,
                _ => CostMode.Auto,
            };
        }
        if (options.GetBool("debug") is { } debug)
        {
            shared.Debug = debug;
        }
        if (options.Get("debugSamples") is { Kind: CfgKind.UInt } debugSamples)
        {
            shared.DebugSamples = debugSamples.UIntValue;
        }
        if (options.GetString("order") is { } order)
        {
            shared.Order = order == "desc" ? SortOrder.Desc : SortOrder.Asc;
        }
        if (options.GetBool("breakdown") is { } breakdown)
        {
            shared.Breakdown = breakdown;
        }
        if (options.GetBool("offline") is { } offline)
        {
            shared.SelectOffline(offline);
        }
        if (options.GetBool("noOffline") == true)
        {
            shared.SelectOffline(false);
        }
        if (options.GetBool("color") == true)
        {
            shared.Color = ColorChoice.Always;
        }
        if (options.GetBool("noColor") == true)
        {
            shared.Color = ColorChoice.Never;
        }
        if (options.GetString("jq") is { } jq)
        {
            shared.Jq = jq;
        }
        if (options.GetBool("compact") is { } compact)
        {
            shared.Compact = compact;
        }
        if (options.GetBool("singleThread") is { } singleThread)
        {
            shared.SingleThread = singleThread;
        }
        if (options.GetBool("noCost") is { } noCost)
        {
            shared.NoCost = noCost;
        }
        if (options.Get("pricingOverrides") is { } pricingOverrides)
        {
            ConfigPricing.MergePricingOverrides(shared.PricingOverrides, pricingOverrides);
        }
    }
}

/// <summary>Port of config/pricing.rs</summary>
internal static class ConfigPricing
{
    // Port of pricing.rs: merge_pricing_overrides (field-level merge per model key, keys kept raw)
    public static void MergePricingOverrides(SortedDictionary<string, PricingOverride> current, CfgValue incoming)
    {
        foreach (var (model, value) in incoming.Fields)
        {
            current.TryGetValue(model, out var entry);
            current[model] = MergeOverrideFields(entry ?? new PricingOverride(), value);
        }
    }

    // Port of pricing.rs: merge_override_fields
    public static PricingOverride MergeOverrideFields(PricingOverride target, CfgValue source)
    {
        double? F(string key) => source.Fields.TryGetValue(key, out var v) && !v.IsNull ? ConfigSchema.AsF64(v) : null;
        ulong? maxInputTokens = source.Fields.TryGetValue("maxInputTokens", out var max) && max.Kind == CfgKind.UInt
            ? max.UIntValue
            : null;
        return target with
        {
            InputCostPerToken = F("inputCostPerToken") ?? target.InputCostPerToken,
            OutputCostPerToken = F("outputCostPerToken") ?? target.OutputCostPerToken,
            CacheCreationInputTokenCost = F("cacheCreationInputTokenCost") ?? target.CacheCreationInputTokenCost,
            CacheCreationInputTokenCostAbove1hr =
                F("cacheCreationInputTokenCostAbove1hr") ?? target.CacheCreationInputTokenCostAbove1hr,
            CacheReadInputTokenCost = F("cacheReadInputTokenCost") ?? target.CacheReadInputTokenCost,
            InputCostPerTokenAbove200kTokens =
                F("inputCostPerTokenAbove200kTokens") ?? target.InputCostPerTokenAbove200kTokens,
            OutputCostPerTokenAbove200kTokens =
                F("outputCostPerTokenAbove200kTokens") ?? target.OutputCostPerTokenAbove200kTokens,
            CacheCreationInputTokenCostAbove200kTokens =
                F("cacheCreationInputTokenCostAbove200kTokens") ?? target.CacheCreationInputTokenCostAbove200kTokens,
            CacheReadInputTokenCostAbove200kTokens =
                F("cacheReadInputTokenCostAbove200kTokens") ?? target.CacheReadInputTokenCostAbove200kTokens,
            MaxInputTokens = maxInputTokens ?? target.MaxInputTokens,
            FastMultiplier = F("fastMultiplier") ?? target.FastMultiplier,
            FlexMultiplier = F("flexMultiplier") ?? target.FlexMultiplier,
        };
    }
}

/// <summary>Port of discovery.rs: detect_config_command and the parser's command_tokens.</summary>
internal static class ConfigCommands
{
    // Port of options.rs: option(...).takes_value (OptionArity Value | CommandDependent)
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "-s", "--since", "-u", "--until", "--last", "-m", "--mode", "--debug-samples", "-o", "--order", "-z",
        "--timezone", "-q", "--jq", "--config", "-p", "--project", "--project-aliases", "-w", "--start-of-week",
        "-i", "--id", "-t", "--token-limit", "-n", "--session-length", "-B", "--visual-burn-rate", "--cost-source",
        "--refresh-interval", "--context-low-threshold", "--context-medium-threshold", "--speed", "--pi-path",
        "--pi-agent-dir", "--open-claw-path", "--sections",
    };

    private static bool OptionTakesValue(string arg)
    {
        int eq = arg.IndexOf('=');
        return ValueOptions.Contains(eq >= 0 ? arg[..eq] : arg);
    }

    // Port of options.rs: invocation_arguments
    private static IEnumerable<string> InvocationArguments(IReadOnlyList<string> args)
    {
        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index];
            if (OptionTakesValue(arg) && !arg.Contains('='))
            {
                index++;
            }
            yield return arg;
        }
    }

    // Port of options.rs: command_tokens
    public static List<string> CommandTokens(IReadOnlyList<string> args) =>
        InvocationArguments(args).Where(arg => !arg.StartsWith('-')).ToList();

    // Port of options.rs: command_has_flag
    public static bool CommandHasFlag(IReadOnlyList<string> args, params string[] names) =>
        InvocationArguments(args).Any(arg =>
        {
            int eq = arg.IndexOf('=');
            return Array.IndexOf(names, eq >= 0 ? arg[..eq] : arg) >= 0;
        });

    // Port of discovery.rs: detect_config_command
    public static ConfigCommand Detect(IReadOnlyList<string> args)
    {
        var tokens = CommandTokens(args);
        if (tokens.Count == 0)
        {
            return new ConfigCommand("daily", null, "daily");
        }
        string first = tokens[0];
        if (ConfigAgents.FromColonCommand(first) is { } colon)
        {
            return new ConfigCommand($"{colon.Agent} {colon.Report}", colon.Agent, colon.Report);
        }
        if (ConfigAgents.IsBuiltIn(first))
        {
            string report = tokens.Count > 1 && IsReportCommand(tokens[1]) ? tokens[1] : "daily";
            return new ConfigCommand($"{first} {report}", first, report);
        }
        if (first == "blocks" || (first == "session" && CommandHasFlag(args, "--id", "-i")))
        {
            return new ConfigCommand($"claude {first}", "claude", first);
        }
        return new ConfigCommand(first, null, first);
    }

    private static bool IsReportCommand(string command) =>
        command is "daily" or "monthly" or "weekly" or "session" or "blocks" or "statusline";
}
