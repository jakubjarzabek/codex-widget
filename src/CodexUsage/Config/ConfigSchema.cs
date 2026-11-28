using System.Globalization;
using System.Text;
using CodexUsage.Common;

namespace CodexUsage.Config;

/// <summary>The value type of one config option field (the Rust field type of <c>config_schema.rs</c>).</summary>
internal enum FieldType
{
    Bool,
    USize,
    U64,
    U8,
    F64,
    Str,
    DateBound,
    CostMode,
    SortOrder,
    WeekDay,
    CodexSpeed,
    VisualBurnRate,
    CostSource,
    TokenLimit,
    SessionLength,
    StringMap,
    PricingOverrides,
    PricingOverride,
}

internal readonly record struct FieldSpec(string Name, FieldType Type);

/// <summary>
/// Port of config_schema.rs: the option structs. <c>serde::Deserialize</c> is replaced by table-driven validation
/// ("first failing key in sorted order" like serde's map visitor over a <c>BTreeMap</c> based <c>Value</c>);
/// unknown fields are ignored, <c>null</c> is <c>None</c>.
/// </summary>
internal static class ConfigSchema
{
    public const string DateBoundFormats = "YYYY-MM-DD or YYYYMMDD"; // types.rs: DATE_BOUND_FORMATS

    // Port of config_schema.rs: SharedOptions
    public static readonly FieldSpec[] SharedOptions =
    [
        new("since", FieldType.DateBound),
        new("until", FieldType.DateBound),
        new("json", FieldType.Bool),
        new("mode", FieldType.CostMode),
        new("debug", FieldType.Bool),
        new("debugSamples", FieldType.USize),
        new("order", FieldType.SortOrder),
        new("breakdown", FieldType.Bool),
        new("offline", FieldType.Bool),
        new("noOffline", FieldType.Bool),
        new("color", FieldType.Bool),
        new("noColor", FieldType.Bool),
        new("timezone", FieldType.Str),
        new("jq", FieldType.Str),
        new("compact", FieldType.Bool),
        new("singleThread", FieldType.Bool),
        new("noCost", FieldType.Bool),
        new("pricingOverrides", FieldType.PricingOverrides),
    ];

    // Port of config_schema.rs: DailySpecificOptions
    public static readonly FieldSpec[] DailySpecificOptions =
    [
        new("instances", FieldType.Bool),
        new("projectAliases", FieldType.Str),
    ];

    // Port of config_schema.rs: WeeklySpecificOptions
    public static readonly FieldSpec[] WeeklySpecificOptions = [new("startOfWeek", FieldType.WeekDay)];

    // Port of config_schema.rs: BlocksSpecificOptions
    public static readonly FieldSpec[] BlocksSpecificOptions =
    [
        new("active", FieldType.Bool),
        new("recent", FieldType.Bool),
        new("tokenLimit", FieldType.TokenLimit),
        new("sessionLength", FieldType.SessionLength),
    ];

    // Port of config_schema.rs: StatuslineSpecificOptions
    public static readonly FieldSpec[] StatuslineSpecificOptions =
    [
        new("offline", FieldType.Bool),
        new("noOffline", FieldType.Bool),
        new("visualBurnRate", FieldType.VisualBurnRate),
        new("costSource", FieldType.CostSource),
        new("cache", FieldType.Bool),
        new("noCache", FieldType.Bool),
        new("refreshInterval", FieldType.U64),
        new("contextLowThreshold", FieldType.U8),
        new("contextMediumThreshold", FieldType.U8),
        new("timezone", FieldType.Str),
        new("debug", FieldType.Bool),
        new("modelLabelAliases", FieldType.StringMap),
        new("pricingOverrides", FieldType.PricingOverrides),
    ];

    // Port of config_schema.rs: ClaudeOptions (no rename_all)
    public static readonly FieldSpec[] ClaudeOptions = [new("project", FieldType.Str)];

    // Port of config_schema.rs: CodexOptions
    public static readonly FieldSpec[] CodexOptions = [new("speed", FieldType.CodexSpeed)];

    // Port of config_schema.rs: PiOptions
    public static readonly FieldSpec[] PiOptions = [new("piPath", FieldType.Str), new("piAgentDir", FieldType.Str)];

    // Port of config_schema.rs: OpenClawOptions
    public static readonly FieldSpec[] OpenClawOptions = [new("openClawPath", FieldType.Str)];

    // Port of config_schema.rs: ConfigPricingOverride
    public static readonly FieldSpec[] ConfigPricingOverride =
    [
        new("inputCostPerToken", FieldType.F64),
        new("outputCostPerToken", FieldType.F64),
        new("cacheCreationInputTokenCost", FieldType.F64),
        new("cacheCreationInputTokenCostAbove1hr", FieldType.F64),
        new("cacheReadInputTokenCost", FieldType.F64),
        new("inputCostPerTokenAbove200kTokens", FieldType.F64),
        new("outputCostPerTokenAbove200kTokens", FieldType.F64),
        new("cacheCreationInputTokenCostAbove200kTokens", FieldType.F64),
        new("cacheReadInputTokenCostAbove200kTokens", FieldType.F64),
        new("maxInputTokens", FieldType.U64),
        new("fastMultiplier", FieldType.F64),
        new("flexMultiplier", FieldType.F64),
    ];

    // Port of config_schema.rs: PiStoreConfig (derive(Deserialize); `name` and `path` are required)
    public static readonly string[] PiStoreFields = ["name", "path"];

    public static readonly string[] CostModeNames = ["auto", "calculate", "display"];
    public static readonly string[] SortOrderNames = ["desc", "asc"];
    public static readonly string[] WeekDayNames =
        ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    public static readonly string[] CodexSpeedNames = ["auto", "standard", "fast", "flex"];
    public static readonly string[] VisualBurnRateNames = ["off", "emoji", "text", "emoji-text"];
    public static readonly string[] CostSourceNames = ["auto", "ccusage", "cc", "both"];

    /// <summary>The camelCase names of every field a layer may carry (<c>warn_unknown_layer_fields</c>).</summary>
    public static readonly HashSet<string> LayerFieldNames = new(
        new[]
        {
            SharedOptions, DailySpecificOptions, WeeklySpecificOptions, BlocksSpecificOptions,
            StatuslineSpecificOptions, ClaudeOptions, CodexOptions, PiOptions, OpenClawOptions,
        }.SelectMany(spec => spec.Select(field => field.Name)).Append("all"),
        StringComparer.Ordinal);

    /// <summary>
    /// Validates an option struct. Returns null when serde would accept it, otherwise the serde-style message of the
    /// first failing key (keys visited in sorted order).
    /// </summary>
    public static string? CheckStruct(FieldSpec[] spec, CfgValue value, string structName = "struct")
    {
        if (!value.IsObject)
        {
            return InvalidType(value, "struct " + structName);
        }
        foreach (var (key, child) in value.Fields)
        {
            foreach (var field in spec)
            {
                if (field.Name == key)
                {
                    if (CheckValue(field.Type, child) is { } error)
                    {
                        return error;
                    }
                    break;
                }
            }
        }
        return null;
    }

    /// <summary>Validation of a <c>Vec&lt;PiStoreConfig&gt;</c> (strict mode only).</summary>
    public static string? CheckPiStores(CfgValue value)
    {
        if (value.Kind != CfgKind.Array)
        {
            return InvalidType(value, "a sequence");
        }
        foreach (var item in value.Items)
        {
            if (!item.IsObject)
            {
                return InvalidType(item, "struct PiStoreConfig");
            }
            foreach (var (key, child) in item.Fields)
            {
                if ((key == "name" || key == "path") && child.Kind != CfgKind.String)
                {
                    return InvalidType(child, "a string");
                }
            }
            foreach (var required in PiStoreFields)
            {
                if (!item.Fields.ContainsKey(required))
                {
                    return "missing field `" + required + "`";
                }
            }
        }
        return null;
    }

    /// <summary>Validates one field value (<c>Option&lt;T&gt;</c>: null is fine). Null result = valid.</summary>
    public static string? CheckValue(FieldType type, CfgValue value)
    {
        if (value.IsNull)
        {
            return null;
        }
        switch (type)
        {
            case FieldType.Bool:
                return value.Kind == CfgKind.Bool ? null : InvalidType(value, "a boolean");
            case FieldType.USize:
                return CheckUnsigned(value, "usize", ulong.MaxValue);
            case FieldType.U64:
                return CheckUnsigned(value, "u64", ulong.MaxValue);
            case FieldType.U8:
                return CheckUnsigned(value, "u8", byte.MaxValue);
            case FieldType.F64:
                return value.Kind is CfgKind.UInt or CfgKind.Int or CfgKind.Float ? null : InvalidType(value, "f64");
            case FieldType.Str:
                return value.Kind == CfgKind.String ? null : InvalidType(value, "a string");
            case FieldType.DateBound:
                if (value.Kind != CfgKind.String)
                {
                    return InvalidType(value, "a string");
                }
                return ParseDateBound(value.StringValue) is null
                    ? "not a valid date. Expected " + DateBoundFormats
                    : null;
            case FieldType.CostMode:
                return CheckEnum(value, CostModeNames);
            case FieldType.SortOrder:
                return CheckEnum(value, SortOrderNames);
            case FieldType.WeekDay:
                return CheckEnum(value, WeekDayNames);
            case FieldType.CodexSpeed:
                return CheckEnum(value, CodexSpeedNames);
            case FieldType.VisualBurnRate:
                return CheckEnum(value, VisualBurnRateNames);
            case FieldType.CostSource:
                return CheckEnum(value, CostSourceNames);
            case FieldType.TokenLimit:
                // ConfigTokenLimit is untagged: Text(String) | Number(u64), then TokenLimit::from_str.
                if (value.Kind == CfgKind.String)
                {
                    return ParseTokenLimit(value.StringValue);
                }
                if (value.Kind == CfgKind.UInt)
                {
                    return ParseTokenLimit(value.UIntValue.ToString(CultureInfo.InvariantCulture));
                }
                return "data did not match any variant of untagged enum ConfigTokenLimit";
            case FieldType.SessionLength:
                if (value.Kind is not (CfgKind.UInt or CfgKind.Int or CfgKind.Float))
                {
                    return InvalidType(value, "f64");
                }
                return SessionLengthFromHours(AsF64(value));
            case FieldType.StringMap:
                if (!value.IsObject)
                {
                    return InvalidType(value, "a map");
                }
                foreach (var child in value.Fields.Values)
                {
                    if (child.Kind != CfgKind.String)
                    {
                        return InvalidType(child, "a string");
                    }
                }
                return null;
            case FieldType.PricingOverrides:
                if (!value.IsObject)
                {
                    return InvalidType(value, "a map");
                }
                foreach (var child in value.Fields.Values)
                {
                    // A ConfigPricingOverride is not an Option: a null model entry is a type error.
                    string? error = child.IsNull
                        ? InvalidType(child, "struct ConfigPricingOverride")
                        : CheckValue(FieldType.PricingOverride, child);
                    if (error is not null)
                    {
                        return error;
                    }
                }
                return null;
            default:
                // A ConfigPricingOverride (null here is not Option: a null model entry is a type error).
                return CheckStruct(ConfigPricingOverride, value, "ConfigPricingOverride");
        }
    }

    public static double AsF64(CfgValue value) => value.Kind switch
    {
        CfgKind.UInt => value.UIntValue,
        CfgKind.Int => value.IntValue,
        _ => value.FloatValue,
    };

    private static string? CheckUnsigned(CfgValue value, string name, ulong max)
    {
        switch (value.Kind)
        {
            case CfgKind.UInt:
                return value.UIntValue <= max
                    ? null
                    : "invalid value: integer `" + value.UIntValue.ToString(CultureInfo.InvariantCulture) + "`, expected " + name;
            case CfgKind.Int:
                return "invalid value: integer `" + value.IntValue.ToString(CultureInfo.InvariantCulture) + "`, expected " + name;
            default:
                return InvalidType(value, name);
        }
    }

    private static string? CheckEnum(CfgValue value, string[] variants)
    {
        if (value.Kind != CfgKind.String)
        {
            return InvalidType(value, "string or map");
        }
        if (Array.IndexOf(variants, value.StringValue) >= 0)
        {
            return null;
        }
        var quoted = variants.Select(variant => "`" + variant + "`").ToArray();
        string expected = quoted.Length switch
        {
            1 => quoted[0],
            2 => quoted[0] + " or " + quoted[1],
            _ => "one of " + string.Join(", ", quoted),
        };
        return "unknown variant `" + value.StringValue + "`, expected " + expected;
    }

    internal static string InvalidType(CfgValue value, string expected) =>
        "invalid type: " + value.Describe() + ", expected " + expected;

    // Port of limits.rs: TokenLimit::from_str ("max" or a NonZeroU64).
    private static string? ParseTokenLimit(string text)
    {
        const string error = "Expected max or a positive whole number";
        if (text == "max")
        {
            return null;
        }
        string digits = text.StartsWith('+') ? text[1..] : text;
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit))
        {
            return error;
        }
        return ulong.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsed) && parsed != 0
            ? null
            : error;
    }

    // Port of limits.rs: SessionLength::from_hours (validity only).
    private static string? SessionLengthFromHours(double hours)
    {
        const string error = "Session length must be a positive, representable number of hours";
        if (!double.IsFinite(hours) || hours <= 0.0)
        {
            return error;
        }
        double seconds = hours * 3600.0;
        if (seconds >= 18446744073709551616.0)
        {
            return error;
        }
        double millis = Math.Floor(seconds * 1000.0);
        return millis >= 1.0 && millis <= 9223372036854775807.0 ? null : error;
    }

    /// <summary>Port of date.rs: DateBound::parse (<c>YYYY-MM-DD</c> or <c>YYYYMMDD</c>, a real calendar date).</summary>
    public static IsoDate? ParseDateBound(string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        uint? year, month, day;
        if (bytes.Length == 10 && bytes[4] == (byte)'-' && bytes[7] == (byte)'-')
        {
            year = DateUtils.ParseDigits(bytes.AsSpan(0, 4));
            month = DateUtils.ParseDigits(bytes.AsSpan(5, 2));
            day = DateUtils.ParseDigits(bytes.AsSpan(8, 2));
        }
        else if (bytes.Length == 8)
        {
            year = DateUtils.ParseDigits(bytes.AsSpan(0, 4));
            month = DateUtils.ParseDigits(bytes.AsSpan(4, 2));
            day = DateUtils.ParseDigits(bytes.AsSpan(6, 2));
        }
        else
        {
            return null;
        }
        if (year is not { } y || month is not { } m || day is not { } d || y > int.MaxValue)
        {
            return null;
        }
        return IsoDate.FromYmd((int)y, m, d);
    }

    /// <summary>Port of date.rs: <c>impl Display for DateBound</c> ("{year:04}{month:02}{day:02}").</summary>
    public static string FormatDateBound(IsoDate date) =>
        DateUtils.Pad(date.Year, 4) + DateUtils.Pad(date.Month, 2) + DateUtils.Pad(date.Day, 2);

    /// <summary>Port of the derived <c>Ord</c> of <c>IsoDate</c> / <c>DateBound</c> (year, month, day).</summary>
    public static int CompareDates(IsoDate a, IsoDate b)
    {
        int c = a.Year.CompareTo(b.Year);
        if (c != 0)
        {
            return c;
        }
        c = a.Month.CompareTo(b.Month);
        return c != 0 ? c : a.Day.CompareTo(b.Day);
    }
}
