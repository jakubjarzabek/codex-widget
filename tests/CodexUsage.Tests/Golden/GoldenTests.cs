using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CodexUsage.Report;
using CodexUsage.Tests.Paths;
using Xunit.Abstractions;

namespace CodexUsage.Tests.Golden;

public sealed class GoldenFixture : IDisposable
{
    internal TempDir Dir { get; } = new();
    public string[] Homes { get; }

    public GoldenFixture() => Homes = GoldenSeed.Seed(Dir.Root);

    public void Dispose() => Dir.Dispose();
}

// Ports tests/golden/mod.rs `case(...)` for the codex matrix: each snapshot with its exact args.
public sealed class GoldenTests(GoldenFixture fixture, ITestOutputHelper output) : IClassFixture<GoldenFixture>
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(GoldenSeed.FixedNow, CultureInfo.InvariantCulture);

    internal static string Snapshot(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", $"golden__codex__{name}.json"));

    private string Render(ReportKind kind, string tz = "UTC", SpeedOption speed = SpeedOption.Auto,
        DateOnly? since = null, DateOnly? until = null) =>
        CodexReport.RenderJson(new ReportRequest(kind, fixture.Homes, Now, tz, PricingMode.Offline, speed, since, until));

    private void Check(string snapshot, string actual)
    {
        var expected = Snapshot(snapshot);
        if (expected != actual)
        {
            output.WriteLine(actual);
        }
        Assert.Equal(expected, actual);
    }

    private static readonly DateOnly WindowSince = new(2025, 12, 31);
    private static readonly DateOnly WindowUntil = new(2026, 1, 1);

    [Fact] public void DailyJson() => Check("daily__json", Render(ReportKind.Daily));
    [Fact] public void MonthlyJson() => Check("monthly__json", Render(ReportKind.Monthly));
    [Fact] public void DailyJsonSpeedStandard() => Check("daily__json_speed_standard", Render(ReportKind.Daily, speed: SpeedOption.Standard));
    [Fact] public void DailyJsonSpeedFast() => Check("daily__json_speed_fast", Render(ReportKind.Daily, speed: SpeedOption.Fast));
    [Fact] public void DailyJsonSpeedFlex() => Check("daily__json_speed_flex", Render(ReportKind.Daily, speed: SpeedOption.Flex));
    [Fact] public void DailyJsonTzTokyo() => Check("daily__json_tz_tokyo", Render(ReportKind.Daily, "Asia/Tokyo"));
    [Fact] public void MonthlyJsonTzTokyo() => Check("monthly__json_tz_tokyo", Render(ReportKind.Monthly, "Asia/Tokyo"));
    [Fact] public void DailyJsonWindow() => Check("daily__json_window", Render(ReportKind.Daily, since: WindowSince, until: WindowUntil));
    [Fact] public void MonthlyJsonWindow() => Check("monthly__json_window", Render(ReportKind.Monthly, since: WindowSince, until: WindowUntil));
    [Fact] public void StatuslineTodayJson() => Check("statusline__today_json", Render(ReportKind.Today));

    [Fact]
    public void DailyHeadlineTotals()
    {
        using var doc = JsonDocument.Parse(Render(ReportKind.Daily));
        var totals = doc.RootElement.GetProperty("totals");
        Assert.Equal(598494, totals.GetProperty("totalTokens").GetInt64());
        Assert.Equal(0.69656925, totals.GetProperty("costUSD").GetDouble());
    }

    [Fact]
    public void UsageServiceMatchesDailyAndMonthlyRows()
    {
        var service = new UsageService(fixture.Homes);
        var sw = Stopwatch.StartNew();
        var snapshot = service.Load(Now, TimeZoneInfo.Utc, PricingMode.Offline, SpeedOption.Auto);
        sw.Stop();
        output.WriteLine($"UsageService.Load: {sw.ElapsedMilliseconds} ms");

        using var daily = JsonDocument.Parse(Render(ReportKind.Daily));
        using var monthly = JsonDocument.Parse(Render(ReportKind.Monthly, since: new DateOnly(2026, 1, 1), until: new DateOnly(2026, 1, 2)));
        var todayRow = daily.RootElement.GetProperty("daily").EnumerateArray().Single(r => r.GetProperty("date").GetString() == "2026-01-02");
        var monthRow = monthly.RootElement.GetProperty("monthly").EnumerateArray().Single(r => r.GetProperty("month").GetString() == "2026-01");

        AssertSection(todayRow, snapshot.Today);
        AssertSection(monthRow, snapshot.MonthToDate);
        Assert.Equal(new DateOnly(2026, 1, 2), snapshot.Today.From);
        Assert.Equal(new DateOnly(2026, 1, 1), snapshot.MonthToDate.From);
        Assert.Equal(554525, snapshot.Today.TotalTokens);
        var unpriced = monthly.RootElement.GetProperty("totals").GetProperty("unpricedModels").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Equal(unpriced, snapshot.UnpricedModels);
        Assert.Equal(3, service.SessionDirectories().Count); // work/sessions, work/archived_sessions, personal (no sessions dir: the home itself)
    }

    private static void AssertSection(JsonElement row, UsageSection section)
    {
        Assert.Equal(row.GetProperty("totalTokens").GetInt64(), section.TotalTokens);
        Assert.Equal(row.GetProperty("costUSD").GetDouble(), section.CostUsd);
        var models = row.GetProperty("models").EnumerateObject().ToList();
        Assert.Equal(models.Select(m => m.Name), section.Models.Select(m => m.Model));
        for (int i = 0; i < models.Count; i++)
        {
            var m = models[i].Value;
            var u = section.Models[i];
            Assert.Equal(m.GetProperty("inputTokens").GetInt64(), u.InputTokens);
            Assert.Equal(m.GetProperty("cacheReadTokens").GetInt64(), u.CachedInputTokens);
            Assert.Equal(m.GetProperty("cacheCreationTokens").GetInt64(), u.CacheCreationTokens);
            Assert.Equal(m.GetProperty("outputTokens").GetInt64(), u.OutputTokens);
            Assert.Equal(m.GetProperty("reasoningOutputTokens").GetInt64(), u.ReasoningOutputTokens);
            Assert.Equal(m.GetProperty("totalTokens").GetInt64(), u.TotalTokens);
            Assert.Equal(m.GetProperty("isFallback").GetBoolean(), u.IsFallback);
            Assert.Equal(m.TryGetProperty("missingPricing", out _), u.MissingPricing);
        }
    }
}
