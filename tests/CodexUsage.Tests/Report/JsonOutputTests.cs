using System.Text.Json;
using CodexUsage.Report;

namespace CodexUsage.Tests.Report;

public class JsonOutputTests
{
    private static JsonValue FromElement(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                var o = new JsonObject();
                foreach (var p in e.EnumerateObject()) o[p.Name] = FromElement(p.Value);
                return o;
            case JsonValueKind.Array:
                return new JsonArray(e.EnumerateArray().Select(FromElement));
            case JsonValueKind.String: return JsonValue.Of(e.GetString()!);
            case JsonValueKind.True: return JsonValue.Of(true);
            case JsonValueKind.False: return JsonValue.Of(false);
            case JsonValueKind.Number:
                string raw = e.GetRawText();
                if (raw.AsSpan().IndexOfAny(".eE") >= 0) return JsonValue.OfFloat(e.GetDouble());
                return e.TryGetUInt64(out ulong u) ? JsonValue.Of(u) : JsonValue.Of(e.GetInt64());
            default: return JsonValue.Null;
        }
    }

    public static IEnumerable<object[]> GoldenFiles() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Golden"), "*.json").Select(f => new object[] { Path.GetFileName(f) });

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void GoldenFilesRoundTripByteIdentically(string name)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name));
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(text, JsonOutput.ToPrettyOutput(FromElement(doc.RootElement)));
    }

    [Theory]
    [InlineData(0.0, "0.0")]
    [InlineData(1.0, "1.0")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(1.25e-6, "1.25e-6")]
    [InlineData(123456789012345680.0, "1.2345678901234568e17")]
    [InlineData(1e21, "1e21")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(1e15, "1000000000000000.0")]
    [InlineData(1e16, "1e16")]
    [InlineData(0.00001, "0.00001")]
    [InlineData(-2.5, "-2.5")]
    [InlineData(double.NaN, "null")]
    [InlineData(double.PositiveInfinity, "null")]
    public void FormatF64FollowsRyuNotation(double value, string expected) =>
        Assert.Equal(expected, JsonOutput.FormatF64(value));

    [Fact]
    public void JsonFloatPrintsIntegralValuesAsIntegers()
    {
        Assert.Equal("0", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(0.0)));
        Assert.Equal("0", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(-0.0)));
        Assert.Equal("3", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(3.0)));
        Assert.Equal("0.5", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(0.5)));
        Assert.Equal("null", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(double.NaN)));
        Assert.Equal("9223372036854775807", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(9223372036854775808.0)));
        Assert.Equal("1e19", JsonOutput.ToPrettyString(JsonOutput.JsonFloat(1e19)));
    }

    [Fact]
    public void StringsAreEscapedLikeSerde()
    {
        Assert.Equal("\"a\\\"b\\\\c\\n\\u0001\\u001fé\u007f\"",
            JsonOutput.ToPrettyString(JsonValue.Of("a\"b\\c\n\u0001\u001fé\u007f")));
    }

    [Fact]
    public void EmptyContainersAndKeyOrder()
    {
        var o = new JsonObject();
        o["b"] = new JsonArray();
        o["a"] = new JsonObject();
        o["c"] = new JsonArray([JsonValue.Of(1UL)]);
        Assert.Equal("{\n  \"a\": {},\n  \"b\": [],\n  \"c\": [\n    1\n  ]\n}\n", JsonOutput.ToPrettyOutput(o));
    }

    // Port of cost/tests.rs: an_empty_cost_sum_is_positive_zero
    [Fact]
    public void AnEmptyCostSumIsPositiveZero()
    {
        double total = JsonOutput.SumCosts([]);
        Assert.Equal(BitConverter.DoubleToInt64Bits(0.0), BitConverter.DoubleToInt64Bits(total));
        Assert.Equal(0.75, JsonOutput.SumCosts([0.25, 0.5]));
    }
}
