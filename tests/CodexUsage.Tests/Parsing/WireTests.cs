using System.Text;
using CodexUsage.Model;
using CodexUsage.Parsing;

namespace CodexUsage.Tests.Parsing;

public class WireTests
{
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    private static byte[] Raw(string head, byte invalid, string tail) =>
        [.. B(head), invalid, .. B(tail)];

    private static CodexRawUsage Usage(string json) =>
        Wire.ParseRawUsage(B(json)) ?? throw new Xunit.Sdk.XunitException("usage should deserialize");

    // Port of types/tests.rs: derives_total_tokens_without_double_counting_reasoning
    [Fact]
    public void DerivesTotalTokensWithoutDoubleCountingReasoning()
    {
        var usage = Usage("""{ "input_tokens": 100, "output_tokens": 50, "reasoning_output_tokens": 20 }""");
        Assert.Equal(150UL, usage.TotalTokens);
    }

    // Port of types/tests.rs: derives_explicit_zero_total_tokens_without_double_counting_reasoning
    [Fact]
    public void DerivesExplicitZeroTotalTokensWithoutDoubleCountingReasoning()
    {
        var usage = Usage("""{ "input_tokens": 9, "output_tokens": 4, "reasoning_output_tokens": 1, "total_tokens": 0 }""");
        Assert.Equal(13UL, usage.TotalTokens);
    }

    // Port of types/tests.rs: keeps_a_recorded_total
    [Fact]
    public void KeepsARecordedTotal()
    {
        var usage = Usage("""{ "input_tokens": 100, "output_tokens": 50, "reasoning_output_tokens": 20, "total_tokens": 151 }""");
        Assert.Equal(151UL, usage.TotalTokens);
    }

    // Port of types/tests.rs: saturates_a_derived_total_instead_of_overflowing
    [Fact]
    public void SaturatesADerivedTotalInsteadOfOverflowing()
    {
        var usage = Usage("""{ "input_tokens": 18446744073709551615, "output_tokens": 5 }""");
        Assert.Equal(ulong.MaxValue, usage.TotalTokens);
    }

    // Port of types/tests.rs: derives_total_tokens_from_openai_field_spellings
    [Fact]
    public void DerivesTotalTokensFromOpenaiFieldSpellings()
    {
        var usage = Usage("""{ "prompt_tokens": 50, "cached_tokens": 5, "completion_tokens": 12, "reasoning_tokens": 4 }""");
        Assert.Equal(62UL, usage.TotalTokens);
    }

    // Port of types/tests.rs: normalizes_cache_reads_and_writes_to_the_reported_input_total
    [Fact]
    public void NormalizesCacheReadsAndWritesToTheReportedInputTotal()
    {
        var usage = Usage("""{ "input_tokens": 100, "cached_input_tokens": 80, "cache_write_input_tokens": 40, "output_tokens": 5, "total_tokens": 105 }""");
        Assert.Equal(80UL, usage.CachedInputTokens);
        Assert.Equal(20UL, usage.CacheCreationTokens);
    }

    // Port of types/tests.rs: accepts_the_cache_creation_input_tokens_compatibility_spelling
    [Fact]
    public void AcceptsTheCacheCreationInputTokensCompatibilitySpelling()
    {
        var usage = Usage("""{ "input_tokens": 100, "cached_input_tokens": 20, "cache_creation_input_tokens": 30, "output_tokens": 5 }""");
        Assert.Equal(30UL, usage.CacheCreationTokens);
    }

    // Port of types/tests.rs: leaves_an_empty_usage_total_at_zero
    [Fact]
    public void LeavesAnEmptyUsageTotalAtZero()
    {
        Assert.Equal(0UL, Usage("""{"total_tokens": 0}""").TotalTokens);
    }

    private static CodexUsageCandidate? TopLevelUsage(byte[] line) => CodexLogEntry.Parse(line)?.Usage;

    // Port of types/tests.rs: decodes_a_top_level_usage_object_like_a_json_value
    [Fact]
    public void DecodesATopLevelUsageObjectLikeAJsonValue()
    {
        CodexUsageCandidate? Decoded(ulong inputTokens) => CodexUsageCandidate.FromDecoded(new CodexRawUsage
        {
            InputTokens = inputTokens,
            TotalTokens = inputTokens,
        });

        var cases = new (byte[] Line, CodexUsageCandidate? Expected)[]
        {
            (B("""{"usage":{"input_tokens":7,"note":"x","details":{"a":[1,"b",null]}}}"""), Decoded(7)),
            (B("""{"usage":{"input_tokens":{},"input_tokens":7}}"""), Decoded(7)),
            (B("""{"usage":{"input_tokens":7,"input_tokens":[]}}"""), CodexUsageCandidate.Malformed),
            (B("""{"usage":{"output_tokens":[],"input_tokens":7}}"""), CodexUsageCandidate.Malformed),
            (B("""{"usage":{"input_tokens":{"x":1}}}"""), CodexUsageCandidate.Malformed),
            (B("""{"usage":{"input_tokens":7,"x":1e400}}"""), null),
            (B("""{"usage":{"input_tokens":7,"x":{"y":[1e400]}}}"""), null),
            (B("""{"usage":{"input_tokens":{"y":1e400}}}"""), null),
            (B("""{"usage":{"input_tokens":7,"x":"\udc00"}}"""), null),
            (Raw("{\"usage\":{\"input_tokens\":7,\"x\":\"", 0xff, "\"}}"), null),
            (Raw("{\"usage\":{\"input_tokens\":[\"", 0xff, "\"]}}"), null),
            (Raw("{\"usage\":{\"input_tokens\":7,\"", 0xff, "\":1}}"), null),
            (Raw("{\"note\":\"", 0xff, "\",\"usage\":{\"input_tokens\":7}}"), Decoded(7)),
        };
        foreach (var (line, expected) in cases)
        {
            Assert.Equal(expected, TopLevelUsage(line));
        }
    }

    // wire.rs: UsageCandidateVisitor::visit_* -- null is Missing, other scalars and sequences are Malformed
    [Theory]
    [InlineData("""{"usage":null}""", CodexUsageCandidateKind.Missing)]
    [InlineData("""{}""", CodexUsageCandidateKind.Missing)]
    [InlineData("""{"usage":5}""", CodexUsageCandidateKind.Malformed)]
    [InlineData("""{"usage":"x"}""", CodexUsageCandidateKind.Malformed)]
    [InlineData("""{"usage":true}""", CodexUsageCandidateKind.Malformed)]
    [InlineData("""{"usage":[1,2]}""", CodexUsageCandidateKind.Malformed)]
    [InlineData("""{"usage":{"input_tokens":1}}""", CodexUsageCandidateKind.Decoded)]
    internal void TopLevelUsageCandidateKinds(string line, CodexUsageCandidateKind kind)
    {
        Assert.Equal(kind, CodexLogEntry.Parse(B(line))!.Usage.Kind);
    }

    // wire.rs codex_record!: a later duplicate `usage` key overwrites the earlier candidate
    [Fact]
    public void DuplicateUsageKeyLastOneWins()
    {
        var entry = CodexLogEntry.Parse(B("""{"usage":{"input_tokens":1},"usage":null}"""))!;
        Assert.Equal(CodexUsageCandidateKind.Missing, entry.Usage.Kind);
        entry = CodexLogEntry.Parse(B("""{"usage":null,"usage":{"input_tokens":4}}"""))!;
        Assert.Equal(4UL, entry.Usage.Decoded()!.Value.InputTokens);
    }

    // wire.rs: OptionalU64::visit_str (value.trim().parse::<u64>().ok()) -- numeric strings
    [Fact]
    public void NumericStringsAreTrimmedAndParsedAsU64()
    {
        var usage = Usage("""{"input_tokens":" 12\n","output_tokens":"+3","reasoning_tokens":"4"}""");
        Assert.Equal(12UL, usage.InputTokens);
        Assert.Equal(3UL, usage.OutputTokens);
        Assert.Equal(4UL, usage.ReasoningOutputTokens);
        Assert.Equal(15UL, usage.TotalTokens);

        // unparseable strings give no value but are not "invalid" either
        var bad = Usage("""{"input_tokens":"-1","output_tokens":"1.5","cached_tokens":"","reasoning_tokens":"18446744073709551616"}""");
        Assert.Equal(default, bad);
        Assert.Equal(18446744073709551615UL, Usage("""{"input_tokens":"18446744073709551615"}""").InputTokens);
    }

    // wire.rs: OptionalU64 visit_i64 / visit_f64 / visit_bool / visit_unit give None (only visit_u64 gives a value)
    [Theory]
    [InlineData("""{"input_tokens":1.0}""")]
    [InlineData("""{"input_tokens":1e3}""")]
    [InlineData("""{"input_tokens":-5}""")]
    [InlineData("""{"input_tokens":-0}""")]
    [InlineData("""{"input_tokens":true}""")]
    [InlineData("""{"input_tokens":null}""")]
    [InlineData("""{"input_tokens":18446744073709551616}""")]
    public void NonU64NumbersAreIgnored(string json)
    {
        Assert.Equal(default, Usage(json));
    }

    // wire.rs: a nested object/array under a token field sets invalid_fields -> CodexRawUsage::deserialize errors
    [Fact]
    public void RawUsageWithObjectFieldIsAnError()
    {
        Assert.Null(Wire.ParseRawUsage(B("""{"input_tokens":{"a":1}}""")));
        Assert.Null(Wire.ParseRawUsage(B("""{"input_tokens":[1]}""")));
        // invalid_fields is sticky: a later valid duplicate does not clear it
        Assert.Null(Wire.ParseRawUsage(B("""{"input_tokens":[],"input_tokens":3}""")));
        // the top-level (CheckedAny) usage object tracks invalid_members per field instead
        Assert.Equal(3UL, CodexLogEntry.Parse(B("""{"usage":{"input_tokens":[],"input_tokens":3}}"""))!.Usage.Decoded()!.Value.InputTokens);
    }

    // wire.rs: from_fields caps -- cached <= input, cache_creation <= input - cached
    [Fact]
    public void UsageCaps()
    {
        var u = Usage("""{"input_tokens":10,"cached_input_tokens":99,"cache_write_input_tokens":99}""");
        Assert.Equal(10UL, u.CachedInputTokens);
        Assert.Equal(0UL, u.CacheCreationTokens);
        u = Usage("""{"input_tokens":10,"cache_read_input_tokens":4,"cache_creation_input_tokens":99}""");
        Assert.Equal(4UL, u.CachedInputTokens);
        Assert.Equal(6UL, u.CacheCreationTokens);
        // alias priority: input_tokens > prompt_tokens > input; cache_write_input_tokens > cache_creation_input_tokens
        u = Usage("""{"input":9,"prompt_tokens":8,"cache_creation_input_tokens":1,"cache_write_input_tokens":2}""");
        Assert.Equal(8UL, u.InputTokens);
        Assert.Equal(2UL, u.CacheCreationTokens);
        // an explicit zero input_tokens still wins over later aliases (Option::or on Some(0))
        Assert.Equal(0UL, Usage("""{"input_tokens":0,"prompt_tokens":8}""").InputTokens);
    }

    // wire.rs: LossyString / LossyTimestamp / LossyObject wrong types
    [Fact]
    public void WrongTypedFieldsDecodeLossily()
    {
        var e = CodexLogEntry.Parse(B("""{"type":5,"payload":"x","data":[1],"result":null,"model":{"a":1},"model_name":[1,2],"metadata":true,"timestamp":true,"createdAt":-1,"created_at":1.5}"""))!;
        Assert.Null(e.EntryType);
        Assert.Null(e.Payload);
        Assert.Null(e.Data);
        Assert.Null(e.Result);
        Assert.Null(e.Model);
        Assert.Null(e.ModelName);
        Assert.Null(e.Metadata);
        Assert.Equal(CodexTimestamp.Invalid.Instance, e.Timestamp);
        Assert.Equal(CodexTimestamp.Invalid.Instance, e.CreatedAtCamel);
        Assert.Equal(CodexTimestamp.Invalid.Instance, e.CreatedAt);
    }

    // wire.rs: LossyTimestamp visit_str / visit_u64 / visit_unit / visit_map / visit_seq
    [Fact]
    public void TimestampVariants()
    {
        var e = CodexLogEntry.Parse(B("""{"timestamp":"2026-01-02T03:04:05Z","created_at":1700000000,"createdAt":null}"""))!;
        Assert.Equal(new CodexTimestamp.String("2026-01-02T03:04:05Z"), e.Timestamp);
        Assert.Equal(new CodexTimestamp.Number(1700000000UL), e.CreatedAt);
        Assert.Null(e.CreatedAtCamel);
        e = CodexLogEntry.Parse(B("""{"timestamp":{"a":[1]},"created_at":[],"createdAt":18446744073709551615}"""))!;
        Assert.Equal(CodexTimestamp.Invalid.Instance, e.Timestamp);
        Assert.Equal(CodexTimestamp.Invalid.Instance, e.CreatedAt);
        Assert.Equal(new CodexTimestamp.Number(ulong.MaxValue), e.CreatedAtCamel);
    }

    // wire.rs codex_record!: the last occurrence of a duplicated key wins, even when it is null / of the wrong type
    [Fact]
    public void DuplicateKeysLastOneWins()
    {
        var e = CodexLogEntry.Parse(B("""{"model":"a","model":"b","type":"x","type":5,"payload":{"type":"p"},"payload":null,"timestamp":"t","timestamp":7}"""))!;
        Assert.Equal("b", e.Model);
        Assert.Null(e.EntryType);
        Assert.Null(e.Payload);
        Assert.Equal(new CodexTimestamp.Number(7UL), e.Timestamp);
        // a key spelled with an escape matches the same field
        Assert.Equal("v", CodexLogEntry.Parse(B("""{"model":"v"}"""))!.Model);
    }

    [Fact]
    public void NestedRecordsDecode()
    {
        var line = """
            {"type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":5},"total_token_usage":null,"model":"m","metadata":{"model":"mm"}},"thread_settings":{"service_tier":"fast"},"response_id":"r","thread_token_usage":"x"}}
            """;
        var e = CodexLogEntry.Parse(B(line))!;
        Assert.Equal("event_msg", e.EntryType);
        var p = e.Payload!;
        Assert.Equal("token_count", p.PayloadType);
        Assert.Equal(5UL, p.Info!.LastTokenUsage.Decoded()!.Value.InputTokens);
        Assert.Equal(CodexUsageCandidateKind.Missing, p.Info.TotalTokenUsage.Kind);
        Assert.Equal("m", p.Info.Model);
        Assert.Equal("mm", p.Info.Metadata!.Model);
        Assert.Equal("fast", p.ThreadSettings!.ServiceTier);
        Assert.Equal("r", p.ResponseId);
        Assert.Equal(CodexUsageCandidateKind.Missing, p.ThreadTokenUsage.Kind);
    }

    [Fact]
    public void LossyRawUsageDecodesObjectsAndMarksInvalidMembersMalformed()
    {
        var e = CodexLogEntry.Parse(B("""{"payload":{"thread_token_usage":{"input_tokens":{}}}}"""))!;
        Assert.Equal(CodexUsageCandidateKind.Malformed, e.Payload!.ThreadTokenUsage.Kind);
        // IgnoredAny skips the unknown value without range checks
        e = CodexLogEntry.Parse(B("""{"payload":{"thread_token_usage":{"input_tokens":2,"x":[1e400]}}}"""))!;
        Assert.Equal(2UL, e.Payload!.ThreadTokenUsage.Decoded()!.Value.InputTokens);
        e = CodexLogEntry.Parse(B("""{"payload":{"thread_token_usage":[1]}}"""))!;
        Assert.Equal(CodexUsageCandidateKind.Missing, e.Payload!.ThreadTokenUsage.Kind);
    }

    [Fact]
    public void SessionMetaDecodes()
    {
        var m = CodexSessionMeta.Parse(B("""
            {"type":"session_meta","timestamp":"2026-01-02T03:04:05Z","payload":{"id":"abc","forked_from_id":"p","history_base":{"x":1},"source":{"subagent":{"thread_spawn":{"parent_thread_id":"pt"}}}}}
            """))!;
        Assert.Equal("session_meta", m.EntryType);
        Assert.Equal("abc", m.Payload!.Id);
        Assert.Equal("p", m.Payload.ForkedFromId);
        Assert.NotNull(m.Payload.HistoryBase);
        Assert.Equal("pt", m.Payload.Source!.Subagent!.ThreadSpawn!.ParentThreadId);
        var lossy = CodexSessionMeta.Parse(B("""{"payload":{"history_base":5,"source":"cli"}}"""))!;
        Assert.Null(lossy.Payload!.HistoryBase);
        Assert.Null(lossy.Payload.Source);
    }

    // json.rs / serde_json: inputs on which the parse is Err (the caller skips the line)
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("5")]
    [InlineData("\"s\"")]
    [InlineData("{")]
    [InlineData("""{"a":1,}""")]
    [InlineData("""{"a":1} x""")]
    [InlineData("""{"a":1}{"b":2}""")]
    [InlineData("""{"a" 1}""")]
    [InlineData("""{a:1}""")]
    [InlineData("""{"a":01}""")]
    [InlineData("""{"a":1.}""")]
    [InlineData("""{"a":.5}""")]
    [InlineData("""{"a":nul}""")]
    [InlineData("""{"a":'x'}""")]
    [InlineData("""{"a":"\x"}""")]
    [InlineData("""{"a":[1,]}""")]
    [InlineData("""{"timestamp":1e999}""")]
    [InlineData("﻿{}")]
    public void ParseFailuresReturnNull(string line)
    {
        Assert.Null(CodexLogEntry.Parse(B(line)));
        Assert.Null(CodexSessionMeta.Parse(B(line)));
    }

    // CodexLogEntry-only: strings/numbers it reads fail the whole line (CodexSessionMeta never reads these keys)
    [Theory]
    [InlineData("""{"model":"\ud800"}""")]
    [InlineData("""{"model":"\ud800A"}""")]
    [InlineData("""{"model":"\udc00"}""")]
    [InlineData("""{"model":1e400}""")]
    [InlineData("""{"model":-1e400}""")]
    [InlineData("""{"payload":{"model":1e400}}""")]
    public void LogEntryParseFailuresReturnNull(string line)
    {
        Assert.Null(CodexLogEntry.Parse(B(line)));
    }

    // json.rs: accepted shapes, incl. surrounding whitespace and ignored garbage values
    [Theory]
    [InlineData("{}")]
    [InlineData(" \t\r\n{ } \n")]
    [InlineData("""{"zzz":"\ud800"}""")]
    [InlineData("""{"zzz":{"\udc00":[1e999,"\ud800"]}}""")]
    [InlineData("""{"zzz":[[[[{"a":null}]]]],"model":"m"}""")]
    [InlineData("""{"model":"😀"}""")]
    public void ParseAcceptedShapes(string line)
    {
        Assert.NotNull(CodexLogEntry.Parse(B(line)));
    }

    [Fact]
    public void SurrogatePairEscapeDecodes()
    {
        Assert.Equal("\U0001F600", CodexLogEntry.Parse(B("""{"model":"😀"}"""))!.Model);
    }

    // serde_json: invalid UTF-8 only matters in strings that are parsed (keys, str values), not skipped ones
    [Fact]
    public void InvalidUtf8OnlyFailsInParsedStrings()
    {
        Assert.NotNull(CodexLogEntry.Parse(Raw("{\"note\":\"", 0xff, "\"}")));
        Assert.Null(CodexLogEntry.Parse(Raw("{\"model\":\"", 0xff, "\"}")));
        Assert.Null(CodexLogEntry.Parse(Raw("{\"", 0xff, "\":1}")));
        Assert.Null(CodexLogEntry.Parse(Raw("{\"type\":5,", 0xff, "}")));
        // lossy-string maps parse their keys as str (MapKey), but skip their values
        Assert.Null(CodexLogEntry.Parse(Raw("{\"model\":{\"", 0xff, "\":1}}")));
        Assert.NotNull(CodexLogEntry.Parse(Raw("{\"model\":{\"k\":\"", 0xff, "\"}}")));
        // unknown field value: keys inside are skipped unchecked as well
        Assert.NotNull(CodexLogEntry.Parse(Raw("{\"zzz\":{\"", 0xff, "\":1}}")));
    }

    // serde_json recursion limit: 128 nested parsed containers fail, 127 pass; skipped values have no limit
    [Fact]
    public void RecursionLimit()
    {
        static string Nest(int n) => new string('[', n) + new string(']', n);
        // an unknown field is skipped with ignore_value: no limit
        Assert.NotNull(CodexLogEntry.Parse(B("{\"zzz\":" + Nest(100000) + "}")));
        // a lossy-string value is entered once (depth 2), its elements are skipped
        Assert.NotNull(CodexLogEntry.Parse(B("{\"model\":" + Nest(100000) + "}")));
        // CheckedAny under top-level usage: record (1) + usage object (2) + nested arrays
        Assert.NotNull(CodexLogEntry.Parse(B("{\"usage\":{\"x\":" + Nest(125) + "}}")));
        Assert.Null(CodexLogEntry.Parse(B("{\"usage\":{\"x\":" + Nest(126) + "}}")));
    }
}
