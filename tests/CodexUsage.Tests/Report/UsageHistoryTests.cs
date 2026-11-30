using System.Globalization;
using CodexUsage.Report;
using CodexUsage.Tests.Paths;

namespace CodexUsage.Tests.Report;

// Tests for UsageSnapshot.History (chart buckets; not a port of ccusage).
public class UsageHistoryTests
{
    private const string Unpriced = "totally-unknown-model-xyz";

    private sealed record Ev(string Timestamp, string Model, int Input);

    private static DateTimeOffset Utc(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static TimeZoneInfo Zone(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    private static void WriteRollouts(TempDir dir, IEnumerable<Ev> events)
    {
        int index = 0;
        foreach (var e in events)
        {
            dir.WriteFile(
                $"home/sessions/x/rollout-{index++}.jsonl",
                $"{{\"timestamp\":\"{e.Timestamp}\",\"type\":\"turn_context\",\"payload\":{{\"model\":\"{e.Model}\"}}}}\n"
                + $"{{\"timestamp\":\"{e.Timestamp}\",\"type\":\"event_msg\",\"payload\":{{\"type\":\"token_count\",\"info\":{{\"last_token_usage\":{{\"input_tokens\":{e.Input.ToString(CultureInfo.InvariantCulture)},\"cached_input_tokens\":0,\"output_tokens\":10,\"reasoning_output_tokens\":0,\"total_tokens\":{(e.Input + 10).ToString(CultureInfo.InvariantCulture)}}}}}}}}}\n");
        }
    }

    private static UsageSnapshot Load(string now, TimeZoneInfo zone, params Ev[] events)
    {
        using var dir = new TempDir();
        WriteRollouts(dir, events);
        var service = new UsageService([dir.PathOf("home")]);
        return service.Load(Utc(now), zone, PricingMode.Offline, null);
    }

    private static UsageHistory History(string now, TimeZoneInfo zone, params Ev[] events) =>
        Load(now, zone, events).History!;

    private static DateTime At(int y, int m, int d, int h = 0) => new(y, m, d, h, 0, 0, DateTimeKind.Unspecified);

    private static long Tokens(UsagePeriod period, int bucket) => period.Buckets[bucket].TotalTokens;

    private static void AssertConsistent(UsagePeriod period)
    {
        Assert.Equal(period.Total.TotalTokens, period.Buckets.Sum(b => b.TotalTokens));
        Assert.Equal(period.Total.CostUsd, period.Buckets.Sum(b => b.CostUsd), 1e-9);
        var bucketModels = period.Buckets.SelectMany(b => b.Models).GroupBy(m => m.Model, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.TotalTokens), StringComparer.Ordinal);
        Assert.Equal(period.Total.Models.Count, bucketModels.Count);
        foreach (var model in period.Total.Models)
        {
            Assert.Equal(model.TotalTokens, bucketModels[model.Model]);
        }
        foreach (var bucket in period.Buckets)
        {
            Assert.Equal(bucket.Models.Select(m => m.Model).Order(StringComparer.Ordinal), bucket.Models.Select(m => m.Model));
            Assert.Equal(bucket.TotalTokens, bucket.Models.Sum(m => m.TotalTokens));
        }
        for (int i = 1; i < period.Buckets.Count; i++)
        {
            Assert.True(period.Buckets[i].Start > period.Buckets[i - 1].Start);
        }
    }

    [Fact]
    public void BucketCountsAndRanges()
    {
        var h = History("2026-01-02T12:00:00Z", TimeZoneInfo.Utc);
        Assert.Equal(24, h.Day.Buckets.Count);
        Assert.Equal(At(2026, 1, 2), h.Day.Buckets[0].Start);
        Assert.Equal(At(2026, 1, 2, 23), h.Day.Buckets[^1].Start);
        Assert.Equal(DateTimeKind.Unspecified, h.Day.Buckets[0].Start.Kind);
        Assert.Equal(31, h.Month.Buckets.Count);
        Assert.Equal(At(2026, 1, 1), h.Month.Buckets[0].Start);
        Assert.Equal(At(2026, 1, 31), h.Month.Buckets[^1].Start);
        Assert.Equal(92, h.ThreeMonths.Buckets.Count);
        Assert.Equal(At(2025, 11, 1), h.ThreeMonths.Buckets[0].Start);
        Assert.Equal(At(2026, 1, 31), h.ThreeMonths.Buckets[^1].Start);
        Assert.Equal(new DateOnly(2025, 11, 1), h.ThreeMonths.Total.From);
        Assert.Equal(new DateOnly(2026, 1, 2), h.ThreeMonths.Total.To);
        Assert.Equal(new DateOnly(2026, 1, 1), h.Month.Total.From);
        Assert.Equal(new DateOnly(2026, 1, 2), h.Month.Total.To);
    }

    [Theory]
    [InlineData("2026-02-10T12:00:00Z", 28, 31 + 31 + 28)]
    [InlineData("2028-02-10T12:00:00Z", 29, 31 + 31 + 29)]
    public void FebruaryLengths(string now, int month, int quarter)
    {
        var h = History(now, TimeZoneInfo.Utc);
        Assert.Equal(month, h.Month.Buckets.Count);
        Assert.Equal(quarter, h.ThreeMonths.Buckets.Count);
        Assert.Equal(month, h.Month.Buckets[^1].Start.Day);
    }

    [Fact]
    public void HourPlacementFollowsTheZone()
    {
        var utc = History("2026-01-15T12:00:00Z", TimeZoneInfo.Utc, new Ev("2026-01-15T10:30:00Z", "gpt-5", 1000));
        Assert.Equal(1010, Tokens(utc.Day, 10));
        Assert.Equal(1010, utc.Day.Total.TotalTokens);
        var tokyo = History("2026-01-15T12:00:00Z", Zone("Asia/Tokyo"), new Ev("2026-01-15T10:30:00Z", "gpt-5", 1000));
        Assert.Equal(1010, Tokens(tokyo.Day, 19));
        Assert.Equal(0, Tokens(tokyo.Day, 10));
    }

    [Fact]
    public void EventsAroundLocalMidnightLandInTheRightDay()
    {
        var h = History(
            "2026-01-16T03:00:00Z", Zone("Asia/Tokyo"),
            new Ev("2026-01-15T14:59:59Z", "gpt-5", 100),
            new Ev("2026-01-15T15:00:00Z", "gpt-5", 200));
        Assert.Equal(110, Tokens(h.Month, 14));
        Assert.Equal(210, Tokens(h.Month, 15));
        Assert.Equal(210, Tokens(h.Day, 0));
        Assert.Equal(210, h.Day.Total.TotalTokens);
    }

    [Fact]
    public void EventsOutsideTheWindowAreExcluded()
    {
        var h = History(
            "2026-01-15T12:00:00Z", TimeZoneInfo.Utc,
            new Ev("2025-10-31T23:59:59Z", "gpt-5", 100),
            new Ev("2025-11-01T00:00:00Z", "gpt-5", 200),
            new Ev("2026-01-16T00:00:00Z", "gpt-5", 400),
            new Ev("2026-01-15T11:00:00Z", "gpt-5", 800));
        Assert.Equal(210 + 810, h.ThreeMonths.Total.TotalTokens);
        Assert.Equal(810, h.Month.Total.TotalTokens);
        Assert.Equal(810, h.Day.Total.TotalTokens);
        Assert.Equal(0, h.Month.Buckets[15].TotalTokens);
        Assert.Equal(210, Tokens(h.ThreeMonths, 0));
        AssertConsistent(h.ThreeMonths);
    }

    [Fact]
    public void SumsMatchTotalsAcrossModelsAndMonths()
    {
        var h = History(
            "2026-01-20T12:00:00Z", TimeZoneInfo.Utc,
            new Ev("2025-11-03T08:00:00Z", "gpt-5", 1000),
            new Ev("2025-11-03T09:00:00Z", Unpriced, 2000),
            new Ev("2025-12-25T08:00:00Z", "gpt-5", 3000),
            new Ev("2025-12-25T08:00:01Z", "gpt-5-mini", 4000),
            new Ev("2026-01-05T08:00:00Z", "gpt-5", 5000),
            new Ev("2026-01-20T01:00:00Z", "gpt-5", 6000),
            new Ev("2026-01-20T02:00:00Z", Unpriced, 7000));
        AssertConsistent(h.Day);
        AssertConsistent(h.Month);
        AssertConsistent(h.ThreeMonths);
        var unpriced = h.ThreeMonths.Total.Models.Single(m => m.Model == Unpriced);
        Assert.True(unpriced.MissingPricing);
        Assert.Equal(0.0, unpriced.CostUsd);
        Assert.True(h.ThreeMonths.Total.CostUsd > 0);
        Assert.Equal(5010 + 6010 + 7010, h.Month.Total.TotalTokens);
        Assert.Equal(1010 + 2010 + 3010 + 4010 + 5010 + 6010 + 7010, h.ThreeMonths.Total.TotalTokens);
        Assert.Equal(13020, h.Day.Total.TotalTokens);
    }

    [Fact]
    public void TotalsAreTheSnapshotSections()
    {
        var snapshot = Load("2026-01-20T12:00:00Z", TimeZoneInfo.Utc, new Ev("2026-01-20T01:00:00Z", "gpt-5", 6000));
        Assert.Same(snapshot.Today, snapshot.History!.Day.Total);
        Assert.Same(snapshot.MonthToDate, snapshot.History.Month.Total);
    }

    [Fact]
    public void ThreeMonthTotalIsTheSumOfThreeMonths()
    {
        var h = History(
            "2026-03-20T12:00:00Z", TimeZoneInfo.Utc,
            new Ev("2026-01-31T23:59:59Z", "gpt-5", 100),
            new Ev("2026-02-01T00:00:00Z", "gpt-5", 200),
            new Ev("2026-02-28T23:00:00Z", "gpt-5", 300),
            new Ev("2026-03-01T00:00:00Z", "gpt-5", 400),
            new Ev("2026-03-20T11:00:00Z", "gpt-5", 500));
        long Month(int month) => h.ThreeMonths.Buckets.Where(b => b.Start.Month == month).Sum(b => b.TotalTokens);
        Assert.Equal(110, Month(1));
        Assert.Equal(210 + 310, Month(2));
        Assert.Equal(410 + 510, Month(3));
        Assert.Equal(Month(1) + Month(2) + Month(3), h.ThreeMonths.Total.TotalTokens);
        Assert.Equal(new DateOnly(2026, 1, 1), h.ThreeMonths.Total.From);
        Assert.Equal(new DateOnly(2026, 3, 20), h.ThreeMonths.Total.To);
        Assert.Equal(31 + 28 + 31, h.ThreeMonths.Buckets.Count);
    }

    [Fact]
    public void SeparateLayersGiveZeroCostForTheDisplayModeMonthly()
    {
        using var dir = new TempDir();
        WriteRollouts(dir, [new Ev("2026-01-15T10:00:00Z", "gpt-5", 1000), new Ev("2026-01-05T10:00:00Z", "gpt-5", 2000)]);
        string config = dir.WriteFile(
            "ccusage.json", "{\"defaults\":{\"offline\":true},\"commands\":{\"monthly\":{\"mode\":\"display\"}}}");
        var service = new UsageService([dir.PathOf("home")], ConfigSource.Explicit(config));
        var h = service.Load(Utc("2026-01-15T12:00:00Z"), TimeZoneInfo.Utc, null, null).History!;
        Assert.True(h.Day.Total.CostUsd > 0);
        Assert.True(h.Day.Buckets[10].CostUsd > 0);
        Assert.Equal(0.0, h.Month.Total.CostUsd);
        Assert.Equal(0.0, h.ThreeMonths.Total.CostUsd);
        Assert.All(h.Month.Buckets, b => Assert.Equal(0.0, b.CostUsd));
        Assert.All(h.ThreeMonths.Buckets, b => Assert.Equal(0.0, b.CostUsd));
        Assert.Equal(3020, h.ThreeMonths.Total.TotalTokens);
    }

    [Fact]
    public void DstFallBackHourOccursTwice()
    {
        var h = History(
            "2025-10-26T12:00:00Z", Zone("Europe/Warsaw"),
            new Ev("2025-10-26T00:30:00Z", "gpt-5", 100),
            new Ev("2025-10-26T01:30:00Z", "gpt-5", 200));
        Assert.Equal(24, h.Day.Buckets.Count);
        Assert.Equal(320, Tokens(h.Day, 2));
        Assert.Equal(320, h.Day.Total.TotalTokens);
        AssertConsistent(h.Day);
    }

    [Fact]
    public void DstSpringForwardDayStillHas24Buckets()
    {
        var h = History(
            "2025-03-30T12:00:00Z", Zone("Europe/Warsaw"),
            new Ev("2025-03-30T01:30:00Z", "gpt-5", 100));
        Assert.Equal(24, h.Day.Buckets.Count);
        Assert.Equal(110, h.Day.Total.TotalTokens);
        Assert.Equal(110, Tokens(h.Day, 3));
    }

    [Fact]
    public void EmptyHomeHasZeroedFullBuckets()
    {
        var snapshot = Load("2026-01-02T12:00:00Z", TimeZoneInfo.Utc);
        var h = snapshot.History!;
        Assert.Equal(24, h.Day.Buckets.Count);
        Assert.Equal(31, h.Month.Buckets.Count);
        Assert.Equal(92, h.ThreeMonths.Buckets.Count);
        foreach (var period in new[] { h.Day, h.Month, h.ThreeMonths })
        {
            Assert.Equal(0, period.Total.TotalTokens);
            Assert.Equal(0.0, period.Total.CostUsd);
            Assert.Empty(period.Total.Models);
            Assert.All(period.Buckets, b =>
            {
                Assert.Equal(0, b.TotalTokens);
                Assert.Equal(0.0, b.CostUsd);
                Assert.Empty(b.Models);
            });
        }
    }

    [Fact]
    public void HistoryAddsNoFileReads()
    {
        using var dir = new TempDir();
        WriteRollouts(dir, [
            new Ev("2026-01-15T10:00:00Z", "gpt-5", 1000),
            new Ev("2026-01-14T10:00:00Z", "gpt-5", 2000),
            new Ev("2025-12-14T10:00:00Z", "gpt-5", 3000),
        ]);
        var service = new UsageService([dir.PathOf("home")]);
        var now = Utc("2026-01-15T12:00:00Z");
        var first = service.Load(now, TimeZoneInfo.Utc, PricingMode.Offline, null);
        Assert.Equal(3, service.Rollouts.Reads);
        var second = service.Load(now, TimeZoneInfo.Utc, PricingMode.Offline, null);
        Assert.Equal(3, service.Rollouts.Reads);
        Assert.Equal(first.History!.ThreeMonths.Total.TotalTokens, second.History!.ThreeMonths.Total.TotalTokens);
    }
}
