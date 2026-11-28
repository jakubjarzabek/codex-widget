using System.Globalization;
using System.Text;
using System.Text.Json;

namespace CodexUsage.Config;

internal enum CfgKind
{
    Null,
    Bool,
    UInt,
    Int,
    Float,
    String,
    Array,
    Object,
}

/// <summary>
/// Model of <c>serde_json::Value</c> as used by ccusage-config. ccusage builds serde_json without
/// <c>preserve_order</c>, so objects are key-sorted maps and a duplicate key keeps the LAST value.
/// Numbers keep serde's three representations (u64, i64, f64).
/// </summary>
internal sealed class CfgValue
{
    public CfgKind Kind { get; private init; }
    public bool BoolValue { get; private init; }
    public ulong UIntValue { get; private init; }
    public long IntValue { get; private init; }
    public double FloatValue { get; private init; }
    public string StringValue { get; private init; } = "";
    public List<CfgValue> Items { get; private init; } = [];
    public SortedDictionary<string, CfgValue> Fields { get; private init; } = new(StringComparer.Ordinal);

    public static readonly CfgValue Null = new() { Kind = CfgKind.Null };

    public bool IsNull => Kind == CfgKind.Null;
    public bool IsObject => Kind == CfgKind.Object;

    public static CfgValue OfBool(bool value) => new() { Kind = CfgKind.Bool, BoolValue = value };
    public static CfgValue OfUInt(ulong value) => new() { Kind = CfgKind.UInt, UIntValue = value };
    public static CfgValue OfInt(long value) => new() { Kind = CfgKind.Int, IntValue = value };
    public static CfgValue OfFloat(double value) => new() { Kind = CfgKind.Float, FloatValue = value };
    public static CfgValue OfString(string value) => new() { Kind = CfgKind.String, StringValue = value };
    public static CfgValue NewArray(IEnumerable<CfgValue> items) => new() { Kind = CfgKind.Array, Items = [.. items] };
    public static CfgValue NewObject() => new() { Kind = CfgKind.Object };

    /// <summary>Deep copy (serde_json <c>Value::clone</c>).</summary>
    public CfgValue Clone()
    {
        switch (Kind)
        {
            case CfgKind.Array:
                return NewArray(Items.Select(item => item.Clone()));
            case CfgKind.Object:
                var copy = NewObject();
                foreach (var (key, value) in Fields)
                {
                    copy.Fields[key] = value.Clone();
                }
                return copy;
            default:
                return this;
        }
    }

    /// <summary>serde <c>Unexpected</c> as printed in "invalid type: {unexpected}, expected ...".</summary>
    public string Describe() => Kind switch
    {
        CfgKind.Null => "null",
        CfgKind.Bool => "boolean `" + (BoolValue ? "true" : "false") + "`",
        CfgKind.UInt => "integer `" + UIntValue.ToString(CultureInfo.InvariantCulture) + "`",
        CfgKind.Int => "integer `" + IntValue.ToString(CultureInfo.InvariantCulture) + "`",
        CfgKind.Float => "floating point `" + FloatValue.ToString("R", CultureInfo.InvariantCulture) + "`",
        CfgKind.String => "string \"" + StringValue + "\"",
        CfgKind.Array => "sequence",
        _ => "map",
    };

    /// <summary>Port of <c>serde_json::from_str::&lt;Value&gt;</c>. Returns null and an error text on failure.</summary>
    public static CfgValue? TryParse(string text, out string? error)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 128 });
            var value = Convert(document.RootElement, out error);
            return error is null ? value : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            error = exception.Message;
            return null;
        }
    }

    private static CfgValue? Convert(JsonElement element, out string? error)
    {
        error = null;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return Null;
            case JsonValueKind.True:
                return OfBool(true);
            case JsonValueKind.False:
                return OfBool(false);
            case JsonValueKind.String:
                return OfString(element.GetString()!);
            case JsonValueKind.Number:
                return ConvertNumber(element.GetRawText(), out error);
            case JsonValueKind.Array:
                var items = new List<CfgValue>();
                foreach (var child in element.EnumerateArray())
                {
                    var item = Convert(child, out error);
                    if (error is not null)
                    {
                        return null;
                    }
                    items.Add(item!);
                }
                return NewArray(items);
            default:
                var obj = NewObject();
                foreach (var property in element.EnumerateObject())
                {
                    var child = Convert(property.Value, out error);
                    if (error is not null)
                    {
                        return null;
                    }
                    obj.Fields[property.Name] = child!; // duplicate keys: last one wins
                }
                return obj;
        }
    }

    // serde_json: integer literals become u64 / i64 when they fit, everything else f64 ("-0" is f64 -0.0).
    private static CfgValue? ConvertNumber(string raw, out string? error)
    {
        error = null;
        bool integer = raw.AsSpan().IndexOfAny('.', 'e', 'E') < 0;
        if (integer && raw != "-0")
        {
            if (raw[0] != '-' && ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out ulong u))
            {
                return OfUInt(u);
            }
            if (raw[0] == '-' && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long i))
            {
                return OfInt(i);
            }
        }
        double d = double.Parse(raw, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (!double.IsFinite(d))
        {
            error = "number out of range";
            return null;
        }
        return OfFloat(d);
    }

    /// <summary>Strict UTF-8 decoding that keeps a BOM (like <c>fs::read_to_string</c>); null on invalid UTF-8.</summary>
    public static string? DecodeUtf8(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
}
