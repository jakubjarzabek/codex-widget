namespace CodexUsage.Pricing;

internal static class PricingConstants
{
    // Port of rates.rs: DEFAULT_LONG_CONTEXT_THRESHOLD_TOKENS
    public const ulong DefaultLongContextThresholdTokens = 200_000;

    // Rust f64::EPSILON
    public const double F64Epsilon = 2.220446049250313e-16;

    // Port of date_utils.rs: MILLIS_PER_*
    public const long MillisPerSecond = 1_000;
    public const long MillisPerMinute = 60 * MillisPerSecond;
    public const long MillisPerHour = 60 * MillisPerMinute;
    public const long MillisPerDay = 24 * MillisPerHour;

    // Port of ccusage-cli date.rs: weekday_from_epoch_days
    public static uint WeekdayFromEpochDays(long days)
    {
        long value = (days + 4) % 7;
        if (value < 0)
        {
            value += 7;
        }
        return (uint)value;
    }

    // Port of Rust f64::max (a NaN operand yields the other operand).
    public static double RustMax(double a, double b)
    {
        if (double.IsNaN(a)) return b;
        if (double.IsNaN(b)) return a;
        return Math.Max(a, b);
    }

    // Port of Rust f64::total_cmp.
    public static int TotalCmp(double left, double right)
    {
        long l = BitConverter.DoubleToInt64Bits(left);
        long r = BitConverter.DoubleToInt64Bits(right);
        l ^= (long)((ulong)(l >> 63) >> 1);
        r ^= (long)((ulong)(r >> 63) >> 1);
        return l.CompareTo(r);
    }
}
