using CodexUsage.Model;
using CodexUsage.Paths;
using CodexUsage.Report;
using CodexUsage.Tests.TestSupport;
using System.Text.Json;
using CodexUsage.Tests.Paths;

namespace CodexUsage.Tests.Fixtures;

// Ports of crates/ccusage/tests/codex_cli.rs tests that use fixtures/codex/issue_*.jsonl
public class IssueFixtureTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static JsonDocument Render(TempDir fixture, ReportKind kind, DateOnly? since = null, DateOnly? until = null) =>
        JsonDocument.Parse(CodexReport.RenderJson(new ReportRequest(
            kind, [Path.Combine(fixture.Root, "codex")], DateTimeOffset.UnixEpoch, "UTC", PricingMode.Offline,
            SpeedOption.Auto, since, until)));

    [Fact]
    public void ReportsIssue1970SubagentUsageInDailyCommands()
    {
        using var fixture = CodexFixtures.FsFixture(("codex/sessions/2026/01/05/child.jsonl", Fixture("issue_1970.jsonl")));
        using var daily = Render(fixture, ReportKind.Daily, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        Assert.Equal(1010, daily.RootElement.GetProperty("totals").GetProperty("totalTokens").GetInt64());
        var row = daily.RootElement.GetProperty("daily").EnumerateArray().Single(r => r.GetProperty("date").GetString() == "2026-01-05");
        Assert.Equal(1010, row.GetProperty("totalTokens").GetInt64());
    }

    [Theory]
    [InlineData(ReportKind.Daily, "daily")]
    [InlineData(ReportKind.Monthly, "monthly")]
    public void ReportsIssue2046IdenticalForkInstantRequests(ReportKind kind, string rows)
    {
        using var fixture = CodexFixtures.FsFixture((
            "codex/sessions/2026/11/01/rollout-2026-11-01T09-42-09-01a1967c-0000-7000-8000-00000000000a.jsonl",
            Fixture("issue_2046.jsonl")));
        using var report = Render(fixture, kind);
        var array = report.RootElement.GetProperty(rows).EnumerateArray().ToList();
        Assert.Single(array);
        foreach (var usage in new[] { array[0], report.RootElement.GetProperty("totals") })
        {
            Assert.Equal(16_000, usage.GetProperty("inputTokens").GetInt64());
            Assert.Equal(4_000, usage.GetProperty("cacheReadTokens").GetInt64());
            Assert.Equal(200, usage.GetProperty("outputTokens").GetInt64());
            Assert.Equal(20_200, usage.GetProperty("totalTokens").GetInt64());
            Assert.Equal(0.17, Math.Round(usage.GetProperty("costUSD").GetDouble(), 2));
        }
    }

    [Fact]
    public void ReportsIssue2184SpawnedSiblingsWithIdenticalUsageSeparately()
    {
        var spawned = Fixture("issue_2046.jsonl");
        var sibling = spawned.Replace("00000000000a", "00000000000b")
            .Replace("resp_child_1", "resp_child_3").Replace("resp_child_2", "resp_child_4");
        using var fixture = CodexFixtures.FsFixture(
            ("codex/sessions/spawned.jsonl", spawned), ("codex/sessions/spawned-second.jsonl", sibling));
        using var report = Render(fixture, ReportKind.Daily, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 1));
        var totals = report.RootElement.GetProperty("totals");
        Assert.Equal(32_000, totals.GetProperty("inputTokens").GetInt64());
        Assert.Equal(8_000, totals.GetProperty("cacheReadTokens").GetInt64());
        Assert.Equal(400, totals.GetProperty("outputTokens").GetInt64());
        Assert.Equal(40_400, totals.GetProperty("totalTokens").GetInt64());
    }
}
