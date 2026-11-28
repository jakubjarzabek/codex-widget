using System.Text.Json;

namespace CodexUsage.Pricing;

internal sealed class JsonException(string message) : Exception(message);


internal static class JsonValues
{
    internal static double ToF64(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Number)
            throw new JsonException("invalid type: expected f64");
        
        // TryGetDouble rejects values that overflow to infinity, as serde does ("number out of range").
        if (!element.TryGetDouble(out double value))
            throw new JsonException("number out of range");
        return value;
    }

    internal static ulong ToU64(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetUInt64(out ulong value))
            return value;
        throw new JsonException("invalid type: expected u64");
    }

    internal static double? OptionalF64(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? ToF64(value) : null;

    internal static ulong? OptionalU64(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null ? ToU64(value) : null;

    internal static string? OptionalString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return null;
        
        if (value.ValueKind != JsonValueKind.String)
            throw new JsonException("invalid type: expected string");
        
        return value.GetString();
    }
}
