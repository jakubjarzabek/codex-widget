using CodexUsage.Common;
using CodexUsage.Parsing;

namespace CodexUsage.Tests.Parsing;

public class TimestampTests
{
    private const long Jan2Utc = 1_767_312_000_000;

    private static CodexTimestamp S(string s) => new CodexTimestamp.String(s);
    private static CodexTimestamp N(ulong n) => new CodexTimestamp.Number(n);

    // date_utils.rs parse_ts_timestamp: the four accepted shapes (len 20/25/24/29)
    [Theory]
    [InlineData("2026-01-02T03:04:05Z", 1_767_323_045_000L)]
    [InlineData("2026-01-02T03:04:05+01:00", 1_767_319_445_000L)]
    [InlineData("2026-01-02T03:04:05.123Z", 1_767_323_045_123L)]
    [InlineData("2026-01-02T03:04:05.123-05:30", 1_767_342_845_123L)]
    [InlineData("2026-01-02T00:00:00Z", Jan2Utc)]
    [InlineData("1970-01-01T00:00:00Z", 0L)]
    [InlineData("2024-02-29T23:59:59.999Z", 1_709_251_199_999L)]
    public void ParsesTheFourAcceptedShapes(string text, long expected)
    {
        Assert.Equal(expected, DateUtils.ParseTsTimestamp(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-01-02T03:04:05")]          // 19 bytes
    [InlineData("2026-01-02 03:04:05Z")]         // space instead of T
    [InlineData("2026-01-02T03:04:05.1Z")]       // 1 fraction digit
    [InlineData("2026-01-02T03:04:05.12Z")]
    [InlineData("2026-01-02T03:04:05.123456Z")]  // 6 fraction digits
    [InlineData("2026-01-02T03:04:05+0100")]     // no colon in the offset
    [InlineData("2026-01-02T03:04:05+01")]
    [InlineData("2026-01-02T03:04:05+01:00Z")]
    [InlineData("2026-02-30T00:00:00Z")]         // invalid day
    [InlineData("2026-13-01T00:00:00Z")]
    [InlineData("2026-00-01T00:00:00Z")]
    [InlineData("2026-01-02T24:00:00Z")]
    [InlineData("2026-01-02T00:60:00Z")]
    [InlineData("2026-01-02T00:00:60Z")]         // leap seconds rejected
    [InlineData("2026-01-02T00:00:00+24:00")]
    [InlineData("2026-01-02T00:00:00+00:60")]
    [InlineData("2026-01-02t00:00:00Z")]
    [InlineData("2026-01-02T00:00:00z")]
    [InlineData("+026-01-02T00:00:00Z")]
    [InlineData("2023-02-29T00:00:00Z")]         // not a leap year
    [InlineData("2026-01-02T00:00:00.12éZ")] // multibyte char: bytes, not chars, are counted
    public void RejectsOtherShapes(string text)
    {
        Assert.Null(DateUtils.ParseTsTimestamp(text));
    }

    // parser.rs:718 codex_timestamp_instant -- strings are trimmed, then parsed strictly
    [Fact]
    public void InstantFromString()
    {
        Assert.Equal(Jan2Utc, CodexTimestamps.CodexTimestampInstant(S("  2026-01-02T00:00:00Z \n")));
        Assert.Null(CodexTimestamps.CodexTimestampInstant(S("")));
        Assert.Null(CodexTimestamps.CodexTimestampInstant(S("2026-01-02")));
        Assert.Null(CodexTimestamps.CodexTimestampInstant(CodexTimestamp.Invalid.Instance));
        Assert.Null(CodexTimestamps.CodexTimestampInstant(null));
    }

    // parser.rs:718 -- a number is milliseconds only when > 10_000_000_000, otherwise seconds
    [Fact]
    public void InstantFromNumberUsesSecondsUpToTenBillion()
    {
        Assert.Equal(1_767_225_600_000L, CodexTimestamps.CodexTimestampInstant(N(1_767_225_600)));
        Assert.Equal(1_767_225_600_000L, CodexTimestamps.CodexTimestampInstant(N(1_767_225_600_000)));
        Assert.Equal(10_000_000_000_000L, CodexTimestamps.CodexTimestampInstant(N(10_000_000_000))); // boundary: seconds
        Assert.Equal(10_000_000_001L, CodexTimestamps.CodexTimestampInstant(N(10_000_000_001)));     // milliseconds
        Assert.Equal(0L, CodexTimestamps.CodexTimestampInstant(N(0)));
        Assert.Null(CodexTimestamps.CodexTimestampInstant(N(ulong.MaxValue)));                       // > i64::MAX
        Assert.Null(CodexTimestamps.CodexTimestampInstant(N(9_000_000_000_000_000_000)));            // not an instant
    }

    // timestamp.rs: codex_session_timestamp
    [Fact]
    public void SessionTimestamp()
    {
        Assert.Equal("2026-01-02T00:00:00Z", CodexTimestamps.CodexSessionTimestamp(S(" 2026-01-02T00:00:00Z ")));
        Assert.Equal("not a time", CodexTimestamps.CodexSessionTimestamp(S(" not a time ")));
        Assert.Null(CodexTimestamps.CodexSessionTimestamp(S("   ")));
        Assert.Equal("2026-01-02T00:00:00.000Z", CodexTimestamps.CodexSessionTimestamp(N(1_767_312_000)));
        Assert.Null(CodexTimestamps.CodexSessionTimestamp(N(ulong.MaxValue)));
        Assert.Null(CodexTimestamps.CodexSessionTimestamp(CodexTimestamp.Invalid.Instance));
        Assert.Null(CodexTimestamps.CodexSessionTimestamp(null));
    }

    // timestamp.rs: codex_usage_timestamp
    [Fact]
    public void UsageTimestamp()
    {
        Assert.Equal((1_767_323_045_123L, "2026-01-02T03:04:05.123Z"),
            CodexTimestamps.CodexUsageTimestamp(S(" 2026-01-02T03:04:05.123Z ")));
        Assert.Equal((Jan2Utc, "2026-01-02T00:00:00.000Z"), CodexTimestamps.CodexUsageTimestamp(N(1_767_312_000)));
        Assert.Equal((1_767_312_000_007L, "2026-01-02T00:00:00.007Z"), CodexTimestamps.CodexUsageTimestamp(N(1_767_312_000_007)));
        Assert.Null(CodexTimestamps.CodexUsageTimestamp(S("junk")));
        Assert.Null(CodexTimestamps.CodexUsageTimestamp(CodexTimestamp.Invalid.Instance));
        Assert.Null(CodexTimestamps.CodexUsageTimestamp(null));
    }

    // timestamp.rs: codex_timestamp_from_result -- timestamp, created_at, createdAt, then data/result/response
    [Fact]
    public void TimestampFromResultFallbackOrder()
    {
        long T(string line) => CodexTimestamps.CodexTimestampFromResult(CodexLogEntry.Parse(System.Text.Encoding.UTF8.GetBytes(line))!) ?? -1;
        Assert.Equal(Jan2Utc, T("""{"timestamp":"2026-01-02T00:00:00Z","created_at":5}"""));
        // an unparsable timestamp falls through to the next candidate
        Assert.Equal(5_000, T("""{"timestamp":"junk","created_at":5}"""));
        Assert.Equal(6_000, T("""{"timestamp":true,"createdAt":6}"""));
        Assert.Equal(7_000, T("""{"data":{"created_at":7},"result":{"timestamp":8}}"""));
        Assert.Equal(8_000, T("""{"data":{"timestamp":"junk"},"result":{"timestamp":8},"response":{"timestamp":9}}"""));
        Assert.Equal(9_000, T("""{"response":{"createdAt":9}}"""));
        Assert.Equal(-1, T("""{"response":{"model":"x"}}"""));
    }
}
