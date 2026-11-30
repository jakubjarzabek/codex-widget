using System.Globalization;
using System.Text;

namespace CodexUsage.Common;

// Port of ccusage-core date_utils.rs (TimestampMs is a plain `long` of UTC milliseconds) and
// adapters/common timestamps.rs: epoch_secs_or_millis
internal static class DateUtils
{
    public const long MillisPerSecond = 1_000;
    public const long MillisPerMinute = 60 * MillisPerSecond;
    public const long MillisPerHour = 60 * MillisPerMinute;

    public const long MillisPerDay = 24 * MillisPerHour;

    // Deliberate deviation: jiff accepts a wider range; instants outside .NET DateTime (minus a day of
    // offset slack) are treated as unparseable so native date APIs never throw.
    // Bases: DateTime.MinValue / MaxValue in Unix milliseconds.
    public const long SupportedMinMillis = -62_135_596_800_000 + MillisPerDay;
    public const long SupportedMaxMillis = 253_402_300_799_999 - MillisPerDay;

    private const long SecondsBelow = 10_000_000_000;

    // Port of date.rs: parse_digits (checked; limited to int range)
    internal static int? ParseDigits(ReadOnlySpan<byte> bytes)
    {
        int value = 0;
        foreach (byte b in bytes)
        {
            if (b < (byte)'0' || b > (byte)'9')
            {
                return null;
            }
            ulong next = (ulong)value * 10 + (uint)(b - (byte)'0');
            if (next > int.MaxValue)
            {
                return null;
            }
            value = (int)next;
        }
        return value;
    }

    // Port of TimestampMs::from_instant_millis
    public static long? FromInstantMillis(long millis) =>
        millis >= SupportedMinMillis && millis <= SupportedMaxMillis ? millis : null;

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

    // Port of TimestampMs::utc_parts
    public static DateTime UtcPartsOf(long timestamp)
    {
        long clamped = Math.Clamp(timestamp, SupportedMinMillis, SupportedMaxMillis);
        return DateTime.UnixEpoch.AddMilliseconds(clamped);
    }

    // Port of date_utils.rs: parse_ts_timestamp
    public static long? ParseTsTimestamp(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        int millis;
        int timezoneStart;
        
        if (bytes.Length is 20 or 25
            && (bytes[19] == (byte)'Z' || bytes[19] == (byte)'+' || bytes[19] == (byte)'-'))
        {
            millis = 0;
            timezoneStart = 19;
        }
        else if (bytes.Length is 24 or 29 && bytes[19] == (byte)'.')
        {
            if (!int.TryParse(bytes.AsSpan(20, 3), out var m))
                return null;
            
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
        
        if (!int.TryParse(bytes.AsSpan(0, 4), NumberStyles.None, null, out var year))
            return null;
        
        if (ParseDigits(bytes.AsSpan(5, 2)) is not { } month
            || ParseDigits(bytes.AsSpan(8, 2)) is not { } day
            || ParseDigits(bytes.AsSpan(11, 2)) is not { } hour
            || ParseDigits(bytes.AsSpan(14, 2)) is not { } minute
            || ParseDigits(bytes.AsSpan(17, 2)) is not { } second)
        {
            return null;
        }
        
        if (hour > 23 || minute > 59 || second > 59)
            return null;
        
        if (ParseTimezoneOffset(bytes.AsSpan(timezoneStart)) is not { } timezoneOffset)
            return null;
        
        if (FromYmd(year, month, day) is not { } date)
            return null;
        
        var time = new TimeOnly(hour, minute, second, millis);
        var dateTime = new DateTime(date, time);
        long timestamp = (dateTime - DateTime.UnixEpoch).Ticks / TimeSpan.TicksPerMillisecond;
        if (CheckedSubMillis(timestamp, timezoneOffset * MillisPerMinute) is not { } result)
            return null;

        return FromInstantMillis(result);
    }

    // Port of date.rs: IsoDate::from_ymd (years limited to DateOnly's 1..=9999 — deliberate deviation)
    public static DateOnly? FromYmd(int year, int month, int day)
    {
        if (year < 1 || year > 9999 || month < 1 || month > 12 || day == 0 || day > DateTime.DaysInMonth(year, month))
            return null;
        return new DateOnly(year, month, day);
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

    // Port of date_utils.rs: resolve_tz. null (and "local") mirrors jiff TimeZone::system(): the TZ
    // environment variable when it names a resolvable zone, else the machine's local zone.
    public static TimeZoneInfo ResolveTz(string? timezone)
    {
        return timezone switch
        {
            null or "local" => SystemZone(),
            "UTC" or "Etc/UTC" => TimeZoneInfo.Utc,
            _ => TimeZoneInfo.FindSystemTimeZoneById(timezone)
        };
    }

    // Port of ReportTimezone::system_zone (jiff TimeZone::system)
    public static TimeZoneInfo SystemZone()
    {
        var tz = Environment.GetEnvironmentVariable("TZ");
        if (string.IsNullOrEmpty(tz)) 
            return TimeZoneInfo.Local;
        
        var name = tz.StartsWith(':') ? tz[1..] : tz;
        if (name is "UTC" or "Etc/UTC")
            return TimeZoneInfo.Utc;
            
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
        }
        return TimeZoneInfo.Local;
    }

    // Port of date_utils.rs: date_at
    public static DateOnly DateAtIso(long timestamp, TimeZoneInfo timezone) =>
        DateOnly.FromDateTime(LocalAt(timestamp, timezone));

    // Wall-clock time of a UTC-millisecond timestamp in `timezone` (shared by DateAtIso and the chart buckets).
    public static DateTime LocalAt(long timestamp, TimeZoneInfo timezone)
    {
        long clamped = Math.Clamp(timestamp, SupportedMinMillis, SupportedMaxMillis);
        var local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(clamped), timezone);
        return local.DateTime;
    }

    public static string FormatRfc3339Millis(long timestamp) 
        => UtcPartsOf(timestamp).ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    // Port of adapters/common timestamps.rs: epoch_secs_or_millis
    public static long? EpochSecsOrMillis(long raw)
    {
        if (raw <= 0)
            return null;
        
        long millis;
        if (raw < SecondsBelow)
        {
            if (FromUnixSeconds(raw) is not { } scaled)
                return null;
            
            millis = scaled;
        }
        else
        {
            millis = raw;
        }
        
        return FromInstantMillis(millis);
    }
    
    public static DateOnly? ParseDateBound(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        int? year, month, day;
        if (bytes.Length == 10 && bytes[4] == (byte)'-' && bytes[7] == (byte)'-')
        {
            year = ParseDigits(bytes.AsSpan(0, 4));
            month = ParseDigits(bytes.AsSpan(5, 2));
            day = ParseDigits(bytes.AsSpan(8, 2));
        }
        else if (bytes.Length == 8)
        {
            year = ParseDigits(bytes.AsSpan(0, 4));
            month = ParseDigits(bytes.AsSpan(4, 2));
            day = ParseDigits(bytes.AsSpan(6, 2));
        }
        else
        {
            return null;
        }
        if (year is not { } y || month is not { } m || day is not { } d)
        {
            return null;
        }

        return FromYmd(y, m, d);
    }
}
