using CodexUsage.Common;
using CodexUsage.Config;
using CodexUsage.Pricing;
using CodexUsage.Report;
using CodexUsage.Tests.Paths;
using static CodexUsage.Tests.Config.ConfigTestSupport;

namespace CodexUsage.Tests.Config;

// Ports of ccusage-config/src/config/tests.rs (the parts that matter for `ccusage codex ...`)
public class ConfigRustTests
{
    private static string[] Args(params string[] values) => values;

    [Fact]
    public void MalformedDiscoveredFilesWarnAndContinueDiscovery()
    {
        foreach (string raw in new[] { "", "[]", "null", "{", "{\"defaults\":{},}", "// comment" })
        {
            using var dir = new TempDir();
            string first = dir.WriteFile("first.json", raw);
            string second = dir.WriteFile("second.json", "{\"defaults\":{\"offline\":true,\"json\":true}}");
            var loaded = ConfigDiscovery.LoadConfigPaths(false, [first, second]);
            Assert.True(loaded.Error is null, $"{raw}: {loaded.Error}");
            Assert.Equal(second, loaded.File!.Path);
            Assert.Equal(true, loaded.File.Layers["defaults"].GetBool("offline"));
            Assert.Single(loaded.Warnings);
            Assert.Contains("first.json", loaded.Warnings[0], StringComparison.Ordinal);
            var strict = ConfigDiscovery.LoadConfigPaths(true, [first]);
            Assert.Null(strict.File);
            Assert.NotNull(strict.Error);
        }
    }

    [Fact]
    public void MissingDiscoveredFilesAreSkippedSilentlyButAMissingExplicitFileIsAnError()
    {
        using var dir = new TempDir();
        string missing = dir.PathOf("nope.json");
        var discovered = ConfigDiscovery.LoadConfigPaths(false, [missing]);
        Assert.Null(discovered.File);
        Assert.Null(discovered.Error);
        Assert.Empty(discovered.Warnings);
        var strict = ConfigDiscovery.LoadConfigPaths(true, [missing]);
        Assert.Contains("nope.json", strict.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreadableDiscoveredConfigDoesNotSelectAnotherFile()
    {
        using var dir = new TempDir();
        string lower = dir.WriteFile("lower.json", "{\"defaults\":{\"json\":true}}");
        string selected = dir.CreateDirAll("selected.json");
        var loaded = ConfigDiscovery.LoadConfigPaths(false, [selected, lower]);
        Assert.Null(loaded.File);
        Assert.Contains("selected.json", loaded.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void DiscoveredConfigRetainsValidFieldsWithoutFallingThrough()
    {
        using var dir = new TempDir();
        string selected = dir.WriteFile(
            "selected.json",
            "{\"defaults\":{\"json\":true,\"timezone\":\"Asia/Tokyo\",\"mode\":\"Calculate\",\"pricingOverrides\":{\"sample\":{\"inputCostPerToken\":0.1,\"outputCostPerToken\":\"bad\"}}},\"commands\":{\"weekly\":{\"startOfWeek\":\"Sunday\"}}}");
        string lower = dir.WriteFile("lower.json", "{\"defaults\":{\"json\":false,\"timezone\":\"UTC\"}}");
        var loaded = ConfigDiscovery.LoadConfigPaths(false, [selected, lower]);
        Assert.Null(loaded.Error);
        var defaults = loaded.File!.Layers["defaults"];
        Assert.Equal(true, defaults.GetBool("json"));
        Assert.Equal("Asia/Tokyo", defaults.GetString("timezone"));
        var overrides = new SortedDictionary<string, PricingOverride>(StringComparer.Ordinal);
        ConfigPricing.MergePricingOverrides(overrides, defaults.Get("pricingOverrides")!);
        Assert.Equal(0.1, overrides["sample"].InputCostPerToken);
        Assert.Null(overrides["sample"].OutputCostPerToken);
        Assert.Equal(3, loaded.Warnings.Count);
        foreach (string path in new[]
                 {
                     "defaults.mode", "defaults.pricingOverrides.sample.outputCostPerToken", "commands.weekly.startOfWeek",
                 })
        {
            Assert.Contains(loaded.Warnings, warning => warning.Contains(path, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void InvalidDiscoveredBlockLimitsDropOnlyTheField()
    {
        foreach (var (field, value) in new[]
                 {
                     ("tokenLimit", "0"), ("tokenLimit", "\"0\""), ("tokenLimit", "\"abc\""), ("sessionLength", "0"),
                     ("sessionLength", "-1"), ("sessionLength", "1e300"), ("sessionLength", "\"NaN\""),
                 })
        {
            using var dir = new TempDir();
            string selected = dir.WriteFile(
                "selected.json", $"{{\"commands\":{{\"blocks\":{{\"{field}\":{value},\"active\":true,\"json\":true}}}}}}");
            var loaded = ConfigDiscovery.LoadConfigPaths(false, [selected]);
            Assert.Null(loaded.Error);
            var layer = loaded.File!.Layers["commands.blocks"];
            Assert.Equal(true, layer.GetBool("active"));
            Assert.Equal(true, layer.GetBool("json"));
            Assert.Null(layer.Get(field));
            Assert.Single(loaded.Warnings);
            Assert.Contains($"commands.blocks.{field}", loaded.Warnings[0], StringComparison.Ordinal);
            Assert.Contains("selected.json", loaded.Warnings[0], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidExplicitBlockLimitsAreErrors()
    {
        foreach (var (field, value) in new[]
                 {
                     ("tokenLimit", "0"), ("tokenLimit", "\"abc\""), ("sessionLength", "0"), ("sessionLength", "-1"),
                     ("sessionLength", "1e300"),
                 })
        {
            using var dir = new TempDir();
            string selected = dir.WriteFile("selected.json", $"{{\"commands\":{{\"blocks\":{{\"{field}\":{value},\"json\":true}}}}}}");
            var loaded = ConfigDiscovery.LoadConfigPaths(true, [selected]);
            Assert.Null(loaded.File);
            Assert.Contains($"commands.blocks.{field}", loaded.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NumericZeroTokenLimitReportsThePositiveLimitRequirement()
    {
        using var dir = new TempDir();
        string selected = dir.WriteFile("selected.json", "{\"commands\":{\"blocks\":{\"tokenLimit\":0}}}");
        var loaded = ConfigDiscovery.LoadConfigPaths(false, [selected]);
        Assert.Contains("Expected max or a positive whole number", loaded.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public void TokenLimitsAcceptNumbersAndStrings()
    {
        foreach (string raw in new[] { "{\"commands\":{\"blocks\":{\"tokenLimit\":500000}}}", "{\"commands\":{\"blocks\":{\"tokenLimit\":\"500000\"}}}" })
        {
            var config = ContextForCommand(raw, "blocks");
            Assert.Null(config.ConfigError());
        }
    }

    [Fact]
    public void DiscoveredDateErrorsOnlyAffectCommandsReadingTheLayer()
    {
        using var dir = new TempDir();
        dir.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"mode\":\"a.since:\",\"json\":true},\"commands\":{\"weekly\":{\"since\":\"nope\"}}}");
        var env = EnvWith(dir.Root);
        foreach (var command in new[]
                 {
                     Args("daily"), Args("monthly"), Args("session"), Args("claude", "session"), Args("codex", "daily"),
                     Args("statusline"),
                 })
        {
            var context = ConfigContext.FromArgs(command, env);
            Assert.True(context.ConfigError() is null, $"{string.Join(' ', command)}: {context.ConfigError()}");
            var shared = SharedArgs.WithDefaults();
            context.ApplyShared(shared);
            Assert.True(shared.Json);
        }
        foreach (var command in new[] { Args("weekly"), Args("codex", "weekly") })
        {
            var context = ConfigContext.FromArgs(command, env);
            Assert.Contains("commands.weekly.since", context.ConfigError(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void DiscoveredDefaultDateErrorsAreFatalExceptForStatusline()
    {
        foreach (string field in new[] { "since", "until" })
        {
            using var dir = new TempDir();
            dir.WriteFile("ccusage.json", $"{{\"defaults\":{{\"{field}\":\"nope\"}}}}");
            var env = EnvWith(dir.Root);
            Assert.NotNull(ConfigContext.FromArgs(Args("daily"), env).ConfigError());
            Assert.Null(ConfigContext.FromArgs(Args("statusline"), env).ConfigError());
            Assert.Null(ConfigContext.FromArgs(Args("codex", "statusline"), env).ConfigError());
        }
    }

    [Fact]
    public void UnknownKeysWarnWithoutDiscardingValidOptions()
    {
        var config = ContextFromJson(
            "{\"defaults\":{\"json\":true,\"jsoon\":true,\"pricingOverrides\":{\"model\":{\"inputCostPerToken\":0.1,\"inputPrice\":9}}},\"commands\":{\"blocks\":{\"live\":true}},\"cluade\":{}}");
        Assert.Null(config.ConfigError());
        var shared = SharedArgs.WithDefaults();
        config.ApplyShared(shared);
        Assert.True(shared.Json);
        Assert.Equal(0.1, shared.PricingOverrides["model"].InputCostPerToken);
        foreach (string path in new[] { "defaults.jsoon", "defaults.pricingOverrides.model.inputPrice", "commands.blocks.live", "cluade" })
        {
            Assert.Contains(config.Warnings, warning => warning.EndsWith(path, StringComparison.Ordinal));
        }
        Assert.Equal(4, config.Warnings.Count);
    }

    [Fact]
    public void ExplicitConfigRejectsWrongTypesAndBadEnumsWithPaths()
    {
        foreach (var (raw, path) in new[]
                 {
                     ("{\"defaults\":{\"json\":\"yes\"}}", "defaults.json"),
                     ("{\"commands\":{\"daily\":{\"mode\":\"invalid\"}}}", "commands.daily.mode"),
                     ("{\"commands\":{\"statusline\":{\"contextLowThreshold\":256}}}", "commands.statusline.contextLowThreshold"),
                     ("{\"defaults\":{\"pricingOverrides\":{\"model\":{\"inputCostPerToken\":\"cheap\"}}}}",
                      "defaults.pricingOverrides.model.inputCostPerToken"),
                 })
        {
            var config = ContextFromJson(raw);
            string? error = config.ConfigError();
            Assert.NotNull(error);
            Assert.Contains(path, error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ExplicitConfigRejectsBrokenAndMissingFiles()
    {
        using var dir = new TempDir();
        dir.WriteFile("broken.json", "{");
        foreach (string name in new[] { "broken.json", "missing.json" })
        {
            var config = ConfigContext.FromArgs(Args("daily", "--config", dir.PathOf(name)), Env());
            Assert.Contains(name, config.ConfigError(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TelemetryPreferencesSkipExplicitConfigLoading()
    {
        using var dir = new TempDir();
        string path = dir.WriteFile("broken.json", "{");
        Assert.Null(ConfigContext.FromArgs(Args("--config", path, "telemetry", "disable"), Env()).ConfigError());
        Assert.Contains(
            "broken.json", ConfigContext.FromArgs(Args("--config", path, "daily"), Env()).ConfigError(), StringComparison.Ordinal);
    }

    [Fact]
    public void ColonCommandsSelectOnlyRegisteredReports()
    {
        foreach (var (name, agent) in new (string, string?)[]
                 {
                     ("codex:daily", "codex"), ("claude:statusline", "claude"), ("codex:weekly", "codex"), ("unknown:daily", null),
                 })
        {
            Assert.Equal(agent, ConfigCommands.Detect([name]).Agent);
        }
    }

    [Fact]
    public void LegacyClaudeCommandsSelectClaudeLayers()
    {
        foreach (var (args, expected) in new (string[], string?)[]
                 {
                     (["blocks"], "claude"), (["session", "--id", "target"], "claude"), (["session", "--id=target"], "claude"),
                     (["session", "-i", "target"], "claude"), (["session"], null), (["session", "--jq", "--id"], null),
                 })
        {
            Assert.Equal(expected, ConfigCommands.Detect(args).Agent);
        }
    }

    [Fact]
    public void AppliesSchemaBackedSharedOptions()
    {
        var config = Context(
            """
            {"defaults":{"since":"2026-01-01","until":"2026-01-31","json":true,"mode":"calculate","debug":true,
            "debugSamples":9,"order":"desc","breakdown":true,"offline":true,"noOffline":true,"color":true,"noColor":true,
            "timezone":"Asia/Tokyo","jq":".totals","compact":true,"singleThread":true,"noCost":true}}
            """,
            "daily", null, "daily");
        var shared = new SharedArgs();
        config.ApplyShared(shared);
        Assert.Equal("20260101", ConfigTestSupport.DateText(shared.Since));
        Assert.Equal("20260131", ConfigTestSupport.DateText(shared.Until));
        Assert.True(shared.Json);
        Assert.Equal(CostMode.Calculate, shared.Mode);
        Assert.True(shared.Debug);
        Assert.Equal(9UL, shared.DebugSamples);
        Assert.Equal(SortOrder.Desc, shared.Order);
        Assert.True(shared.Breakdown);
        Assert.False(shared.Offline);
        Assert.Equal(ColorChoice.Never, shared.Color);
        Assert.Equal("Asia/Tokyo", config.Timezone());
        Assert.Equal(".totals", shared.Jq);
        Assert.True(shared.Compact);
        Assert.True(shared.SingleThread);
        Assert.True(shared.NoCost);
    }

    [Fact]
    public void AppliesCodexSpeedFromTheAgentSections()
    {
        var codex = Context("{\"codex\":{\"defaults\":{\"speed\":\"fast\"}}}", "codex daily", "codex", "daily");
        Assert.Equal(SpeedOption.Fast, codex.AgentOptions("codex").CodexSpeed);
        var layered = Context(
            "{\"codex\":{\"defaults\":{\"speed\":\"fast\"},\"commands\":{\"daily\":{\"speed\":\"flex\"}}},\"defaults\":{\"speed\":\"standard\"}}",
            "codex daily", "codex", "daily");
        // option_paths order: defaults, ..., codex.defaults, codex.commands.daily -> the last one wins
        Assert.Equal(SpeedOption.Flex, layered.AgentOptions("codex").CodexSpeed);
        Assert.Equal(SpeedOption.Auto, Context("{}", "codex daily", "codex", "daily").AgentOptions("codex").CodexSpeed);
    }

    [Fact]
    public void AgentCommandSectionsOverrideTheGenericReportSection()
    {
        const string generic = "{\"mode\":\"display\",\"since\":\"20260101\"}";
        foreach (var (name, commands, mode) in new[]
                 {
                     ("space form", $"{{\"daily\":{generic},\"codex daily\":{{\"mode\":\"calculate\"}}}}", CostMode.Calculate),
                     ("colon form", $"{{\"daily\":{generic},\"codex:daily\":{{\"mode\":\"calculate\"}}}}", CostMode.Calculate),
                     ("colon form over space form",
                      $"{{\"daily\":{generic},\"codex daily\":{{\"mode\":\"calculate\"}},\"codex:daily\":{{\"mode\":\"auto\"}}}}",
                      CostMode.Auto),
                 })
        {
            var config = Context($"{{\"commands\":{commands}}}", "codex daily", "codex", "daily");
            var shared = new SharedArgs();
            config.ApplyShared(shared);
            Assert.True(mode == shared.Mode, name);
            Assert.True("20260101" == ConfigTestSupport.DateText(shared.Since), name);
        }
    }

    [Fact]
    public void SpaceFormSectionOverridesTheGenericReportSectionForEveryAgentCommandShape()
    {
        const string raw =
            "{\"commands\":{\"daily\":{\"mode\":\"display\",\"since\":\"20260101\"},\"codex daily\":{\"mode\":\"calculate\"}}}";
        foreach (var command in new[] { Args("codex", "daily"), Args("codex:daily"), Args("codex") })
        {
            var config = ContextForCommand(raw, command);
            var shared = new SharedArgs();
            config.ApplyShared(shared);
            Assert.Equal(CostMode.Calculate, shared.Mode);
            Assert.Equal("20260101", ConfigTestSupport.DateText(shared.Since));
        }
    }

    [Fact]
    public void OneHourCacheRatesSurviveParsingAndPartialConfigMerges()
    {
        var current = new SortedDictionary<string, PricingOverride>(StringComparer.Ordinal);
        ConfigPricing.MergePricingOverrides(
            current, Json("{\"model\":{\"inputCostPerToken\":0.000001,\"cacheCreationInputTokenCostAbove1hr\":0.000007}}"));
        ConfigPricing.MergePricingOverrides(current, Json("{\"model\":{\"outputCostPerToken\":0.000002}}"));
        Assert.Equal(7e-6, current["model"].CacheCreationInputTokenCostAbove1hr);
        ConfigPricing.MergePricingOverrides(current, Json("{\"model\":{\"cacheCreationInputTokenCostAbove1hr\":0}}"));
        Assert.Equal(0.0, current["model"].CacheCreationInputTokenCostAbove1hr);
        Assert.Equal(1e-6, current["model"].InputCostPerToken);
    }

    [Fact]
    public void MergePricingOverridesFieldLevelPreservesParentFields()
    {
        var current = new SortedDictionary<string, PricingOverride>(StringComparer.Ordinal)
        {
            ["[pi] gpt-5.4"] = new PricingOverride
            {
                InputCostPerToken = 2.5e-6, OutputCostPerToken = 1.5e-5, FastMultiplier = 2.0, FlexMultiplier = 0.75,
            },
        };
        ConfigPricing.MergePricingOverrides(current, Json("{\"[pi] gpt-5.4\":{\"maxInputTokens\":1000000}}"));
        var result = current["[pi] gpt-5.4"];
        Assert.Equal(2.5e-6, result.InputCostPerToken);
        Assert.Equal(1.5e-5, result.OutputCostPerToken);
        Assert.Equal(2.0, result.FastMultiplier);
        Assert.Equal(0.75, result.FlexMultiplier);
        Assert.Equal(1_000_000UL, result.MaxInputTokens);
    }

    [Fact]
    public void MergePricingOverridesChildOverridesParentField()
    {
        var current = new SortedDictionary<string, PricingOverride>(StringComparer.Ordinal)
        {
            ["model-a"] = new PricingOverride
            {
                InputCostPerToken = 3e-6, OutputCostPerToken = 15e-6, CacheReadInputTokenCost = 3e-7,
                FastMultiplier = 2.0, FlexMultiplier = 0.75,
            },
        };
        ConfigPricing.MergePricingOverrides(
            current, Json("{\"model-a\":{\"inputCostPerToken\":2e-6,\"fastMultiplier\":3.0,\"flexMultiplier\":0.5}}"));
        var result = current["model-a"];
        Assert.Equal(2e-6, result.InputCostPerToken);
        Assert.Equal(15e-6, result.OutputCostPerToken);
        Assert.Equal(3e-7, result.CacheReadInputTokenCost);
        Assert.Equal(3.0, result.FastMultiplier);
        Assert.Equal(0.5, result.FlexMultiplier);
    }

    [Fact]
    public void MergePricingOverridesPreservesFlexMultiplierForNewModels()
    {
        var current = new SortedDictionary<string, PricingOverride>(StringComparer.Ordinal);
        ConfigPricing.MergePricingOverrides(current, Json("{\"new-model\":{\"inputCostPerToken\":1e-6,\"flexMultiplier\":0.5}}"));
        Assert.Equal(1e-6, current["new-model"].InputCostPerToken);
        Assert.Equal(0.5, current["new-model"].FlexMultiplier);
    }

    [Fact]
    public void OverrideKeysStayRaw()
    {
        var config = Context(
            "{\"defaults\":{\"pricingOverrides\":{\"[codex] Pro\":{\"inputCostPerToken\":1e-7},\"acme/Pro\":{\"inputCostPerToken\":2e-7}}}}",
            "codex daily", "codex", "daily");
        var shared = new SharedArgs();
        config.ApplyShared(shared);
        Assert.Equal(["[codex] Pro", "acme/Pro"], shared.PricingOverrides.Keys);
    }

    [Fact]
    public void RejectsConfigDateBoundsThatAreNotRealCalendarDates()
    {
        AssertConfigError(
            ContextFromJson("{\"defaults\":{\"since\":\"2026-02-30\"}}"),
            "defaults.since: not a valid date. Expected YYYY-MM-DD or YYYYMMDD");
        AssertConfigError(
            ContextFromJson("{\"commands\":{\"daily\":{\"until\":\"abc\"}}}"),
            "commands.daily.until: not a valid date. Expected YYYY-MM-DD or YYYYMMDD");
    }

    [Fact]
    public void RejectsConfigDateBoundsThatAreNotStrings()
    {
        AssertConfigError(
            ContextFromJson("{\"defaults\":{\"since\":20260710}}"),
            "defaults.since: invalid type: integer `20260710`, expected a string");
    }

    [Fact]
    public void DetectsCommandsAfterRootOptionsWithValues()
    {
        foreach (var command in new[] { Args("--last", "1", "weekly"), Args("--sections", "daily", "weekly") })
        {
            AssertConfigError(
                ContextForCommand("{\"commands\":{\"weekly\":{\"since\":\"not-a-date\"}}}", command),
                "commands.weekly.since: not a valid date. Expected YYYY-MM-DD or YYYYMMDD");
        }
    }

    [Fact]
    public void RejectsConfigDateBoundsForCommandsWithoutNamedPiStores()
    {
        foreach (var command in new[] { Args("blocks"), Args("statusline"), Args("codex", "daily") })
        {
            // The strict (explicit) file reports the invalid date for every command, statusline included.
            var config = ContextForCommand("{\"defaults\":{\"since\":\"2026-02-30\"}}", command);
            AssertConfigError(config, "defaults.since: not a valid date. Expected YYYY-MM-DD or YYYYMMDD");
        }
    }

    [Fact]
    public void NormalizesValidConfigDateBounds()
    {
        var config = ContextFromJson("{\"defaults\":{\"since\":\"2026-01-01\",\"until\":\"20260131\"}}");
        var shared = new SharedArgs();
        Assert.Null(config.ConfigError());
        config.ApplyShared(shared);
        Assert.Equal("20260101", ConfigTestSupport.DateText(shared.Since));
        Assert.Equal("20260131", ConfigTestSupport.DateText(shared.Until));
    }



    [Fact]
    public void LoadsTheUserConfigFromXdgConfigHome()
    {
        using var dir = new TempDir();
        dir.WriteFile("xdg/claude/ccusage.json", "{ \"defaults\": { \"timezone\": \"Asia/Tokyo\" } }");
        var env = Env(("CLAUDE_CONFIG_DIR", null), ("HOME", dir.PathOf("home")), ("XDG_CONFIG_HOME", dir.PathOf("xdg")));
        Assert.Equal("Asia/Tokyo", ConfigContext.FromArgs(Args("daily"), env).Timezone());
    }

    [Fact]
    public void LoadsTheUserConfigFromATildeClaudeConfigDirEntry()
    {
        using var dir = new TempDir();
        dir.WriteFile("home/claude-a/.keep", "");
        dir.WriteFile("home/claude-b/ccusage.json", "{ \"defaults\": { \"timezone\": \"Asia/Tokyo\" } }");
        var env = Env(("HOME", dir.PathOf("home")), ("CLAUDE_CONFIG_DIR", "~/claude-a, ~/claude-b"));
        Assert.Equal("Asia/Tokyo", ConfigContext.FromArgs(Args("daily"), env).Timezone());
    }

    [Fact]
    public void LoadsTheUserConfigBesideAProjectsClaudeConfigDirEntry()
    {
        using var dir = new TempDir();
        dir.WriteFile("archive/ccusage.json", "{ \"defaults\": { \"timezone\": \"Asia/Tokyo\" } }");
        dir.WriteFile("archive/projects/project/session.jsonl", "");
        var env = Env(("CLAUDE_CONFIG_DIR", dir.PathOf("archive/projects")));
        Assert.Equal("Asia/Tokyo", ConfigContext.FromArgs(Args("daily"), env).Timezone());
    }

    [Fact]
    public void ClaudeDirsDefaultToXdgConfigHomeThenDotClaude()
    {
        var env = Env(("XDG_CONFIG_HOME", "/custom/xdg"), ("HOME", "/home/user"));
        Assert.Equal(
            [Path.Combine("/custom/xdg", "claude"), Path.Combine("/home/user", ".claude")],
            ConfigDiscovery.ClaudeConfigDirs(env.GetEnv));
    }

    [Fact]
    public void ClaudeDirsTreatUnsetOrEmptyXdgConfigHomeAsDotConfig()
    {
        foreach (string? xdg in new string?[] { null, "" })
        {
            var env = Env(("XDG_CONFIG_HOME", xdg), ("HOME", "/home/user"));
            Assert.Equal(
                [Path.Combine("/home/user", ".config", "claude"), Path.Combine("/home/user", ".claude")],
                ConfigDiscovery.ClaudeConfigDirs(env.GetEnv));
        }
    }

    [Fact]
    public void ClaudeDirsWithoutHomeOrEnvAreEmpty()
    {
        Assert.Empty(ConfigDiscovery.ClaudeConfigDirs(Env(("XDG_CONFIG_HOME", "/custom/xdg")).GetEnv));
    }

    [Fact]
    public void BlankClaudeDirectoriesUseDefaults()
    {
        foreach (string value in new[] { "", "  ", " , , " })
        {
            var env = Env(("CLAUDE_CONFIG_DIR", value), ("HOME", "/home/user"));
            Assert.Equal(
                [Path.Combine("/home/user", ".config", "claude"), Path.Combine("/home/user", ".claude")],
                ConfigDiscovery.ClaudeConfigDirs(env.GetEnv));
        }
    }

    [Fact]
    public void ClaudeDirsExpandTildeInEachCommaSeparatedEnvEntry()
    {
        var env = Env(
            ("CLAUDE_CONFIG_DIR", " ~/.config/claude , ~ ,, /abs/claude, ~/.config/claude"),
            ("XDG_CONFIG_HOME", "/ignored"), ("HOME", "/home/user"));
        var dirs = ConfigDiscovery.ClaudeConfigDirs(env.GetEnv);
        Assert.Equal(
            ["/home/user/.config/claude", "/home/user", "/abs/claude"],
            dirs.Select(d => d.Replace(Path.DirectorySeparatorChar, '/')));
    }

    [Fact]
    public void ClaudeDirsKeepEnvEntriesThatOnlyLookLikeTildePaths()
    {
        var env = Env(("CLAUDE_CONFIG_DIR", "~user/claude,foo~/claude"), ("HOME", "/home/user"));
        Assert.Equal(["~user/claude", "foo~/claude"], ConfigDiscovery.ClaudeConfigDirs(env.GetEnv));
    }

    [Fact]
    public void DiscoveryPutsTheWorkingDirectoryConfigFirstOnlyWhenAsked()
    {
        var env = new ConfigEnvironment(name => name == "HOME" ? "/home/user" : null, "/work/project");
        var with = ConfigDiscovery.DiscoverConfigPaths(env, true);
        var without = ConfigDiscovery.DiscoverConfigPaths(env, false);
        Assert.Equal(Path.Combine("/work/project", ".ccusage", "ccusage.json"), with[0]);
        Assert.Equal(with.Skip(1), without);
        Assert.Equal(
            [Path.Combine("/home/user", ".config", "claude", "ccusage.json"), Path.Combine("/home/user", ".claude", "ccusage.json")],
            without);
    }

    [Fact]
    public void ScanConfigPathReadsTheFlagInBothSpellings()
    {
        Assert.Equal("a.json", ConfigDiscovery.ScanConfigPath(Args("daily", "--config", "a.json")));
        Assert.Equal("b.json", ConfigDiscovery.ScanConfigPath(Args("--config=b.json", "daily")));
        Assert.Null(ConfigDiscovery.ScanConfigPath(Args("--config=")));
        Assert.Null(ConfigDiscovery.ScanConfigPath(Args("daily", "--config")));
        Assert.Null(ConfigDiscovery.ScanConfigPath(Args("daily")));
    }

    [Fact]
    public void TheFirstDiscoveredFileWinsOverLaterOnes()
    {
        using var dir = new TempDir();
        dir.WriteFile("a/ccusage.json", "{\"defaults\":{\"timezone\":\"UTC\"}}");
        dir.WriteFile("b/ccusage.json", "{\"defaults\":{\"timezone\":\"Asia/Tokyo\"}}");
        var env = EnvWith(dir.PathOf("a") + "," + dir.PathOf("b"));
        var context = ConfigContext.FromArgs(Args("codex", "daily"), env);
        Assert.Equal("UTC", context.Timezone());
        Assert.Equal(Path.Combine(dir.PathOf("a"), "ccusage.json"), context.ConfigOrigin!.Value.Path);
        Assert.False(context.ConfigOrigin.Value.Strict);
    }
}
