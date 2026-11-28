using CodexUsage.Common;
using CodexUsage.Paths;

namespace CodexUsage.Parsing;

// Port of adapters/codex/src/parser/timestamp.rs (+ parser.rs: codex_timestamp_instant)
internal static class CodexTimestamps
{
    // Port of parser.rs: codex_timestamp_instant
    public static long? CodexTimestampInstant(CodexTimestamp? value)
    {
        switch (value)
        {
            case null:
                return null;
            case CodexTimestamp.String text:
                return DateUtils.ParseTsTimestamp(Wire.RustTrim(text.Value));
            case CodexTimestamp.Number number:
            {
                ulong raw = number.Value;
                ulong millis;
                if (raw > 10_000_000_000UL)
                {
                    millis = raw;
                }
                else if (Math.BigMul(raw, 1_000UL, out ulong scaled) == 0)
                {
                    // raw.checked_mul(1_000)
                    millis = scaled;
                }
                else
                {
                    return null;
                }
                if (millis > long.MaxValue)
                {
                    return null;
                }
                return DateUtils.FromInstantMillis((long)millis);
            }
            default:
                // Invalid
                return null;
        }
    }

    // Port of timestamp.rs: codex_session_timestamp
    public static string? CodexSessionTimestamp(CodexTimestamp? value)
    {
        switch (value)
        {
            case null:
                return null;
            case CodexTimestamp.String text:
            {
                var trimmed = Wire.RustTrim(text.Value);
                return trimmed.Length > 0 ? trimmed : null;
            }
            case CodexTimestamp.Number:
                return NormalizeCodexTimestamp(value);
            default:
                return null;
        }
    }

    // Port of timestamp.rs: codex_usage_timestamp
    public static (long Instant, string Raw)? CodexUsageTimestamp(CodexTimestamp? value)
    {
        if (CodexTimestampInstant(value) is not { } instant)
        {
            return null;
        }
        string raw;
        switch (value)
        {
            case CodexTimestamp.String text:
                raw = Wire.RustTrim(text.Value);
                break;
            case CodexTimestamp.Number:
                raw = DateUtils.FormatRfc3339Millis(instant);
                break;
            default:
                return null;
        }
        return (instant, raw);
    }

    // Port of timestamp.rs: codex_timestamp_from_result
    public static long? CodexTimestampFromResult(CodexLogEntry value) =>
        CodexTimestampInstant(value.Timestamp)
        ?? CodexTimestampInstant(value.CreatedAt)
        ?? CodexTimestampInstant(value.CreatedAtCamel)
        ?? (value.Data is { } data ? NormalizeResultFieldsTimestamp(data) : null)
        ?? (value.Result is { } result ? NormalizeResultFieldsTimestamp(result) : null)
        ?? (value.Response is { } response ? NormalizeResultFieldsTimestamp(response) : null);

    // Port of timestamp.rs: normalize_result_fields_timestamp
    private static long? NormalizeResultFieldsTimestamp(CodexResultFields value) =>
        CodexTimestampInstant(value.Timestamp)
        ?? CodexTimestampInstant(value.CreatedAt)
        ?? CodexTimestampInstant(value.CreatedAtCamel);

    // Port of timestamp.rs: normalize_codex_timestamp
    private static string? NormalizeCodexTimestamp(CodexTimestamp? value) =>
        CodexTimestampInstant(value) is { } instant ? DateUtils.FormatRfc3339Millis(instant) : null;

    // Port of timestamp.rs: file_modified_timestamp (file_mtime, else the Unix epoch)
    public static long FileModifiedTimestamp(string path) => FileTimes.FileMtime(path) ?? 0;
}
