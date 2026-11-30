using System.Globalization;
using CodexUsage.Common;
using CodexUsage.Config;

namespace CodexUsage.Tests.Common;

public class DateUtilsTests
{
    private const long Jan2Utc = 1_767_312_000_000;

    // Port of date_utils.rs: accepts_only_millis_that_name_a_representable_instant
    [Fact]
    public void AcceptsOnlyMillisThatNameARepresentableInstant()
    {
        Assert.Equal(Jan2Utc, DateUtils.FromInstantMillis(Jan2Utc));
        foreach (long millis in new[] { 9_000_000_000_000_000_000, long.MaxValue, long.MinValue })
        {
            Assert.Null(DateUtils.FromInstantMillis(millis));
        }
    }

    // Port of date_utils.rs: formats_local_dates_across_dst_boundaries
    [Fact]
    public void FormatsLocalDatesAcrossDstBoundaries()
    {
        var timezone = DateUtils.ResolveTz("Europe/London");
        foreach (var (timestamp, expected) in new[]
        {
            ("2026-03-28T23:30:00Z", "2026-03-28"),
            ("2026-03-29T23:30:00Z", "2026-03-30"),
            ("2026-10-24T23:30:00Z", "2026-10-25"),
            ("2026-10-25T23:30:00Z", "2026-10-25"),
        })
        {
            long ts = DateUtils.ParseTsTimestamp(timestamp)!.Value;
            Assert.Equal(expected, DateUtils.DateAtIso(ts, timezone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Assert.Equal(DateOnly.ParseExact(expected, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateUtils.DateAtIso(ts, timezone));
        }
    }

    // Port of date_utils.rs: handles_documented_timezone_aliases_without_a_zoneinfo_lookup
    [Fact]
    public void HandlesDocumentedTimezoneAliasesWithoutAZoneinfoLookup()
    {
        Assert.Same(TimeZoneInfo.Utc, DateUtils.ResolveTz("UTC"));
        Assert.Same(TimeZoneInfo.Utc, DateUtils.ResolveTz("Etc/UTC"));
        var system = DateUtils.SystemZone();
        foreach (string? timezone in new string?[] { "local", null })
        {
            Assert.Equal(system.Id, DateUtils.ResolveTz(timezone).Id);
        }
    }

    // Port of timestamps.rs: reads_an_epoch_number_by_its_magnitude
    [Fact]
    public void ReadsAnEpochNumberByItsMagnitude()
    {
        Assert.Equal(1_767_225_600_000L, DateUtils.EpochSecsOrMillis(1_767_225_600));
        Assert.Equal(1_767_225_600_000L, DateUtils.EpochSecsOrMillis(1_767_225_600_000));
        Assert.Equal(9_999_999_999_000L, DateUtils.EpochSecsOrMillis(9_999_999_999));
        Assert.Equal(10_000_000_000L, DateUtils.EpochSecsOrMillis(10_000_000_000));
    }

    // Port of timestamps.rs: an_epoch_number_that_names_no_instant_is_no_timestamp
    [Fact]
    public void AnEpochNumberThatNamesNoInstantIsNoTimestamp()
    {
        Assert.Null(DateUtils.EpochSecsOrMillis(0));
        Assert.Null(DateUtils.EpochSecsOrMillis(-1));
        Assert.Null(DateUtils.EpochSecsOrMillis(long.MaxValue));
    }

    // date_utils.rs: format_rfc3339_millis ("{:04}-{:02}-{:02}T{:02}:{:02}:{:02}.{:03}Z"), utc_parts
    [Fact]
    public void FormatsRfc3339Millis()
    {
        Assert.Equal("1970-01-01T00:00:00.000Z", DateUtils.FormatRfc3339Millis(0));
        Assert.Equal("2026-01-02T03:04:05.123Z", DateUtils.FormatRfc3339Millis(1_767_323_045_123));
        Assert.Equal("1969-12-31T23:59:59.999Z", DateUtils.FormatRfc3339Millis(-1));
        Assert.Equal("0001-01-02T00:00:00.000Z",
            DateUtils.FormatRfc3339Millis(DateUtils.ParseTsTimestamp("0001-01-02T00:00:00Z")!.Value));
    }

    // date_at near the edge of the supported instant range
    [Fact]
    public void DateAtNearTheRangeEdge()
    {
        var tokyo = DateUtils.ResolveTz("Asia/Tokyo");
        long late = DateUtils.ParseTsTimestamp("9999-12-30T00:00:00Z")!.Value;
        Assert.Equal("9999-12-30", DateUtils.DateAtIso(late, tokyo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Assert.Equal("2026-01-02",
            DateUtils.DateAtIso(DateUtils.ParseTsTimestamp("2026-01-01T20:00:00Z")!.Value, tokyo).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void RejectsTimestampsOutsideTheSupportedRange()
    {
        Assert.Null(DateUtils.ParseTsTimestamp("0000-01-01T00:00:00Z"));
        Assert.Null(DateUtils.ParseTsTimestamp("0001-01-01T00:30:00+01:00"));
        Assert.Null(DateUtils.ParseTsTimestamp("9999-12-31T23:59:59-05:00"));
        Assert.Null(DateUtils.FromYmd(0, 1, 1));
        Assert.Null(DateUtils.FromYmd(10000, 1, 1));
        Assert.Null(DateUtils.FromInstantMillis(long.MaxValue));
    }

    [Fact]
    public void ParsesMillisecondsExactly()
    {
        Assert.Equal(999, DateUtils.ParseTsTimestamp("9999-12-30T23:59:58.999Z")!.Value % 1000);
        Assert.Equal(1_767_323_045_123L, DateUtils.ParseTsTimestamp("2026-01-02T03:04:05.123Z"));
    }

    [Fact]
    public void DateFormattingIgnoresTheCurrentCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            Assert.Equal("20260102", ConfigSchema.FormatDateBound(new DateOnly(2026, 1, 2)));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }
}
