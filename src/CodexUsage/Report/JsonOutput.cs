using System.Globalization;
using System.Text;

namespace CodexUsage.Report;

// Minimal model of serde_json::Value. ccusage builds serde_json WITHOUT `preserve_order`
// (rust/Cargo.toml: `serde_json = "1.0.154"`, no features), so Value::Object is a BTreeMap and
// object keys are always printed sorted (byte order == ordinal order for UTF-16 ASCII keys).
internal abstract class JsonValue
{
    public static JsonValue Null => JsonNull.Instance;
    public static JsonValue Of(string value) => new JsonString(value);
    public static JsonValue Of(bool value) => new JsonBool(value);
    public static JsonValue Of(ulong value) => new JsonUInt(value);
    public static JsonValue Of(long value) => new JsonInt(value);
    public static JsonValue OfFloat(double value) => new JsonDouble(value);

    // serde_json Index<&str>: a missing key (or non-object) yields Null.
    public virtual JsonValue this[string key]
    {
        get => Null;
        set => throw new InvalidOperationException("not an object");
    }

    public virtual JsonValue this[int index] => Null;

    // Port of serde_json::Value::as_f64
    public virtual double? AsF64() => null;
    public virtual ulong? AsU64() => null;
    public virtual string? AsStr() => null;
}

internal sealed class JsonNull : JsonValue
{
    public static readonly JsonNull Instance = new();
}

internal sealed class JsonBool(bool value) : JsonValue
{
    public bool Value { get; } = value;
}

internal sealed class JsonString(string value) : JsonValue
{
    public string Value { get; } = value;
    public override string? AsStr() => Value;
}

internal sealed class JsonUInt(ulong value) : JsonValue
{
    public ulong Value { get; } = value;
    public override double? AsF64() => (double)Value;
    public override ulong? AsU64() => Value;
}

internal sealed class JsonInt(long value) : JsonValue
{
    public long Value { get; } = value;
    public override double? AsF64() => (double)Value;
    public override ulong? AsU64() => Value >= 0 ? (ulong)Value : null;
}

internal sealed class JsonDouble(double value) : JsonValue
{
    public double Value { get; } = value;
    public override double? AsF64() => Value;
}

internal sealed class JsonArray : JsonValue
{
    public List<JsonValue> Items { get; } = [];
    public JsonArray() { }
    public JsonArray(IEnumerable<JsonValue> items) => Items.AddRange(items);
    public override JsonValue this[int index] => index >= 0 && index < Items.Count ? Items[index] : Null;
}

internal sealed class JsonObject : JsonValue
{
    public SortedDictionary<string, JsonValue> Map { get; } = new(StringComparer.Ordinal);

    public override JsonValue this[string key]
    {
        get => Map.TryGetValue(key, out JsonValue? value) ? value : Null;
        set => Map[key] = value;
    }

    public bool ContainsKey(string key) => Map.ContainsKey(key);
    public bool Remove(string key) => Map.Remove(key);
}

internal static class JsonOutput
{
    // Port of output/json.rs: json_float
    public static JsonValue JsonFloat(double value)
    {
        if (double.IsFinite(value)
            && value - Math.Truncate(value) == 0.0
            && value >= -9223372036854775808.0
            && value <= 9223372036854775808.0)
        {
            // Rust `value as i64` saturates; 2^63 is the only in-range value that overflows.
            return JsonValue.Of(value >= 9223372036854775808.0 ? long.MaxValue : (long)value);
        }
        return JsonValue.OfFloat(value);
    }

    // Port of output/json.rs: attach_estimated_models
    public static void AttachEstimatedModels(JsonValue totals, List<string> models)
    {
        if (models.Count != 0)
        {
            totals["estimatedModels"] = StringArray(models);
        }
    }

    // Port of output/json.rs: attach_unpriced_models
    public static void AttachUnpricedModels(JsonValue totals, List<string> models)
    {
        if (models.Count != 0)
        {
            totals["unpricedModels"] = StringArray(models);
        }
    }

    private static JsonArray StringArray(IEnumerable<string> models) =>
        new(models.Select(m => (JsonValue)JsonValue.Of(m)));

    // Port of cost.rs: sum_costs. Plain left-to-right naive fold starting at +0.0
    // (no sorting, no compensated summation).
    public static double SumCosts(IEnumerable<double> costs)
    {
        double total = 0.0;
        foreach (double cost in costs)
        {
            total = total + cost;
        }
        return total;
    }

    // Port of output/json.rs: write_json_or_jq (jq = None path):
    // serde_json::to_writer_pretty followed by "\n".
    public static string ToPrettyOutput(JsonValue value) => ToPrettyString(value) + "\n";

    // Port of serde_json::to_string_pretty (PrettyFormatter, 2-space indent)
    public static string ToPrettyString(JsonValue value)
    {
        var sb = new StringBuilder();
        Write(sb, value, 0);
        return sb.ToString();
    }

    private static void Indent(StringBuilder sb, int depth) => sb.Append(' ', depth * 2);

    private static void Write(StringBuilder sb, JsonValue value, int depth)
    {
        switch (value)
        {
            case JsonNull:
                sb.Append("null");
                break;
            case JsonBool b:
                sb.Append(b.Value ? "true" : "false");
                break;
            case JsonString s:
                WriteString(sb, s.Value);
                break;
            case JsonUInt u:
                sb.Append(u.Value.ToString(CultureInfo.InvariantCulture));
                break;
            case JsonInt i:
                sb.Append(i.Value.ToString(CultureInfo.InvariantCulture));
                break;
            case JsonDouble f:
                sb.Append(FormatF64(f.Value));
                break;
            case JsonArray a:
                if (a.Items.Count == 0)
                {
                    sb.Append("[]");
                    break;
                }
                sb.Append('[');
                for (int idx = 0; idx < a.Items.Count; idx++)
                {
                    sb.Append(idx == 0 ? "\n" : ",\n");
                    Indent(sb, depth + 1);
                    Write(sb, a.Items[idx], depth + 1);
                }
                sb.Append('\n');
                Indent(sb, depth);
                sb.Append(']');
                break;
            case JsonObject o:
                if (o.Map.Count == 0)
                {
                    sb.Append("{}");
                    break;
                }
                sb.Append('{');
                bool first = true;
                foreach (var (key, child) in o.Map)
                {
                    sb.Append(first ? "\n" : ",\n");
                    first = false;
                    Indent(sb, depth + 1);
                    WriteString(sb, key);
                    sb.Append(": ");
                    Write(sb, child, depth + 1);
                }
                sb.Append('\n');
                Indent(sb, depth);
                sb.Append('}');
                break;
            default:
                throw new InvalidOperationException("unknown JSON value");
        }
    }

    // Port of serde_json::ser format_escaped_str: escapes `"`, `\`, control chars (< 0x20);
    // short forms for \b \f \n \r \t, others as lowercase \u00xx. Non-ASCII is written raw.
    private static void WriteString(StringBuilder sb, string value)
    {
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u00");
                        sb.Append("0123456789abcdef"[c >> 4]);
                        sb.Append("0123456789abcdef"[c & 0xF]);
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
    }

    // Port of ryu::pretty::format64 (as used by serde_json for f64; non-finite serialises as null).
    // Digits come from .NET's shortest round-trip formatting; only the notation is ryu's.
    public static string FormatF64(double value)
    {
        if (!double.IsFinite(value))
        {
            return "null";
        }
        bool negative = double.IsNegative(value);
        if (value == 0.0)
        {
            return negative ? "-0.0" : "0.0";
        }

        // "R" yields e.g. "1.2345678901234568E+17", "1E-07", "123.456", "0.001".
        string r = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        int exp = 0;
        int ePos = r.IndexOf('E');
        if (ePos >= 0)
        {
            exp = int.Parse(r.AsSpan(ePos + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            r = r[..ePos];
        }
        int dot = r.IndexOf('.');
        string digits;
        if (dot >= 0)
        {
            exp -= r.Length - dot - 1;
            digits = r.Remove(dot, 1);
        }
        else
        {
            digits = r;
        }
        // Normalise: no leading zeros, no trailing zeros (ryu output is the shortest digit string).
        digits = digits.TrimStart('0');
        int trimmed = digits.Length;
        digits = digits.TrimEnd('0');
        exp += trimmed - digits.Length;

        int length = digits.Length;
        int k = exp;
        int kk = length + k; // decimal point position
        var sb = new StringBuilder();
        if (negative)
        {
            sb.Append('-');
        }
        if (0 <= k && kk <= 16)
        {
            // 1234e7 -> 12340000000.0
            sb.Append(digits).Append('0', k).Append(".0");
        }
        else if (0 < kk && kk <= 16)
        {
            // 1234e-2 -> 12.34
            sb.Append(digits, 0, kk).Append('.').Append(digits, kk, length - kk);
        }
        else if (-5 < kk && kk <= 0)
        {
            // 1234e-6 -> 0.001234
            sb.Append("0.").Append('0', -kk).Append(digits);
        }
        else if (length == 1)
        {
            // 1e30
            sb.Append(digits).Append('e').Append((kk - 1).ToString(CultureInfo.InvariantCulture));
        }
        else
        {
            // 1234e30 -> 1.234e33
            sb.Append(digits[0]).Append('.').Append(digits, 1, length - 1)
                .Append('e').Append((kk - 1).ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
