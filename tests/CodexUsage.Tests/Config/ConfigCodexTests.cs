using System.Globalization;
using System.Text.Json;
using CodexUsage.Common;
using CodexUsage.Config;
using CodexUsage.Report;
using CodexUsage.Tests.Paths;
using static CodexUsage.Tests.Config.ConfigTestSupport;

namespace CodexUsage.Tests.Config;

// How `ccusage codex daily|monthly|statusline` combine config layers and flags, and the end-to-end effect on the JSON.
public class ConfigCodexTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.Parse("2026-01-15T12:00:00Z", CultureInfo.InvariantCulture);

    private static ConfigContext Explicit(string raw, ReportKind kind)
    {
        using var dir = new TempDir();
        string path = dir.WriteFile("ccusage.json", raw);
        return CodexConfig.Context(ConfigDiscovery.LoadConfigValue(path, Env(), false), kind);
    }

    // A codex home with `gpt-5` and the custom `Pro` model used on 2026-01-15 (today) and 2026-01-05 (earlier this month).
    private static TempDir Home()
    {
        var dir = new TempDir();
        foreach (var (day, model, input) in new[]
                 {
                     ("2026-01-15", "gpt-5", 100000), ("2026-01-15", "Pro", 100000), ("2026-01-05", "gpt-5", 100000),
                     ("2026-01-05", "Pro", 100000),
                 })
        {
            string timestamp = $"{day}T10:00:00.000Z";
            string safe = model.Replace('/', '-');
            dir.WriteFile(
                $"home/sessions/{day.Replace('-', '/')}/rollout-{day}T10-00-00-{safe}.jsonl",
                $"{{\"timestamp\":\"{timestamp}\",\"type\":\"turn_context\",\"payload\":{{\"model\":\"{model}\"}}}}\n"
                + $"{{\"timestamp\":\"{timestamp}\",\"type\":\"event_msg\",\"payload\":{{\"type\":\"token_count\",\"info\":{{\"last_token_usage\":{{\"input_tokens\":{input},\"cached_input_tokens\":20000,\"output_tokens\":5000,\"reasoning_output_tokens\":0,\"total_tokens\":105000}}}}}}}}\n");
        }

        return dir;
    }

    private static JsonDocument Render(
        TempDir home, string? config, ReportKind kind = ReportKind.Daily, PricingMode? pricing = PricingMode.Offline,
        CostMode? mode = null, SpeedOption? speed = null, string? timeZone = "UTC", DateOnly? since = null,
        DateOnly? until = null)
    {
        ConfigSource source = ConfigSource.None;
        if (config is not null)
        {
            source = ConfigSource.Explicit(home.WriteFile("ccusage.json", config));
        }

        string json = CodexReport.RenderJson(new ReportRequest(
            kind, [home.PathOf("home")], Now, timeZone, pricing, speed, since, until, mode, source));
        return JsonDocument.Parse(json);
    }

    private static double Cost(JsonElement row) => row.GetProperty("costUSD").GetDouble();

    private const string PricedPro =
        "{\"defaults\":{\"offline\":true,\"pricingOverrides\":{\"Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6,\"fastMultiplier\":2}}}}";

    private const string FastConfig =
        "{\"defaults\":{\"offline\":true,\"pricingOverrides\":{\"Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6,\"fastMultiplier\":2}}},\"codex\":{\"defaults\":{\"speed\":\"fast\"}}}";

    // ---- precedence: defaults of the command, then config layers, then flags ----

    [Fact]
    public void CommandDefaultsAreOnlineForReportsAndOfflineForTheStatusline()
    {
        var none = Explicit("{}", ReportKind.Daily);
        Assert.False(CodexConfig.ResolveOptions(none, false, new CodexCliOverrides()).Shared.Offline);
        Assert.True(CodexConfig.ResolveOptions(Explicit("{}", ReportKind.Today), true, new CodexCliOverrides()).Shared
            .Offline);
    }

    [Fact]
    public void ConfigOfflineAndNoOfflineBothApplyAndFlagsWin()
    {
        var offline = Explicit("{\"defaults\":{\"offline\":true}}", ReportKind.Daily);
        Assert.True(CodexConfig.ResolveOptions(offline, false, new CodexCliOverrides()).Shared.Offline);
        Assert.False(CodexConfig.ResolveOptions(offline, false, new CodexCliOverrides(Pricing: PricingMode.Online))
            .Shared.Offline);

        var noOffline = Explicit("{\"defaults\":{\"offline\":true,\"noOffline\":true}}", ReportKind.Daily);
        Assert.False(CodexConfig.ResolveOptions(noOffline, false, new CodexCliOverrides()).Shared.Offline);
        Assert.True(CodexConfig.ResolveOptions(noOffline, false, new CodexCliOverrides(Pricing: PricingMode.Offline))
            .Shared.Offline);

        // a config `offline:false` can turn the offline statusline default off
        var statusline = Explicit("{\"commands\":{\"statusline\":{\"offline\":false}}}", ReportKind.Today);
        Assert.False(CodexConfig.ResolveOptions(statusline, true, new CodexCliOverrides()).Shared.Offline);
    }

    [Fact]
    public void DailyAndMonthlyReadTheirOwnCommandLayer()
    {
        const string raw =
            "{\"defaults\":{\"mode\":\"calculate\"},\"commands\":{\"monthly\":{\"mode\":\"display\"}},\"codex\":{\"commands\":{\"daily\":{\"speed\":\"fast\"}}}}";
        var daily = CodexConfig.ResolveOptions(Explicit(raw, ReportKind.Daily), false, new CodexCliOverrides());
        var monthly = CodexConfig.ResolveOptions(Explicit(raw, ReportKind.Monthly), false, new CodexCliOverrides());
        Assert.Equal(CostMode.Calculate, daily.Shared.Mode);
        Assert.Equal(SpeedOption.Fast, daily.Speed);
        Assert.Equal(CostMode.Display, monthly.Shared.Mode);
        Assert.Equal(SpeedOption.Auto, monthly.Speed);
    }

    [Fact]
    public void FlagsOverrideConfigValues()
    {
        var context = Explicit(
            "{\"defaults\":{\"mode\":\"display\",\"since\":\"2026-01-01\",\"until\":\"2026-01-31\"},\"codex\":{\"defaults\":{\"speed\":\"fast\"}}}",
            ReportKind.Daily);
        var (shared, speed) = CodexConfig.ResolveOptions(
            context, false,
            new CodexCliOverrides(
                CostMode.Auto, null, SpeedOption.Standard, new DateOnly(2026, 1, 10), new DateOnly(2026, 1, 20)));
        Assert.Equal(CostMode.Auto, shared.Mode);
        Assert.Equal(SpeedOption.Standard, speed);
        Assert.Equal("20260110", ConfigTestSupport.DateText(shared.Since));
        Assert.Equal("20260120", ConfigTestSupport.DateText(shared.Until));
    }

    [Fact]
    public void TimezoneComesFromTheFlagThenTheConfigThenTheSystem()
    {
        var context = Explicit("{\"defaults\":{\"timezone\":\"Asia/Tokyo\"}}", ReportKind.Daily);
        Assert.Equal(TimeSpan.FromHours(9), CodexConfig.ResolveTimezone(context, null, false).BaseUtcOffset);
        Assert.Equal(TimeSpan.Zero, CodexConfig.ResolveTimezone(context, "UTC", false).BaseUtcOffset);
    }

    [Fact]
    public void UnknownTimezonesAreUsageErrorsNamingTheConfigFieldOrTheFlag()
    {
        var context = Explicit("{\"defaults\":{\"timezone\":\"Mars/Phobos\"}}", ReportKind.Daily);
        var fromConfig = Assert.Throws<ConfigException>(() => CodexConfig.ResolveTimezone(context, null, false));
        Assert.Contains("ccusage config field ", fromConfig.Message, StringComparison.Ordinal);
        Assert.Contains("defaults.timezone 'Mars/Phobos'", fromConfig.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "Expected an IANA timezone name such as UTC or America/New_York, or 'local' for the system timezone.",
            fromConfig.Message, StringComparison.Ordinal);
        var fromFlag = Assert.Throws<ConfigException>(() => CodexConfig.ResolveTimezone(context, "Nope/Zone", false));
        Assert.StartsWith("Invalid value for --timezone 'Nope/Zone'.", fromFlag.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheStatuslineReadsItsOwnTimezoneLayerAndRecoversFromABadDiscoveredOne()
    {
        using var dir = new TempDir();
        dir.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"timezone\":\"Mars/Phobos\"},\"commands\":{\"statusline\":{\"timezone\":\"Asia/Tokyo\"}}}");
        var loaded = ConfigDiscovery.LoadConfigValue(null, EnvWith(dir.Root), false);
        var context = CodexConfig.Context(loaded, ReportKind.Today);
        // the statusline layer (the last one) wins, so the bad default never matters
        Assert.Equal(TimeSpan.FromHours(9), CodexConfig.ResolveTimezone(context, null, true).BaseUtcOffset);

        using var bad = new TempDir();
        bad.WriteFile("ccusage.json",
            "{\"commands\":{\"statusline\":{\"timezone\":\"Mars/Phobos\"},\"codex statusline\":{\"timezone\":\"Asia/Tokyo\"}}}");
        var badContext = CodexConfig.Context(ConfigDiscovery.LoadConfigValue(null, EnvWith(bad.Root), false),
            ReportKind.Today);
        Assert.Equal(TimeSpan.FromHours(9), CodexConfig.ResolveTimezone(badContext, null, true).BaseUtcOffset);

        using var worse = new TempDir();
        worse.WriteFile("ccusage.json", "{\"commands\":{\"statusline\":{\"timezone\":\"Mars/Phobos\"}}}");
        var worseContext = CodexConfig.Context(ConfigDiscovery.LoadConfigValue(null, EnvWith(worse.Root), false),
            ReportKind.Today);
        // nothing valid left: warn and fall back to the system zone instead of failing
        var system = DateUtils.ResolveTz(null);
        Assert.Equal(system.Id, CodexConfig.ResolveTimezone(worseContext, null, true).Id);
        Assert.Contains(worseContext.Warnings,
            w => w.Contains("unknown IANA timezone 'Mars/Phobos'", StringComparison.Ordinal));
        // ... while the same bad value is fatal for daily
        var daily = CodexConfig.Context(
            ConfigDiscovery.LoadConfigValue(null, EnvWith(worse.Root), false), ReportKind.Daily);
        Assert.Null(daily.Timezone()); // the statusline layer is not read by daily
    }

    [Fact]
    public void SinceLaterThanUntilIsAUsageErrorExceptForARecoverableStatuslineWindow()
    {
        var daily = Explicit("{\"defaults\":{\"since\":\"2026-01-20\",\"until\":\"2026-01-01\"}}", ReportKind.Daily);
        var (shared, _) = CodexConfig.ResolveOptions(daily, false, new CodexCliOverrides());
        var error = Assert.Throws<ConfigException>(() =>
            CodexConfig.ValidateDateWindow(daily, shared, false, false, false));
        Assert.Equal("The --since date '20260120' is later than the --until date '20260101'.", error.Message);

        using var dir = new TempDir();
        dir.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"since\":\"2026-01-02\",\"until\":\"2026-01-09\"},\"commands\":{\"statusline\":{\"since\":\"2026-01-20\",\"until\":\"2026-01-01\"}}}");
        var context = CodexConfig.Context(ConfigDiscovery.LoadConfigValue(null, EnvWith(dir.Root), false),
            ReportKind.Today);
        var (statusline, _) = CodexConfig.ResolveOptions(context, true, new CodexCliOverrides());
        CodexConfig.ValidateDateWindow(context, statusline, true, false, false);
        // the previous layer with a valid window takes over
        Assert.Equal("20260102", ConfigTestSupport.DateText(statusline.Since));
        Assert.Equal("20260109", ConfigTestSupport.DateText(statusline.Until));
        Assert.NotEmpty(context.Warnings);
    }

    // ---- end to end through CodexReport ----

    [Fact]
    public void PricingOverridesPriceACustomModelAndRemoveItFromTheUnpricedList()
    {
        using var home = Home();
        using var plain = Render(home, null);
        Assert.Equal("Pro", plain.RootElement.GetProperty("totals").GetProperty("unpricedModels")[0].GetString());
        double plainCost = Cost(plain.RootElement.GetProperty("daily")[1]);
        using var priced = Render(
            home,
            "{\"defaults\":{\"pricingOverrides\":{\"Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6}}}}");
        var row = priced.RootElement.GetProperty("daily")[1];
        Assert.True(Cost(row) > plainCost);
        Assert.False(priced.RootElement.GetProperty("totals").TryGetProperty("unpricedModels", out _));
        Assert.False(row.GetProperty("models").GetProperty("Pro").TryGetProperty("missingPricing", out _));
    }

    [Fact]
    public void ABracketedAgentKeyPricesThePlainCodexModelLikeCcusage()
    {
        using var home = Home();
        using var doc = Render(
            home,
            "{\"defaults\":{\"pricingOverrides\":{\"[codex] Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6}}}}");
        // Verified against ccusage 20.1.2 (npx): `[codex] Pro` prices the logged model `Pro`; the totals list nothing unpriced.
        Assert.False(doc.RootElement.GetProperty("totals").TryGetProperty("unpricedModels", out _));
    }

    [Fact]
    public void AnOverrideOnACataloguedModelChangesItsCost()
    {
        using var home = Home();
        using var plain = Render(home, null);
        using var cheap = Render(
            home,
            "{\"defaults\":{\"pricingOverrides\":{\"gpt-5\":{\"inputCostPerToken\":1e-9,\"outputCostPerToken\":1e-9}}}}");
        double before = Cost(plain.RootElement.GetProperty("daily")[1]);
        double after = Cost(cheap.RootElement.GetProperty("daily")[1]);
        Assert.True(before > 0);
        Assert.True(after < before / 10, $"{before} -> {after}");
    }

    [Fact]
    public void ConfigModeDisplayDropsCostsAndAFlagOverridesIt()
    {
        using var home = Home();
        const string config = "{\"defaults\":{\"mode\":\"display\"}}";
        using (var display = Render(home, config))
        {
            Assert.Equal(0.0, display.RootElement.GetProperty("totals").GetProperty("costUSD").GetDouble());
            Assert.False(display.RootElement.GetProperty("totals").TryGetProperty("unpricedModels", out _));
        }

        using var calculate = Render(home, config, mode: CostMode.Calculate);
        Assert.True(calculate.RootElement.GetProperty("totals").GetProperty("costUSD").GetDouble() > 0);
    }

    [Fact]
    public void ConfigNoCostStripsEveryCostField()
    {
        using var home = Home();
        var json = CodexReport.RenderJson(new ReportRequest(
            ReportKind.Daily, [home.PathOf("home")], Now, "UTC", PricingMode.Offline, null, null, null, null,
            ConfigSource.Explicit(home.WriteFile("ccusage.json", "{\"defaults\":{\"noCost\":true}}"))));
        Assert.DoesNotContain("costUSD", json, StringComparison.Ordinal);
        Assert.Contains("totalTokens", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigSinceUntilAndTimezoneApplyToDailyAndMonthly()
    {
        using var home = Home();
        using var window = Render(home, "{\"defaults\":{\"since\":\"2026-01-10\"}}");
        Assert.Equal(1, window.RootElement.GetProperty("daily").GetArrayLength());
        Assert.Equal("2026-01-15", window.RootElement.GetProperty("daily")[0].GetProperty("date").GetString());
        // an explicit request value wins over the configured one
        using var flag = Render(home, "{\"defaults\":{\"since\":\"2026-01-10\"}}", since: new DateOnly(2026, 1, 1));
        Assert.Equal(2, flag.RootElement.GetProperty("daily").GetArrayLength());
        // 10:00Z is the next day in Kiritimati (+14)
        using var tokyo = Render(home, "{\"defaults\":{\"timezone\":\"Pacific/Kiritimati\"}}", timeZone: null);
        Assert.Equal("2026-01-06", tokyo.RootElement.GetProperty("daily")[0].GetProperty("date").GetString());
        using var monthly = Render(home, "{\"commands\":{\"monthly\":{\"until\":\"2026-01-10\"}}}", ReportKind.Monthly);
        Assert.Equal(1, monthly.RootElement.GetProperty("monthly").GetArrayLength());
        Assert.Equal(
            2L * 105000,
            monthly.RootElement.GetProperty("totals").GetProperty("totalTokens").GetInt64());
    }

    [Fact]
    public void ConfigSpeedAppliesAndTheRequestOverridesIt()
    {
        using var home = Home();
        using var auto = Render(home, PricedPro);
        using var fast = Render(home, FastConfig);
        using var overridden = Render(home, FastConfig, speed: SpeedOption.Standard);
        double autoCost = auto.RootElement.GetProperty("totals").GetProperty("costUSD").GetDouble();
        Assert.True(fast.RootElement.GetProperty("totals").GetProperty("costUSD").GetDouble() > autoCost);
        Assert.Equal(autoCost, overridden.RootElement.GetProperty("totals").GetProperty("costUSD").GetDouble());
    }

    [Fact]
    public void TheStatuslineUsesItsLayerAndReportsTheRangeScope()
    {
        using var home = Home();
        using var today = Render(home, "{\"commands\":{\"daily\":{\"mode\":\"display\"}}}", ReportKind.Today);
        Assert.Equal("today", today.RootElement.GetProperty("scope").GetString());
        Assert.True(today.RootElement.GetProperty("costUSD").GetDouble() > 0); // the daily layer is not read
        using var display = Render(home, "{\"commands\":{\"statusline\":{\"mode\":\"display\"}}}", ReportKind.Today);
        Assert.Equal(0.0, display.RootElement.GetProperty("costUSD").GetDouble());
        using var range = Render(home, "{\"defaults\":{\"since\":\"2026-01-01\",\"until\":\"2026-01-31\"}}",
            ReportKind.Today);
        Assert.Equal("range", range.RootElement.GetProperty("scope").GetString());
        Assert.Equal(210000, range.RootElement.GetProperty("totalTokens").GetInt64() / 2);
    }

    [Fact]
    public void AnInvalidExplicitConfigIsAUsageError()
    {
        using var home = Home();
        var error = Assert.Throws<ConfigException>(() => Render(home, "{\"defaults\":{\"mode\":\"bogus\"}}"));
        Assert.Contains("defaults.mode", error.Message, StringComparison.Ordinal);
        var missing = Assert.Throws<ConfigException>(() => CodexReport.RenderJson(new ReportRequest(
            ReportKind.Daily, [home.PathOf("home")], Now, "UTC", PricingMode.Offline,
            Config: ConfigSource.Explicit(home.PathOf("missing.json")))));
        Assert.Contains("missing.json", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADiscoveredConfigIsAppliedWithWarningsAndWithoutTheWorkingDirectory()
    {
        using var home = Home();
        using var claude = new TempDir();
        claude.WriteFile("ccusage.json", "{\"defaults\":{\"mode\":\"display\",\"jsoon\":1}}");
        var loaded = ConfigDiscovery.LoadConfigValue(null, EnvWith(claude.Root), includeWorkingDirectory: false);
        Assert.Equal(Path.Combine(claude.Root, "ccusage.json"), loaded.File!.Path);
        Assert.Single(loaded.Warnings);
        Assert.Empty(ConfigWatchPaths(ConfigSource.None));
        Assert.Single(ConfigWatchPaths(ConfigSource.Explicit("x.json")));
    }

    private static IReadOnlyList<string> ConfigWatchPaths(ConfigSource source) =>
        new UsageService(null, source).ConfigWatchPaths();

    // ---- UsageService ----

    [Fact]
    public void UsageServiceResolvesTodayWithTheDailyLayerAndTheMonthWithTheMonthlyLayer()
    {
        using var home = Home();
        string path = home.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"offline\":true,\"pricingOverrides\":{\"Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6}}},\"commands\":{\"monthly\":{\"mode\":\"display\"}}}");
        var service = new UsageService([home.PathOf("home")], ConfigSource.Explicit(path));
        var snapshot = service.Load(Now, TimeZoneInfo.Utc, null, null);
        Assert.Equal(path, snapshot.ConfigPath);
        Assert.Null(snapshot.ConfigError);
        Assert.Equal(PricingMode.Offline, snapshot.EffectivePricing);
        Assert.True(snapshot.Today.CostUsd > 0);
        Assert.Equal(2, snapshot.Today.Models.Count);
        Assert.Equal(0.0, snapshot.MonthToDate.CostUsd); // the monthly layer uses display mode
        Assert.Equal(4 * 105000, snapshot.MonthToDate.TotalTokens);
        Assert.Empty(snapshot.UnpricedModels);
    }

    [Fact]
    public void UsageServiceFollowsTheConfigAndAnExplicitArgumentWins()
    {
        using var home = Home();
        string path = home.WriteFile("ccusage.json", FastConfig);
        string pricedOnly = home.WriteFile("priced.json", PricedPro);
        var service = new UsageService([home.PathOf("home")], ConfigSource.Explicit(path));
        var fast = service.Load(Now, TimeZoneInfo.Utc, null, null);
        var standard = service.Load(Now, TimeZoneInfo.Utc, PricingMode.Offline, SpeedOption.Standard);
        var plain = new UsageService([home.PathOf("home")], ConfigSource.Explicit(pricedOnly)).Load(Now,
            TimeZoneInfo.Utc, null, null);
        Assert.True(fast.Today.CostUsd > standard.Today.CostUsd);
        Assert.Equal(plain.Today.CostUsd, standard.Today.CostUsd);
        Assert.Equal(pricedOnly, plain.ConfigPath);
        Assert.Empty(plain.UnpricedModels);
        var none = new UsageService([home.PathOf("home")]).Load(Now, TimeZoneInfo.Utc, PricingMode.Offline, null);
        Assert.Null(none.ConfigPath);
        Assert.Equal(["Pro"], none.UnpricedModels);
    }

    [Fact]
    public void UsageServiceUsesTheConfiguredTimezoneUnlessOneIsPassed()
    {
        using var home = Home();
        string path = home.WriteFile("ccusage.json",
            "{\"defaults\":{\"offline\":true,\"timezone\":\"Pacific/Kiritimati\"}}");
        var service = new UsageService([home.PathOf("home")], ConfigSource.Explicit(path));
        // 2026-01-15T12:00Z is already 2026-01-16 in Kiritimati: nothing happened "today" there
        Assert.Equal(new DateOnly(2026, 1, 16), service.Load(Now, null, null, null).Today.From);
        Assert.Equal(new DateOnly(2026, 1, 15), service.Load(Now, TimeZoneInfo.Utc, null, null).Today.From);
    }

    [Fact]
    public void UsageServiceKeepsComputingWhenTheConfigIsBroken()
    {
        using var home = Home();
        string path = home.WriteFile("ccusage.json", "{\"defaults\":{\"mode\":\"bogus\"}}");
        var snapshot = new UsageService([home.PathOf("home")], ConfigSource.Explicit(path)).Load(
            Now, TimeZoneInfo.Utc, PricingMode.Offline, null);
        Assert.Null(snapshot.ConfigPath);
        Assert.Contains("defaults.mode", snapshot.ConfigError, StringComparison.Ordinal);
        Assert.Equal(2 * 105000, snapshot.Today.TotalTokens);

        string timezone = home.WriteFile("tz.json", "{\"defaults\":{\"timezone\":\"Mars/Phobos\"}}");
        var badTimezone = new UsageService([home.PathOf("home")], ConfigSource.Explicit(timezone)).Load(
            Now, null, PricingMode.Offline, null);
        Assert.Contains("Mars/Phobos", badTimezone.ConfigError, StringComparison.Ordinal);
        Assert.Equal(timezone, badTimezone.ConfigPath);
    }

    [Fact]
    public void UsageServiceIgnoresConfigWindowAndNoCost()
    {
        using var home = Home();
        string path = home.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"offline\":true,\"since\":\"2026-02-01\",\"noCost\":true,\"until\":\"2026-02-02\"}}");
        var usageService = new UsageService([home.PathOf("home")], ConfigSource.Explicit(path));
        var snapshot = usageService.Load(Now, TimeZoneInfo.Utc, null, null);
        Assert.Equal(2 * 105000, snapshot.Today.TotalTokens);
        Assert.True(snapshot.Today.CostUsd > 0);
    }
}