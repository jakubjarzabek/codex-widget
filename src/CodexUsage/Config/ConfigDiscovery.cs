using CodexUsage.Paths;

namespace CodexUsage.Config;

/// <summary>The process state config discovery reads (injectable so tests stay hermetic).</summary>
internal sealed record ConfigEnvironment(Func<string, string?> GetEnv, string? WorkingDirectory)
{
    public static ConfigEnvironment Current()
    {
        string? cwd;
        try
        {
            cwd = Directory.GetCurrentDirectory();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            cwd = null;
        }
        return new ConfigEnvironment(Environment.GetEnvironmentVariable, cwd);
    }
}

/// <summary>Result of <c>load_config_value</c>: (file, error, warnings).</summary>
internal sealed record ConfigLoadResult(ConfigFile? File, string? Error, List<string> Warnings, bool Explicit);

/// <summary>Port of ccusage-config config/discovery.rs and ccusage-cli home.rs: claude_config_dirs.</summary>
internal static class ConfigDiscovery
{
    // Port of home.rs: claude_config_dirs (the directories that hold ccusage.json, in priority order)
    public static List<string> ClaudeConfigDirs(Func<string, string?> getEnv)
    {
        string? claudeConfigDir = getEnv("CLAUDE_CONFIG_DIR");
        string? xdgConfigHome = getEnv("XDG_CONFIG_HOME");
        string? home = CodexHomes.HomeDirIn(getEnv);
        if (claudeConfigDir is not null
            && CodexHomes.ParsePaths(claudeConfigDir.Split(','), home) is { } paths)
        {
            var dirs = new List<string>();
            var seen = new HashSet<string>(PathUtil.IdentityComparer);
            foreach (string path in paths)
            {
                string dir = NormalizeClaudeConfigDir(path);
                if (seen.Add(PathUtil.PathIdentity(dir)))
                {
                    dirs.Add(dir);
                }
            }
            return dirs;
        }
        if (home is null)
        {
            return [];
        }
        string configHome = string.IsNullOrEmpty(xdgConfigHome) ? Path.Combine(home, ".config") : xdgConfigHome;
        return [Path.Combine(configHome, "claude"), Path.Combine(home, ".claude")];
    }

    // Port of home.rs: normalize_claude_config_dir (CLAUDE_CONFIG_DIR may point at the projects directory itself)
    private static string NormalizeClaudeConfigDir(string path)
    {
        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.GetFileName(trimmed) == "projects" && Directory.Exists(path))
        {
            return Path.GetDirectoryName(trimmed) ?? path;
        }
        return path;
    }

    // Port of discovery.rs: discover_config_paths
    public static List<string> DiscoverConfigPaths(ConfigEnvironment environment, bool includeWorkingDirectory)
    {
        var paths = new List<string>();
        if (includeWorkingDirectory && environment.WorkingDirectory is { } cwd)
        {
            paths.Add(Path.Combine(cwd, ".ccusage", "ccusage.json"));
        }
        paths.AddRange(ClaudeConfigDirs(environment.GetEnv).Select(dir => Path.Combine(dir, "ccusage.json")));
        return paths;
    }

    // Port of discovery.rs: load_config_value
    public static ConfigLoadResult LoadConfigValue(
        string? explicitPath, ConfigEnvironment environment, bool includeWorkingDirectory) =>
        LoadConfigPaths(
            explicitPath is not null,
            explicitPath is not null ? [explicitPath] : DiscoverConfigPaths(environment, includeWorkingDirectory));

    // Port of discovery.rs: load_config_paths (without the pi store validation, which is another agent's concern)
    public static ConfigLoadResult LoadConfigPaths(bool isExplicit, IReadOnlyList<string> paths)
    {
        var warnings = new List<string>();
        foreach (string path in paths)
        {
            string content;
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                string? decoded = CfgValue.DecodeUtf8(bytes);
                if (decoded is null)
                {
                    return new ConfigLoadResult(
                        null, ConfigError($"{path}: stream did not contain valid UTF-8"), warnings, isExplicit);
                }
                content = decoded;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException && !isExplicit)
            {
                continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                                              or ArgumentException)
            {
                return new ConfigLoadResult(null, ConfigError($"{path}: {error.Message}"), warnings, isExplicit);
            }

            var value = CfgValue.TryParse(content, out string? parseError);
            string? invalid = null;
            if (value is null)
            {
                invalid = parseError;
            }
            else if (!value.IsObject)
            {
                invalid = "$: expected an object";
            }
            if (invalid is not null)
            {
                string message = ConfigError($"{path}: {invalid}");
                if (isExplicit)
                {
                    return new ConfigLoadResult(null, message, warnings, isExplicit);
                }
                warnings.Add(message);
                continue;
            }

            try
            {
                var file = isExplicit ? ConfigLayers.Parse(value!) : ConfigLayers.ParseDiscovered(value!);
                foreach (var layer in file.Layers.Values)
                {
                    if (layer.DateError is { } dateError)
                    {
                        layer.DateError = ConfigError($"{path}: {dateError}");
                    }
                }
                file.Path = path;
                warnings.AddRange(file.Warnings.Select(warning => $"{path}: {warning}"));
                return new ConfigLoadResult(file, null, warnings, isExplicit);
            }
            catch (ConfigParseException error)
            {
                return new ConfigLoadResult(null, ConfigError($"{path}: {error.Message}"), warnings, isExplicit);
            }
        }
        return new ConfigLoadResult(null, null, warnings, isExplicit);
    }

    // Port of config.rs: config_error
    public static string ConfigError(string message) => "Invalid ccusage config: " + message;

    // Port of discovery.rs: scan_config_path
    public static string? ScanConfigPath(IReadOnlyList<string> args)
    {
        for (int index = 0; index < args.Count; index++)
        {
            string arg = args[index];
            int eq = arg.IndexOf('=');
            if (eq >= 0)
            {
                if (arg[..eq] == "--config" && eq + 1 < arg.Length)
                {
                    return arg[(eq + 1)..];
                }
            }
            else if (arg == "--config")
            {
                return index + 1 < args.Count ? args[index + 1] : null;
            }
        }
        return null;
    }
}
