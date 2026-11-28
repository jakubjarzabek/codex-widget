using CodexUsage.Common;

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
            Assert.Equal(expected, DateUtils.DateAtIso(ts, timezone).ToString());
            Assert.Equal(DateOnly.ParseExact(expected, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                DateUtils.DateAt(ts, timezone));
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

    // Port of date_utils.rs: resolves_bounds_to_local_midnight
    [Fact]
    public void ResolvesBoundsToLocalMidnight()
    {
        var utc = DateUtils.ResolveTz("UTC");
        var day = IsoDate.Parse("2026-01-02");
        var (start, end) = DateUtils.DateRangeBoundsMs(day, day, utc);
        Assert.Equal(Jan2Utc, start);
        Assert.Equal(Jan2Utc + 24 * DateUtils.MillisPerHour, end); // until is inclusive: start of the next day

        var kiritimati = DateUtils.ResolveTz("Pacific/Kiritimati");
        var (kStart, _) = DateUtils.DateRangeBoundsMs(day, (IsoDate?)null, kiritimati);
        Assert.Equal(Jan2Utc - 14 * DateUtils.MillisPerHour, kStart);
    }

    // Port of date_utils.rs: spans_twenty_three_hours_across_a_spring_forward_day
    [Fact]
    public void SpansTwentyThreeHoursAcrossASpringForwardDay()
    {
        var newYork = DateUtils.ResolveTz("America/New_York");
        var day = IsoDate.Parse("2026-03-08");
        var (start, end) = DateUtils.DateRangeBoundsMs(day, day, newYork);
        Assert.Equal(23 * DateUtils.MillisPerHour, end!.Value - start!.Value);
    }

    // Port of date_utils.rs: leaves_bounds_open_when_they_have_no_instant
    [Fact]
    public void LeavesBoundsOpenWhenTheyHaveNoInstant()
    {
        var utc = DateUtils.ResolveTz("UTC");
        Assert.Equal(((long?)null, (long?)null), DateUtils.DateRangeBoundsMs((IsoDate?)null, (IsoDate?)null, utc));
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
        Assert.Equal("0000-01-01T00:00:00.000Z",
            DateUtils.FormatRfc3339Millis(DateUtils.ParseTsTimestamp("0000-01-01T00:00:00Z")!.Value));
    }

    // date.rs: IsoDate civil <-> epoch days, Display
    [Fact]
    public void IsoDateRoundTrips()
    {
        Assert.Equal(0, IsoDate.Parse("1970-01-01")!.Value.DaysSinceEpoch());
        Assert.Equal("2024-02-29", IsoDate.FromEpochDays(IsoDate.Parse("2024-02-29")!.Value.DaysSinceEpoch()).ToString());
        Assert.Null(IsoDate.Parse("2023-02-29"));
        Assert.Null(IsoDate.Parse("20260102"));
        Assert.Equal("2026-01-03", IsoDate.Parse("2026-01-02")!.Value.CheckedAddDays(1)!.Value.ToString());
        Assert.Equal("0000-01-01", new IsoDate(0, 1, 1).ToString());
    }

    // date_utils.rs: date_at falls back to a UTC day when jiff cannot represent the instant
    [Fact]
    public void DateAtOutsideTheInstantRangeFallsBackToUtcDays()
    {
        var tokyo = DateUtils.ResolveTz("Asia/Tokyo");
        long late = DateUtils.ParseTsTimestamp("9999-12-31T23:59:59Z")!.Value;
        Assert.Equal("9999-12-31", DateUtils.DateAtIso(late, tokyo).ToString());
        Assert.Equal("2026-01-02",
            DateUtils.DateAtIso(DateUtils.ParseTsTimestamp("2026-01-01T20:00:00Z")!.Value, tokyo).ToString());
    }
}
