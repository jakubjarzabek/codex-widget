namespace CodexUsage.Pricing;

// Port of rates.rs: LongContextMode
internal enum LongContextMode
{
    Marginal,
    WholeRequest,
}

// Port of rates.rs: LongContextRates
internal readonly record struct LongContextRates
{
    public double? Input { get; init; }
    public double? Output { get; init; }
    public double? CacheCreate { get; init; }
    public double? CacheCreate1h { get; init; }
    public double? CacheRead { get; init; }

    // Port of rates.rs: LongContextRates::cache_rate
    internal double? CacheRate(double? explicitRate, double multiplier, double baseRate)
    {
        if (explicitRate.HasValue)
        {
            return explicitRate;
        }
        return Input.HasValue ? PricingConstants.RustMax(Input.Value * multiplier, baseRate) : null;
    }

    // Port of rates.rs: LongContextRates::marginal
    internal LongContext? Marginal()
    {
        if (Input.HasValue || Output.HasValue || CacheCreate.HasValue || CacheCreate1h.HasValue || CacheRead.HasValue)
        {
            return LongContext.EmptyMarginal() with { Rates = this };
        }
        return null;
    }
}

// Port of rates.rs: LongContext
internal readonly record struct LongContext
{
    public ulong Threshold { get; init; }
    public LongContextRates Rates { get; init; }
    public LongContextMode Mode { get; init; }

    // Port of rates.rs: LongContext::empty_marginal
    internal static LongContext EmptyMarginal() => new()
    {
        Threshold = PricingConstants.DefaultLongContextThresholdTokens,
        Mode = LongContextMode.Marginal,
        Rates = default,
    };
}

// Port of rates.rs: CacheDefaults (always used as &'static, so a class with reference identity)
internal sealed record CacheDefaults
{
    public double WriteX { get; init; }
    public double Write1hX { get; init; }
    public double ReadX { get; init; }
}

// Port of rates.rs: ScheduledRates
internal readonly record struct ScheduledRates
{
    public double Input { get; init; }
    public double Output { get; init; }
    public double CacheCreate { get; init; }
    public double CacheRead { get; init; }
    public LongContext? LongContext { get; init; }
}

// Rust RangeInclusive<u32>
internal readonly record struct WeekdayRange(uint Start, uint End)
{
    public bool Contains(uint value) => value >= Start && value <= End;
}

// Rust Range<i64>
internal readonly record struct HourRange(long Start, long End)
{
    public bool Contains(long value) => value >= Start && value < End;
}

// Port of rates.rs: PricingSchedule
internal sealed class PricingSchedule
{
    public long CutoffMs { get; init; }
    public WeekdayRange PeakWeekdays { get; init; }
    public HourRange[] PeakHours { get; init; } = [];
    public ScheduledRates Before { get; init; }
    public ScheduledRates OffPeak { get; init; }
    public ScheduledRates Peak { get; init; }
    public Successor? Successor { get; init; }
    public bool FollowsRow { get; init; }
    public bool FlatInFastMode { get; init; }
    public string Vendor { get; init; } = "";

    // Port of rates.rs: PricingSchedule::rates_at
    internal ScheduledRates RatesAt(long timestampMs)
    {
        if (Successor is { } successor && timestampMs >= successor.FromMs)
        {
            return successor.Schedule.RatesAt(timestampMs);
        }
        if (timestampMs < CutoffMs)
        {
            return Before;
        }
        // div_euclid / rem_euclid by MILLIS_PER_DAY (positive divisor)
        long days = timestampMs / PricingConstants.MillisPerDay;
        long rem = timestampMs % PricingConstants.MillisPerDay;
        if (rem < 0)
        {
            days--;
            rem += PricingConstants.MillisPerDay;
        }
        uint weekday = PricingConstants.WeekdayFromEpochDays(days);
        long hour = rem / PricingConstants.MillisPerHour;
        if (PeakWeekdays.Contains(weekday) && PeakHours.Any(window => window.Contains(hour)))
        {
            return Peak;
        }
        return OffPeak;
    }
}

// Port of rates.rs: Successor
internal sealed class Successor
{
    public long FromMs { get; init; }
    public PricingSchedule Schedule { get; init; } = null!;
}

// Port of ccusage-cli types.rs: PricingOverride
internal sealed record PricingOverride
{
    public double? InputCostPerToken { get; init; }
    public double? OutputCostPerToken { get; init; }
    public double? CacheCreationInputTokenCost { get; init; }
    public double? CacheCreationInputTokenCostAbove1hr { get; init; }
    public double? CacheReadInputTokenCost { get; init; }
    public double? InputCostPerTokenAbove200kTokens { get; init; }
    public double? OutputCostPerTokenAbove200kTokens { get; init; }
    public double? CacheCreationInputTokenCostAbove200kTokens { get; init; }
    public double? CacheReadInputTokenCostAbove200kTokens { get; init; }
    public ulong? MaxInputTokens { get; init; }
    public double? FastMultiplier { get; init; }
    public double? FlexMultiplier { get; init; }
}

// Port of rates.rs: OverrideFields
internal static class OverrideFields
{
    public const int Input = 1;
    public const int Output = 2;
    public const int CacheCreate = 4;
    public const int CacheRead = 8;
    public const int LongInput = 16;
    public const int LongOutput = 32;
    public const int LongCacheCreate = 64;
    public const int LongCacheRead = 128;
    public const int CacheCreate1h = 256;
    public const int Fast = 512;
    public const int Flex = 1024;
    public const int Rates = Input | Output | CacheCreate | CacheRead | CacheCreate1h;
    public const int LongRates = LongInput | LongOutput | LongCacheCreate | LongCacheRead;
}

// Port of rates.rs: Pricing
internal readonly record struct Pricing
{
    public bool Estimated { get; init; }
    public double Input { get; init; }
    public double Output { get; init; }
    public double? CacheCreate { get; init; }
    public double? CacheRead { get; init; }
    public double? CacheCreate1h { get; init; }
    public LongContext? LongContext { get; init; }
    public double FastMultiplier { get; init; }
    public double UltrafastMultiplier { get; init; }
    public double FlexMultiplier { get; init; }
    public CacheDefaults CacheDefaults { get; init; }
    public int ExplicitFields { get; init; }
    public bool FlatLongContextInFastMode { get; init; }

    // Port of rates.rs: Pricing::empty
    internal static Pricing Empty => new()
    {
        Estimated = false,
        Input = 0.0,
        Output = 0.0,
        CacheCreate = null,
        CacheRead = null,
        CacheCreate1h = null,
        LongContext = null,
        FastMultiplier = 1.0,
        UltrafastMultiplier = 1.0,
        FlexMultiplier = 1.0,
        CacheDefaults = PricingData.WritesSurcharged,
        ExplicitFields = 0,
        FlatLongContextInFastMode = false,
    };

    // Port of rates.rs: rates()
    internal static Pricing Rates(double input, double output, double cacheCreate, double cacheRead) =>
        Empty with { Input = input, Output = output, CacheCreate = cacheCreate, CacheRead = cacheRead };

    // Port of rates.rs: Pricing::long_context_split_threshold
    public ulong LongContextSplitThreshold() =>
        LongContext is { } context ? context.Threshold : PricingConstants.DefaultLongContextThresholdTokens;

    // Port of rates.rs: Pricing::cache_creation_rate
    public double CacheCreationRate() => CacheCreate ?? Input * CacheDefaults.WriteX;

    // Port of rates.rs: Pricing::one_hour_cache_creation_rate
    internal double OneHourCacheCreationRate() => CacheCreate1h ?? Input * CacheDefaults.Write1hX;

    // Port of rates.rs: Pricing::one_hour_cache_creation_rate_above_200k
    internal double? OneHourCacheCreationRateAbove200k()
    {
        if (LongContext is not { } context)
        {
            return null;
        }
        LongContextRates rates = context.Rates;
        return rates.CacheRate(rates.CacheCreate1h, CacheDefaults.Write1hX, OneHourCacheCreationRate());
    }

    // Port of rates.rs: Pricing::whole_request_rates
    public LongContextRates WholeRequestRates(LongContext context)
    {
        LongContextRates rates = context.Rates;
        if (context.Mode != LongContextMode.WholeRequest)
        {
            return rates;
        }
        CacheDefaults defaults = CacheDefaults;
        return rates with
        {
            CacheCreate = rates.CacheRate(rates.CacheCreate, defaults.WriteX, CacheCreationRate()),
            CacheCreate1h = rates.CacheRate(rates.CacheCreate1h, defaults.Write1hX, OneHourCacheCreationRate()),
            CacheRead = rates.CacheRate(rates.CacheRead, defaults.ReadX, CacheReadRateAt(Input)),
        };
    }

    // Port of rates.rs: Pricing::cache_read_rate_at
    public double CacheReadRateAt(double inputRate) => CacheRead ?? inputRate * CacheDefaults.ReadX;

    // Port of rates.rs: Pricing::at
    internal Pricing At(PricingSchedule schedule, long timestampMs)
    {
        // `explicit` in the Rust is a copy of self taken before any field is rewritten.
        Pricing original = this;
        bool hasExplicit = original.ExplicitFields != 0;
        bool Overridden(int bit) => hasExplicit && (original.ExplicitFields & bit) != 0;

        ScheduledRates rates = schedule.RatesAt(timestampMs);
        LongContext? scheduledTier = rates.LongContext;
        if (scheduledTier.HasValue && hasExplicit && (original.ExplicitFields & OverrideFields.Rates) != 0)
        {
            scheduledTier = null;
        }
        LongContext longContext = scheduledTier ?? original.LongContext ?? CodexUsage.Pricing.LongContext.EmptyMarginal();

        double input = Overridden(OverrideFields.Input) ? original.Input : rates.Input;
        double output = Overridden(OverrideFields.Output) ? original.Output : rates.Output;
        double? cacheCreate = Overridden(OverrideFields.CacheCreate) ? original.CacheCreate : rates.CacheCreate;
        double? cacheRead = Overridden(OverrideFields.CacheRead) ? original.CacheRead : rates.CacheRead;

        // NOTE(2026-11-20, #2373): `scheduled!` already resolved each base field to its override or schedule rate.
        // The fields above the split therefore inherit the resolved field unless a long rate is explicit.
        LongContextRates longRates = longContext.Rates;
        longRates = longRates with
        {
            Input = Overridden(OverrideFields.LongInput)
                ? original.LongContext?.Rates.Input
                : (scheduledTier.HasValue ? scheduledTier.Value.Rates.Input : input),
            Output = Overridden(OverrideFields.LongOutput)
                ? original.LongContext?.Rates.Output
                : (scheduledTier.HasValue ? scheduledTier.Value.Rates.Output : output),
            CacheCreate = Overridden(OverrideFields.LongCacheCreate)
                ? original.LongContext?.Rates.CacheCreate
                : (scheduledTier.HasValue ? scheduledTier.Value.Rates.CacheCreate : cacheCreate),
            CacheRead = Overridden(OverrideFields.LongCacheRead)
                ? original.LongContext?.Rates.CacheRead
                : (scheduledTier.HasValue ? scheduledTier.Value.Rates.CacheRead : cacheRead),
        };

        // scheduled!(cache_create_1h / fast / flex): both match arms yield the original field.
        double? cacheCreate1h = original.CacheCreate1h;
        double fast = original.FastMultiplier;
        double flex = original.FlexMultiplier;

        if (!scheduledTier.HasValue && Overridden(OverrideFields.Rates | OverrideFields.LongRates))
        {
            longRates = longRates with { CacheCreate1h = cacheCreate1h ?? input * original.CacheDefaults.Write1hX };
        }
        longContext = longContext with { Rates = longRates };

        return original with
        {
            Input = input,
            Output = output,
            CacheCreate = cacheCreate,
            CacheRead = cacheRead,
            CacheCreate1h = cacheCreate1h,
            FastMultiplier = fast,
            FlexMultiplier = flex,
            LongContext = longContext,
            FlatLongContextInFastMode = scheduledTier.HasValue && schedule.FlatInFastMode,
        };
    }

    // Port of rates.rs: Pricing::at_speed
    internal Pricing AtSpeed(bool fast)
    {
        if (fast && FlatLongContextInFastMode)
        {
            return this with { LongContext = ExplicitLongContext() };
        }
        return this;
    }

    // Port of rates.rs: Pricing::explicit_long_context
    private LongContext? ExplicitLongContext()
    {
        int explicitFields = ExplicitFields;
        double? Kept(int bit, double? rate) => (explicitFields & bit) != 0 ? rate : null;
        double oneHour = OneHourCacheCreationRate();
        if (LongContext is not { } context)
        {
            return null;
        }
        LongContext? marginal = new LongContextRates
        {
            Input = Kept(OverrideFields.LongInput, context.Rates.Input),
            Output = Kept(OverrideFields.LongOutput, context.Rates.Output),
            CacheCreate = Kept(OverrideFields.LongCacheCreate, context.Rates.CacheCreate),
            CacheCreate1h = null,
            CacheRead = Kept(OverrideFields.LongCacheRead, context.Rates.CacheRead),
        }.Marginal();
        if (marginal is not { } m)
        {
            return null;
        }
        return context with { Rates = m.Rates with { CacheCreate1h = oneHour } };
    }

    // Port of rates.rs: Pricing::explicit_long_rate_fields
    internal int ExplicitLongRateFields() => ExplicitFields & OverrideFields.LongRates;

    // Port of rates.rs: Pricing::replace_tier_with_explicit_rates
    internal Pricing ReplaceTierWithExplicitRates()
    {
        if ((ExplicitFields & OverrideFields.Rates) == 0)
        {
            return this;
        }
        return this with { LongContext = ExplicitLongContext() };
    }

    // Port of rates.rs: Pricing::apply_override (returns the updated copy instead of mutating)
    internal Pricing ApplyOverride(PricingOverride value)
    {
        int explicitFields = 0;
        double input = Input;
        double output = Output;
        double? cacheCreate = CacheCreate;
        double? cacheRead = CacheRead;
        double? cacheCreate1h = CacheCreate1h;
        double fast = FastMultiplier;
        double flex = FlexMultiplier;
        LongContext? longContextField = LongContext;

        if (value.InputCostPerToken is { } v1) { input = v1; explicitFields |= OverrideFields.Input; }
        if (value.OutputCostPerToken is { } v2) { output = v2; explicitFields |= OverrideFields.Output; }
        if (value.CacheCreationInputTokenCost is { } v3) { cacheCreate = v3; explicitFields |= OverrideFields.CacheCreate; }
        if (value.CacheReadInputTokenCost is { } v4) { cacheRead = v4; explicitFields |= OverrideFields.CacheRead; }

        LongContext context = LongContext ?? CodexUsage.Pricing.LongContext.EmptyMarginal();
        LongContextRates cr = context.Rates;
        bool changed = false;
        if (value.InputCostPerTokenAbove200kTokens is { } l1) { cr = cr with { Input = l1 }; explicitFields |= OverrideFields.LongInput; changed = true; }
        if (value.OutputCostPerTokenAbove200kTokens is { } l2) { cr = cr with { Output = l2 }; explicitFields |= OverrideFields.LongOutput; changed = true; }
        if (value.CacheCreationInputTokenCostAbove200kTokens is { } l3) { cr = cr with { CacheCreate = l3 }; explicitFields |= OverrideFields.LongCacheCreate; changed = true; }
        if (value.CacheReadInputTokenCostAbove200kTokens is { } l4) { cr = cr with { CacheRead = l4 }; explicitFields |= OverrideFields.LongCacheRead; changed = true; }
        if (changed)
        {
            longContextField = context with { Rates = cr };
        }
        if (value.CacheCreationInputTokenCostAbove1hr is { } h) { cacheCreate1h = h; explicitFields |= OverrideFields.CacheCreate1h; }
        if (value.FastMultiplier is { } f) { fast = f; explicitFields |= OverrideFields.Fast; }
        if (value.FlexMultiplier is { } x) { flex = x; explicitFields |= OverrideFields.Flex; }

        return this with
        {
            Input = input,
            Output = output,
            CacheCreate = cacheCreate,
            CacheRead = cacheRead,
            CacheCreate1h = cacheCreate1h,
            FastMultiplier = fast,
            FlexMultiplier = flex,
            LongContext = longContextField,
            ExplicitFields = explicitFields,
        };
    }
}
