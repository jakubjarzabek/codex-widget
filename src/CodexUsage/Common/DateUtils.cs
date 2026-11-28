using System.Globalization;
using System.Text;

namespace CodexUsage.Common;

// Port of ccusage-cli date.rs: IsoDate (year/month/day, any i32 year)
internal readonly record struct IsoDate(int Year, uint Month, uint Day)
{
    // Port of date.rs: IsoDate::from_ymd
    public static IsoDate? FromYmd(int year, uint month, uint day)
    {
        if (month < 1 || month > 12 || day == 0 || day > DaysInMonth(year, month))
        {
            return null;
        }
        return new IsoDate(year, month, day);
    }

    // Port of date.rs: IsoDate::days_since_epoch
    public long DaysSinceEpoch() => DaysFromCivil(Year, Month, Day);

    // Port of date.rs: IsoDate::from_epoch_days
    public static IsoDate FromEpochDays(long days)
    {
        var (year, month, day) = CivilFromDays(days);
        return new IsoDate(year, month, day);
    }

    // Port of date.rs: IsoDate::parts
    public (int Year, uint Month, uint Day) Parts() => (Year, Month, Day);

    // Port of date.rs: IsoDate::checked_add_days
    public IsoDate? CheckedAddDays(long days)
    {
        long current = DaysSinceEpoch();
        long sum;
        try
        {
            sum = checked(current + days);
        }
        catch (OverflowException)
        {
            return null;
        }
        return FromEpochDays(sum);
    }

    // Port of date.rs: IsoDate::civil -- jiff accepts years -9999..=9999.
    public bool HasCivil => Year >= -9999 && Year <= 9999;

    // Port of date.rs: impl Display for IsoDate ("{:04}-{:02}-{:02}")
    public override string ToString() =>
        DateUtils.Pad(Year, 4) + "-" + DateUtils.Pad(Month, 2) + "-" + DateUtils.Pad(Day, 2);

    // Port of date.rs: IsoDate::parse (dashed only: YYYY-MM-DD)
    public static IsoDate? Parse(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length == 10 && bytes[4] == (byte)'-' && bytes[7] == (byte)'-')
        {
            if (DateUtils.ParseDigits(bytes.AsSpan(0, 4)) is not { } y
                || DateUtils.ParseDigits(bytes.AsSpan(5, 2)) is not { } m
                || DateUtils.ParseDigits(bytes.AsSpan(8, 2)) is not { } d
                || y > int.MaxValue)
            {
                return null;
            }
            return FromYmd((int)y, m, d);
        }
        return null;
    }

    public DateOnly ToDateOnly()
    {
        if (Year < 1)
        {
            return DateOnly.MinValue;
        }
        if (Year > 9999)
        {
            return DateOnly.MaxValue;
        }
        return new DateOnly(Year, (int)Month, (int)Day);
    }

    // Port of date.rs: days_in_month
    private static uint DaysInMonth(int year, uint month) => month switch
    {
        1 or 3 or 5 or 7 or 8 or 10 or 12 => 31,
        4 or 6 or 9 or 11 => 30,
        2 when IsLeapYear(year) => 29,
        2 => 28,
        _ => 0,
    };

    // Port of date.rs: is_leap_year
    private static bool IsLeapYear(int year) => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    // Port of date.rs: days_from_civil
    private static long DaysFromCivil(int year, uint month, uint day)
    {
        long y = (long)year - (month <= 2 ? 1 : 0);
        long era = DateUtils.DivEuclid(y, 400);
        long yearOfEra = y - era * 400;
        long monthPrime = (long)month + (month > 2 ? -3 : 9);
        long dayOfYear = (153 * monthPrime + 2) / 5 + (long)day - 1;
        long dayOfEra = yearOfEra * 365 + yearOfEra / 4 - yearOfEra / 100 + dayOfYear;
        return era * 146_097 + dayOfEra - 719_468;
    }

    // Port of date.rs: civil_from_days
    private static (int, uint, uint) CivilFromDays(long days)
    {
        days += 719_468;
        long era = DateUtils.DivEuclid(days, 146_097);
        long dayOfEra = days - era * 146_097;
        long yearOfEra = (dayOfEra - dayOfEra / 1_460 + dayOfEra / 36_524 - dayOfEra / 146_096) / 365;
        long year = yearOfEra + era * 400;
        long dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100);
        long monthPrime = (5 * dayOfYear + 2) / 153;
        long day = dayOfYear - (153 * monthPrime + 2) / 5 + 1;
        long month = monthPrime + (monthPrime < 10 ? 3 : -9);
        year += month <= 2 ? 1 : 0;
        return (unchecked((int)year), (uint)month, (uint)day);
    }
}

// Port of date_utils.rs: UtcParts
internal readonly record struct UtcParts(int Year, uint Month, uint Day, uint Hour, uint Minute, uint Second, uint Millisecond);

// Port of ccusage-core date_utils.rs (TimestampMs is a plain `long` of UTC milliseconds) and
// adapters/common timestamps.rs: epoch_secs_or_millis
internal static class DateUtils
{
    public const long MillisPerSecond = 1_000;
    public const long MillisPerMinute = 60 * MillisPerSecond;
    public const long MillisPerHour = 60 * MillisPerMinute;
    public const long MillisPerDay = 24 * MillisPerHour;

    // jiff Timestamp range: -377705023201 ..= 253402207200 seconds.
    private const long JiffMinMillis = -377_705_023_201_000;
    private const long JiffMaxMillis = 253_402_207_200_999;

    private const long SecondsBelow = 10_000_000_000;

    // Rust i64::div_euclid / rem_euclid
    internal static long DivEuclid(long a, long b)
    {
        long q = a / b;
        if (a % b < 0)
        {
            return b > 0 ? q - 1 : q + 1;
        }
        return q;
    }

    internal static long RemEuclid(long a, long b)
    {
        long r = a % b;
        if (r < 0)
        {
            return r + Math.Abs(b);
        }
        return r;
    }

    // Rust `{:0N}` for integers
    internal static string Pad(long value, int width)
    {
        if (value < 0)
        {
            return "-" + (-value).ToString(CultureInfo.InvariantCulture).PadLeft(width - 1, '0');
        }
        return value.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0');
    }

    // Port of date.rs: parse_digits (u32, checked)
    internal static uint? ParseDigits(ReadOnlySpan<byte> bytes)
    {
        uint value = 0;
        foreach (byte b in bytes)
        {
            if (b < (byte)'0' || b > (byte)'9')
            {
                return null;
            }
            ulong next = (ulong)value * 10 + (uint)(b - (byte)'0');
            if (next > uint.MaxValue)
            {
                return null;
            }
            value = (uint)next;
        }
        return value;
    }

    // Port of TimestampMs::from_instant_millis
    public static long? FromInstantMillis(long millis) =>
        millis >= JiffMinMillis && millis <= JiffMaxMillis ? millis : null;

    // Port of TimestampMs::from_unix_seconds
    public static long? FromUnixSeconds(long seconds)
    {
        try
        {
            return checked(seconds * MillisPerSecond);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    // Port of TimestampMs::checked_add_millis
    public static long? CheckedAddMillis(long timestamp, long millis)
    {
        try
        {
            return checked(timestamp + millis);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    // Port of TimestampMs::checked_sub_millis
    public static long? CheckedSubMillis(long timestamp, long millis)
    {
        try
        {
            return checked(timestamp - millis);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    // Port of TimestampMs::duration_since (saturating_sub)
    public static long DurationSince(long timestamp, long earlier)
    {
        try
        {
            return checked(timestamp - earlier);
        }
        catch (OverflowException)
        {
            return timestamp >= 0 ? long.MaxValue : long.MinValue;
        }
    }

    // Port of TimestampMs::floor_to_hour
    public static long FloorToHour(long timestamp) => unchecked(DivEuclid(timestamp, MillisPerHour) * MillisPerHour);

    // Port of TimestampMs::utc_parts
    public static UtcParts UtcPartsOf(long timestamp)
    {
        long seconds = DivEuclid(timestamp, MillisPerSecond);
        uint millisecond = (uint)RemEuclid(timestamp, MillisPerSecond);
        long days = DivEuclid(seconds, 86_400);
        long secondOfDay = RemEuclid(seconds, 86_400);
        var (year, month, day) = IsoDate.FromEpochDays(days).Parts();
        return new UtcParts(
            year,
            month,
            day,
            (uint)(secondOfDay / 3_600),
            (uint)((secondOfDay % 3_600) / 60),
            (uint)(secondOfDay % 60),
            millisecond);
    }

    // Port of date_utils.rs: parse_ts_timestamp
    public static long? ParseTsTimestamp(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        uint millis;
        int timezoneStart;
        if ((bytes.Length == 20 || bytes.Length == 25)
            && (bytes[19] == (byte)'Z' || bytes[19] == (byte)'+' || bytes[19] == (byte)'-'))
        {
            millis = 0;
            timezoneStart = 19;
        }
        else if ((bytes.Length == 24 || bytes.Length == 29) && bytes[19] == (byte)'.')
        {
            if (ParseDigits(bytes.AsSpan(20, 3)) is not { } m)
            {
                return null;
            }
            millis = m;
            timezoneStart = 23;
        }
        else
        {
            return null;
        }
        if (bytes[4] != (byte)'-'
            || bytes[7] != (byte)'-'
            || bytes[10] != (byte)'T'
            || bytes[13] != (byte)':'
            || bytes[16] != (byte)':')
        {
            return null;
        }
        if (ParseDigits(bytes.AsSpan(0, 4)) is not { } yearRaw || yearRaw > int.MaxValue)
        {
            return null;
        }
        int year = (int)yearRaw;
        if (ParseDigits(bytes.AsSpan(5, 2)) is not { } month
            || ParseDigits(bytes.AsSpan(8, 2)) is not { } day
            || ParseDigits(bytes.AsSpan(11, 2)) is not { } hour
            || ParseDigits(bytes.AsSpan(14, 2)) is not { } minute
            || ParseDigits(bytes.AsSpan(17, 2)) is not { } second)
        {
            return null;
        }
        if (hour > 23 || minute > 59 || second > 59)
        {
            return null;
        }
        if (ParseTimezoneOffset(bytes.AsSpan(timezoneStart)) is not { } timezoneOffset)
        {
            return null;
        }
        if (IsoDate.FromYmd(year, month, day) is not { } date)
        {
            return null;
        }
        try
        {
            long timestamp = checked(
                checked(
                    checked(
                        checked(date.DaysSinceEpoch() * MillisPerDay + (long)hour * MillisPerHour)
                        + (long)minute * MillisPerMinute)
                    + (long)second * MillisPerSecond)
                + (long)millis);
            return CheckedSubMillis(timestamp, timezoneOffset * MillisPerMinute);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    // Port of date_utils.rs: parse_timezone_offset
    private static long? ParseTimezoneOffset(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 1 && bytes[0] == (byte)'Z')
        {
            return 0;
        }
        if (bytes.Length != 6 || (bytes[0] != (byte)'+' && bytes[0] != (byte)'-') || bytes[3] != (byte)':')
        {
            return null;
        }
        if (ParseDigits(bytes.Slice(1, 2)) is not { } hours || ParseDigits(bytes.Slice(4, 2)) is not { } minutes)
        {
            return null;
        }
        if (hours > 23 || minutes > 59)
        {
            return null;
        }
        long offset = hours * 60 + minutes;
        return bytes[0] == (byte)'+' ? offset : -offset;
    }

    // Port of date_utils.rs: date_range_bounds_ms (DateBound -> its day)
    public static (long? Start, long? End) DateRangeBoundsMs(IsoDate? since, IsoDate? until, TimeZoneInfo timezone)
    {
        long? start = since is { } s ? StartOfDayMs(s, timezone) : null;
        long? end = null;
        if (until is { } u && u.CheckedAddDays(1) is { } next)
        {
            end = StartOfDayMs(next, timezone);
        }
        return (start, end);
    }

    public static (long? Start, long? End) DateRangeBoundsMs(DateOnly? since, DateOnly? until, TimeZoneInfo timezone) =>
        DateRangeBoundsMs(
            since is { } s ? new IsoDate(s.Year, (uint)s.Month, (uint)s.Day) : null,
            until is { } u ? new IsoDate(u.Year, (uint)u.Month, (uint)u.Day) : null,
            timezone);

    // Port of date_utils.rs: start_of_day_ms (jiff `to_zoned` uses the "compatible" disambiguation:
    // earlier instant for a fold, clock moved forward for a gap)
    private static long? StartOfDayMs(IsoDate date, TimeZoneInfo timezone)
    {
        if (!date.HasCivil || date.Year < 1 || date.Year > 9999)
        {
            return null;
        }
        DateTime local;
        try
        {
            local = new DateTime(date.Year, (int)date.Month, (int)date.Day, 0, 0, 0, DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
        TimeSpan offset;
        if (timezone.IsInvalidTime(local))
        {
            offset = timezone.GetUtcOffset(local);
        }
        else if (timezone.IsAmbiguousTime(local))
        {
            offset = timezone.GetAmbiguousTimeOffsets(local).Max();
        }
        else
        {
            offset = timezone.GetUtcOffset(local);
        }
        long localMillis = (local.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;
        return localMillis - (long)offset.TotalMilliseconds;
    }

    // Port of date_utils.rs: resolve_tz. null (and "local") mirrors jiff TimeZone::system(): the TZ
    // environment variable when it names a resolvable zone, else the machine's local zone.
    public static TimeZoneInfo ResolveTz(string? timezone)
    {
        if (timezone is null || timezone == "local")
        {
            return SystemZone();
        }
        if (timezone == "UTC" || timezone == "Etc/UTC")
        {
            return TimeZoneInfo.Utc;
        }
        return TimeZoneInfo.FindSystemTimeZoneById(timezone);
    }

    // Port of ReportTimezone::system_zone (jiff TimeZone::system)
    public static TimeZoneInfo SystemZone()
    {
        var tz = Environment.GetEnvironmentVariable("TZ");
        if (!string.IsNullOrEmpty(tz))
        {
            var name = tz.StartsWith(':') ? tz[1..] : tz;
            if (name == "UTC" || name == "Etc/UTC")
            {
                return TimeZoneInfo.Utc;
            }
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(name);
            }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
            {
            }
        }
        return TimeZoneInfo.Local;
    }

    // Port of date_utils.rs: date_at (as an IsoDate that keeps years outside DateOnly's range)
    public static IsoDate DateAtIso(long timestamp, TimeZoneInfo timezone)
    {
        if (FromInstantMillis(timestamp) is not null)
        {
            long offsetMillis;
            if (timestamp >= -62_135_596_800_000 && timestamp <= 253_402_300_799_999)
            {
                offsetMillis = (long)timezone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(timestamp)).TotalMilliseconds;
            }
            else
            {
                offsetMillis = (long)timezone.BaseUtcOffset.TotalMilliseconds;
            }
            return IsoDate.FromEpochDays(DivEuclid(timestamp + offsetMillis, MillisPerDay));
        }
        return IsoDate.FromEpochDays(DivEuclid(timestamp, MillisPerDay));
    }

    // Port of date_utils.rs: date_at (IsoDate -> DateOnly; years outside 1..=9999 are clamped)
    public static DateOnly DateAt(long timestamp, TimeZoneInfo timezone) => DateAtIso(timestamp, timezone).ToDateOnly();

    // Port of date_utils.rs: format_rfc3339_millis
    public static string FormatRfc3339Millis(long timestamp)
    {
        var p = UtcPartsOf(timestamp);
        return Pad(p.Year, 4) + "-" + Pad(p.Month, 2) + "-" + Pad(p.Day, 2)
            + "T" + Pad(p.Hour, 2) + ":" + Pad(p.Minute, 2) + ":" + Pad(p.Second, 2)
            + "." + Pad(p.Millisecond, 3) + "Z";
    }

    // Port of timestamps.rs: epoch_secs_or_millis
    public static long? EpochSecsOrMillis(long raw)
    {
        if (raw <= 0)
        {
            return null;
        }
        long millis;
        if (raw < SecondsBelow)
        {
            if (FromUnixSeconds(raw) is not { } scaled)
            {
                return null;
            }
            millis = scaled;
        }
        else
        {
            millis = raw;
        }
        return FromInstantMillis(millis);
    }
}
