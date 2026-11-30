using System.Globalization;
using CodexUsage.Common;
using CodexUsage.Config;
using CodexUsage.Tests.Paths;

namespace CodexUsage.Tests.Config;

/// <summary>Helpers shared by the config tests. Nothing here reads the real environment or the real user config.</summary>
internal static class ConfigTestSupport
{
    internal static string? DateText(DateOnly? d) => d?.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    public static CfgValue Json(string raw)
    {
        var value = CfgValue.TryParse(raw, out string? error);
        Assert.True(value is not null, error);
        return value!;
    }

    /// <summary>A hermetic environment: only the given variables exist, there is no working directory.</summary>
    public static ConfigEnvironment Env(params (string Name, string? Value)[] variables)
    {
        var map = variables.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal);
        return new ConfigEnvironment(name => map.GetValueOrDefault(name), null);
    }

    public static ConfigEnvironment EnvWith(string claudeConfigDir) => Env(("CLAUDE_CONFIG_DIR", claudeConfigDir));

    /// <summary>Port of the Rust test helper <c>context(value, raw, agent, report)</c> (an explicit file, parsed strictly).</summary>
    public static ConfigContext Context(string raw, string rawCommand, string? agent, string report)
    {
        var command = new ConfigCommand(rawCommand, agent, report);
        try
        {
            var file = ConfigLayers.Parse(Json(raw));
            return ConfigContext.FromLayers(command, file.Layers, null, file.Warnings);
        }
        catch (ConfigParseException error)
        {
            return ConfigContext.FromLayers(
                command, new SortedDictionary<string, Layer>(StringComparer.Ordinal), ConfigDiscovery.ConfigError(error.Message));
        }
    }

    /// <summary>Port of the Rust test helper <c>config_context_for_command</c>: writes ccusage.json and passes --config.</summary>
    public static ConfigContext ContextForCommand(string raw, params string[] command)
    {
        using var dir = new TempDir();
        string path = dir.WriteFile("ccusage.json", raw);
        var args = command.Concat(["--config", path]).ToList();
        return ConfigContext.FromArgs(args, Env());
    }

    public static ConfigContext ContextFromJson(string raw) => ContextForCommand(raw, "daily");

    public static void AssertConfigError(ConfigContext config, string detail)
    {
        string? error = config.ConfigError();
        Assert.NotNull(error);
        Assert.StartsWith("Invalid ccusage config: ", error, StringComparison.Ordinal);
        Assert.Contains("ccusage.json:", error, StringComparison.Ordinal);
        Assert.EndsWith(detail, error, StringComparison.Ordinal);
    }
}
