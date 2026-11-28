using CodexUsage.Common;
using CodexUsage.Model;

namespace CodexUsage.Parsing;

// Port of adapters/codex/src/types/wire.rs. Each static method is the serde `Deserialize` impl of the
// like-named Rust wrapper; `j` is positioned at the start of the value.
internal static class Wire
{
    // Port of wire.rs: CodexRawUsageFields. Slots are in `Field` enum order.
    private const int InputTokensSlot = 0;
    private const int PromptTokensSlot = 1;
    private const int InputSlot = 2;
    private const int CachedInputTokensSlot = 3;
    private const int CacheReadInputTokensSlot = 4;
    private const int CacheCreationInputTokensSlot = 5;
    private const int CacheWriteInputTokensSlot = 6;
    private const int CachedTokensSlot = 7;
    private const int OutputTokensSlot = 8;
    private const int CompletionTokensSlot = 9;
    private const int OutputSlot = 10;
    private const int ReasoningOutputTokensSlot = 11;
    private const int ReasoningTokensSlot = 12;
    private const int TotalTokensSlot = 13;

    private sealed class UsageFields
    {
        public readonly ulong?[] Values = new ulong?[14];
        public bool InvalidFields;
        public uint InvalidMembers;
    }

    // Port of wire.rs: impl Deserialize for LossyString (visit_* arms)
    public static string? ReadLossyString(JsonText j)
    {
        switch (j.NextAny(out _, out var text))
        {
            case JsonTok.Str:
                return text;
            case JsonTok.Arr:
                j.DrainArrayIgnoring();
                return null;
            case JsonTok.Obj:
                j.DrainObjectIgnoring();
                return null;
            default:
                return null;
        }
    }

    // Port of wire.rs: impl Deserialize for LossyTimestamp (visit_* arms)
    public static CodexTimestamp? ReadLossyTimestamp(JsonText j)
    {
        switch (j.NextAny(out var number, out var text))
        {
            case JsonTok.Str:
                return new CodexTimestamp.String(text!);
            case JsonTok.U64:
                return new CodexTimestamp.Number(number);
            case JsonTok.Null:
                return null;
            case JsonTok.Arr:
                j.DrainArrayIgnoring();
                return CodexTimestamp.Invalid.Instance;
            case JsonTok.Obj:
                j.DrainObjectIgnoring();
                return CodexTimestamp.Invalid.Instance;
            default:
                // bool, i64, f64
                return CodexTimestamp.Invalid.Instance;
        }
    }

    // Port of wire.rs: LossyObject / deserialize_optional_object_lossy. `readBody` runs after the object
    // was entered and must consume it through the closing brace (the record `visit_map`).
    public static T? ReadLossyObject<T>(JsonText j, Func<JsonText, T> readBody) where T : class
    {
        switch (j.NextAny(out _, out _))
        {
            case JsonTok.Obj:
                return readBody(j);
            case JsonTok.Arr:
                j.DrainArrayIgnoring();
                return null;
            default:
                return null;
        }
    }

    // Port of wire.rs: DecodedField<CodexUsageCandidate> (impl Deserialize for CodexUsageCandidate)
    public static CodexUsageCandidate ReadDecodedUsage(JsonText j)
    {
        switch (j.NextAny(out _, out _))
        {
            case JsonTok.Null:
                return CodexUsageCandidate.Missing;
            case JsonTok.Obj:
            {
                var fields = ReadUsageFields(j, checkedAny: true);
                return fields.InvalidMembers == 0
                    ? CodexUsageCandidate.FromDecoded(FromFields(fields))
                    : CodexUsageCandidate.Malformed;
            }
            case JsonTok.Arr:
                j.DrainArrayIgnoring();
                return CodexUsageCandidate.Malformed;
            default:
                return CodexUsageCandidate.Malformed;
        }
    }

    // Port of wire.rs: impl Deserialize for LossyRawUsage<CodexUsageCandidate>
    public static CodexUsageCandidate ReadLossyRawUsage(JsonText j)
    {
        switch (j.NextAny(out _, out _))
        {
            case JsonTok.Obj:
            {
                var fields = ReadUsageFields(j, checkedAny: false);
                return fields.InvalidFields
                    ? CodexUsageCandidate.Malformed
                    : CodexUsageCandidate.FromDecoded(FromFields(fields));
            }
            case JsonTok.Arr:
                j.DrainArrayIgnoring();
                return CodexUsageCandidate.Missing;
            default:
                return CodexUsageCandidate.Missing;
        }
    }

    // Port of wire.rs: impl Deserialize for CodexRawUsage (used directly, e.g. `serde_json::from_str`).
    // Returns null when serde returns Err (including `invalid usage fields`).
    public static CodexRawUsage? ParseRawUsage(ReadOnlySpan<byte> bytes)
    {
        if (!JsonText.TryParse(bytes, j =>
            {
                j.BeginMapStrict();
                var fields = ReadUsageFields(j, checkedAny: false);
                if (fields.InvalidFields)
                {
                    throw new SerdeJsonException("invalid usage fields");
                }
                return FromFields(fields);
            }, out CodexRawUsage? usage))
        {
            return null;
        }
        return usage;
    }

    // Port of wire.rs: UsageFieldsVisitor::visit_map. `checkedAny` selects I = CheckedAny (true) or IgnoredAny.
    // Called after the object was entered; consumes it through the closing brace.
    private static UsageFields ReadUsageFields(JsonText j, bool checkedAny)
    {
        var fields = new UsageFields();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            int slot = key switch
            {
                "input_tokens" => InputTokensSlot,
                "prompt_tokens" => PromptTokensSlot,
                "input" => InputSlot,
                "cached_input_tokens" => CachedInputTokensSlot,
                "cache_read_input_tokens" => CacheReadInputTokensSlot,
                "cache_creation_input_tokens" => CacheCreationInputTokensSlot,
                "cache_write_input_tokens" => CacheWriteInputTokensSlot,
                "cached_tokens" => CachedTokensSlot,
                "output_tokens" => OutputTokensSlot,
                "completion_tokens" => CompletionTokensSlot,
                "output" => OutputSlot,
                "reasoning_output_tokens" => ReasoningOutputTokensSlot,
                "reasoning_tokens" => ReasoningTokensSlot,
                "total_tokens" => TotalTokensSlot,
                _ => -1,
            };
            if (slot < 0)
            {
                if (checkedAny)
                {
                    j.CheckAny();
                }
                else
                {
                    j.IgnoreValue();
                }
                continue;
            }
            var (value, invalid) = ReadOptionalU64(j, checkedAny);
            fields.InvalidFields |= invalid;
            uint member = 1u << slot;
            if (invalid)
            {
                fields.InvalidMembers |= member;
            }
            else
            {
                fields.InvalidMembers &= ~member;
            }
            fields.Values[slot] = value;
        }
        j.EndMap();
        return fields;
    }

    // Port of wire.rs: impl Deserialize for OptionalU64<I>
    private static (ulong? Value, bool Invalid) ReadOptionalU64(JsonText j, bool checkedAny)
    {
        switch (j.NextAny(out var number, out var text))
        {
            case JsonTok.U64:
                return (number, false);
            case JsonTok.Str:
                return (ParseU64Trimmed(text!), false);
            case JsonTok.Obj:
                if (checkedAny)
                {
                    j.CheckObjectRest();
                }
                else
                {
                    j.DrainObjectIgnoring();
                }
                return (null, true);
            case JsonTok.Arr:
                if (checkedAny)
                {
                    j.CheckArrayRest();
                }
                else
                {
                    j.DrainArrayIgnoring();
                }
                return (null, true);
            default:
                // null, bool, i64, f64
                return (null, false);
        }
    }

    // Rust `value.trim().parse::<u64>().ok()`
    internal static ulong? ParseU64Trimmed(string value)
    {
        int start = 0;
        int end = value.Length;
        while (start < end && IsRustWhitespace(value[start]))
        {
            start++;
        }
        while (end > start && IsRustWhitespace(value[end - 1]))
        {
            end--;
        }
        if (start < end && value[start] == '+')
        {
            start++;
        }
        if (start >= end)
        {
            return null;
        }
        ulong result = 0;
        for (int i = start; i < end; i++)
        {
            char c = value[i];
            if (c < '0' || c > '9')
            {
                return null;
            }
            ulong digit = (ulong)(c - '0');
            if (result > (ulong.MaxValue - digit) / 10)
            {
                return null;
            }
            result = result * 10 + digit;
        }
        return result;
    }

    // Rust `str::trim` (Unicode White_Space)
    internal static string RustTrim(string value)
    {
        int start = 0;
        int end = value.Length;
        while (start < end && IsRustWhitespace(value[start]))
        {
            start++;
        }
        while (end > start && IsRustWhitespace(value[end - 1]))
        {
            end--;
        }
        return value.Substring(start, end - start);
    }

    // char::is_whitespace (Unicode White_Space)
    internal static bool IsRustWhitespace(char c) =>
        (c >= '\u0009' && c <= '\u000D') || c == '\u0020' || c == '\u0085' || c == '\u00A0'
        || c == '\u1680' || (c >= '\u2000' && c <= '\u200A') || c == '\u2028' || c == '\u2029'
        || c == '\u202F' || c == '\u205F' || c == '\u3000';

    // Port of wire.rs: CodexRawUsage::from_fields
    private static CodexRawUsage FromFields(UsageFields fields)
    {
        var v = fields.Values;
        ulong input = v[InputTokensSlot] ?? v[PromptTokensSlot] ?? v[InputSlot] ?? 0;
        ulong output = v[OutputTokensSlot] ?? v[CompletionTokensSlot] ?? v[OutputSlot] ?? 0;
        ulong reasoning = v[ReasoningOutputTokensSlot] ?? v[ReasoningTokensSlot] ?? 0;
        ulong cachedInput = Math.Min(
            v[CachedInputTokensSlot] ?? v[CacheReadInputTokensSlot] ?? v[CachedTokensSlot] ?? 0,
            input);
        ulong cacheCreation = Math.Min(
            v[CacheWriteInputTokensSlot] ?? v[CacheCreationInputTokensSlot] ?? 0,
            Sat.Sub(input, cachedInput));
        ulong total = v[TotalTokensSlot] is { } t && t > 0 ? t : Sat.Add(input, output);
        return new CodexRawUsage
        {
            InputTokens = input,
            CachedInputTokens = cachedInput,
            CacheCreationTokens = cacheCreation,
            OutputTokens = output,
            ReasoningOutputTokens = reasoning,
            // NOTE (Rust, #1499): Codex includes reasoning in `output_tokens`; derive the total from input + output.
            TotalTokens = total,
        };
    }
}
