using System.Globalization;
using System.Text.Json;

namespace CodexUsage.Pricing;

// Thrown where serde_json would return an error while deserialising a value.
internal sealed class SerdeException(string message) : Exception(message);

// Emulates how serde_json (default features, no `float_roundtrip`) turns number tokens into f64/u64.
// NOTE(2026-11-20, #2399): serde_json's default float parser misrounds some rates by one ULP; the Rust build
// encodes the embedded table with that parser, so a correctly rounding double.Parse would differ for some rates.
// Port of serde_json de.rs: parse_integer / parse_long_integer / parse_decimal / parse_exponent / f64_from_parts.
internal static class SerdeNumber
{
    private static readonly double[] Pow10 = BuildPow10();

    private static double[] BuildPow10()
    {
        var table = new double[309];
        for (int i = 0; i < table.Length; i++)
        {
            table[i] = double.Parse("1e" + i.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        }
        return table;
    }

    private static bool IsDigit(char c) => c >= '0' && c <= '9';

    private static bool Overflows(ulong significand, int digit) =>
        significand > (ulong.MaxValue - (ulong)digit) / 10;

    // Port of serde_json: f64_from_parts
    private static double F64FromParts(bool positive, ulong significand, int exponent)
    {
        double f = significand;
        while (true)
        {
            long abs = exponent == int.MinValue ? int.MaxValue : Math.Abs((long)exponent);
            if (abs < Pow10.Length)
            {
                double pow = Pow10[abs];
                if (exponent >= 0)
                {
                    f *= pow;
                    if (double.IsInfinity(f))
                    {
                        throw new SerdeException("number out of range");
                    }
                }
                else
                {
                    f /= pow;
                }
                break;
            }
            if (f == 0.0)
            {
                break;
            }
            if (exponent >= 0)
            {
                throw new SerdeException("number out of range");
            }
            f /= 1e308;
            exponent += 308;
        }
        return positive ? f : -f;
    }

    // Parses a JSON number token as serde_json parses a float (also used for integer tokens that do not fit u64/i64).
    internal static double ParseFloat(string token)
    {
        int i = 0;
        bool positive = true;
        if (token[0] == '-')
        {
            positive = false;
            i++;
        }
        ulong significand = 0;
        int exponent = 0;
        bool integerOverflow = false;
        for (; i < token.Length && IsDigit(token[i]); i++)
        {
            int digit = token[i] - '0';
            if (!integerOverflow && !Overflows(significand, digit))
            {
                significand = significand * 10 + (ulong)digit;
            }
            else
            {
                // parse_long_integer: digits that do not fit only scale the exponent.
                integerOverflow = true;
                exponent++;
            }
        }
        if (i < token.Length && token[i] == '.')
        {
            i++;
            bool skipping = false;
            for (; i < token.Length && IsDigit(token[i]); i++)
            {
                int digit = token[i] - '0';
                if (skipping || Overflows(significand, digit))
                {
                    // parse_decimal_overflow: ignore all further digits.
                    skipping = true;
                    continue;
                }
                significand = significand * 10 + (ulong)digit;
                exponent--;
            }
        }
        if (i < token.Length && (token[i] == 'e' || token[i] == 'E'))
        {
            i++;
            bool positiveExp = true;
            if (i < token.Length && (token[i] == '+' || token[i] == '-'))
            {
                positiveExp = token[i] == '+';
                i++;
            }
            int exp = 0;
            bool expOverflow = false;
            for (; i < token.Length && IsDigit(token[i]); i++)
            {
                int digit = token[i] - '0';
                if (!expOverflow && exp > (int.MaxValue - digit) / 10)
                {
                    expOverflow = true;
                }
                if (!expOverflow)
                {
                    exp = exp * 10 + digit;
                }
            }
            if (expOverflow)
            {
                // parse_exponent_overflow
                if (significand != 0 && positiveExp)
                {
                    throw new SerdeException("exponent too large");
                }
                return positive ? 0.0 : -0.0;
            }
            long final = positiveExp ? (long)exponent + exp : (long)exponent - exp;
            exponent = (int)Math.Clamp(final, int.MinValue, int.MaxValue);
        }
        return F64FromParts(positive, significand, exponent);
    }

    internal static bool HasFraction(string token) =>
        token.AsSpan().IndexOfAny('.', 'e', 'E') >= 0;

    // serde_json::Value::Number -> f64 (as `Option<f64>` fields deserialize it).
    internal static double ToF64(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
        {
            throw new SerdeException("invalid type: expected f64");
        }
        string token = element.GetRawText();
        if (!HasFraction(token))
        {
            if (token[0] == '-')
            {
                if (long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long negative))
                {
                    return negative == 0 ? -0.0 : negative;
                }
            }
            else if (ulong.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out ulong positive))
            {
                return positive;
            }
        }
        return ParseFloat(token);
    }

    // serde_json::Value::Number -> u64 (`Option<u64>` fields accept only non-negative integers).
    internal static ulong ToU64(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            string token = element.GetRawText();
            if (!HasFraction(token) && ulong.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
            {
                return value;
            }
        }
        throw new SerdeException("invalid type: expected u64");
    }

    internal static double? OptionalF64(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? ToF64(value) : null;

    internal static ulong? OptionalU64(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? ToU64(value) : null;

    internal static string? OptionalString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new SerdeException("invalid type: expected string");
        }
        return value.GetString();
    }
}
