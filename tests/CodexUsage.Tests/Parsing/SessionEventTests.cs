using System.Text;
using System.Text.Json.Nodes;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Tests.Paths;
using CodexUsage.Tests.TestSupport;
using ZstdSharp;

namespace CodexUsage.Tests.Parsing;

// Ports of the event-asserting tests of adapters/codex/src/parser/diagnostic_tests.rs.
// Diagnostics assertions (skip counts, warnings) are dropped; the event assertions are kept verbatim.
public class SessionEventTests
{
    private static List<CodexTokenUsageEvent> SessionEvents(params string[] lines)
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("session.jsonl", string.Join("\n", lines));
        var events = new List<CodexTokenUsageEvent>();
        SessionParser.VisitCodexSessionFileWithDiagnostics(fixture.Root, path, null, events.Add);
        return events;
    }

    private static JsonObject Obj(params (string Key, JsonNode? Value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in fields)
        {
            obj[key] = value;
        }
        return obj;
    }

    [Fact]
    public void ARolloutRemovedAfterDiscoveryIsReadAsAbsent()
    {
        using var fixture = new TempDir();
        var path = fixture.PathOf("session.jsonl");
        var events = new List<CodexTokenUsageEvent>();

        SessionParser.VisitCodexSessionFileWithDiagnostics(fixture.Root, path, null, events.Add);

        Assert.Empty(events);
        Assert.Null(SessionParser.VisitCodexSessionFileWithMetadata(fixture.Root, path, null, events.Add));
    }

    private const string ROLLOUT_CUT_SHORT =
        """{"timestamp":"2026-09-01T00:00:01Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":100,"output_tokens":20}}}}"""
        + "\n"
        + """{"type":"event_msg","payload":{"type":"token_count","info":{"total_tok""";

    private static int VisitRolloutCutShort(Action<string> onEvent)
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("session.jsonl", ROLLOUT_CUT_SHORT);
        int events = 0;
        SessionParser.VisitCodexSessionFileWithDiagnostics(fixture.Root, path, null, _ =>
        {
            events++;
            onEvent(path);
        });
        return events;
    }

    [Fact]
    public void ARolloutLineCutShortWhileTheRolloutGrowsIsNotASkip()
    {
        int events = VisitRolloutCutShort(path =>
        {
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            stream.Write("al"u8);
        });

        Assert.Equal(1, events);
    }

    [Fact]
    public void ARolloutLineLeftCutShortIsASkip()
    {
        Assert.Equal(1, VisitRolloutCutShort(_ => { }));
    }

    private const string USAGE_LINE =
        """{"timestamp":"2026-09-01T00:00:01Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":100,"output_tokens":20}}}}""";
    private const string MODIFIED = "2026-09-01T00:00:00Z";

    private static string TornCompressedRollout(TempDir fixture, bool completeFrame)
    {
        var usageLine = Encoding.UTF8.GetBytes(USAGE_LINE + "\n");
        var compressed = new List<byte>();
        if (completeFrame)
        {
            compressed.AddRange(new Compressor(3).Wrap(usageLine).ToArray());
        }
        var torn = new Compressor(3).Wrap(usageLine).ToArray();
        compressed.AddRange(torn.Take(torn.Length / 2));
        var path = fixture.WriteFile("session.jsonl.zst", compressed.ToArray());
        CodexFixtures.SetFileModified(path, DateUtils.ParseTsTimestamp(MODIFIED)!.Value);
        return path;
    }

    private static ulong VisitTornCompressedRollout(bool completeFrame)
    {
        using var fixture = new TempDir();
        var path = TornCompressedRollout(fixture, completeFrame);
        ulong tokens = 0;
        SessionParser.VisitCodexSessionFileWithDiagnostics(fixture.Root, path, null, e => tokens += e.TotalTokens);
        return tokens;
    }

    [Fact]
    public void ACompressedRolloutLeftCutInsideAFrameKeepsEarlierUsageAsInvalidData()
    {
        Assert.Equal(120UL, VisitTornCompressedRollout(true));
    }

    [Fact]
    public void ACompressedRolloutLeftCutInsideItsFirstFrameIsInvalidData()
    {
        Assert.Equal(0UL, VisitTornCompressedRollout(false));
    }

    [Fact]
    public void NonusageAndSuppressedSessionRecordsStayQuiet()
    {
        var events = SessionEvents(
            """{"type":"turn_context","timestamp":{},"payload":{"model":"SECRET_CANARY"}}""",
            """{"type":"event_msg","payload":{"type":"token_count","info":null}}""",
            """{"type":"event_msg","timestamp":"2026-01-02T00:00:00Z","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":0}}}}""");
        Assert.Empty(events);
    }

    [Fact]
    public void MalformedDescriptiveSessionFieldsKeepTheUsage()
    {
        var events = SessionEvents(
            """{"type":"turn_context","timestamp":{},"payload":{"model":"gpt-5.4","metadata":[]}}""",
            """{"type":"event_msg","timestamp":"2026-01-02T00:00:00Z","payload":{"type":"token_count","model":{},"model_name":7,"metadata":"x","info":{"model":[],"last_token_usage":{"input_tokens":10,"output_tokens":2},"total_token_usage":{"input_tokens":10,"output_tokens":2}}}}""",
            """{"type":"event_msg","timestamp":"2026-01-02T00:00:01Z","payload":{"type":"thread_settings_applied","thread_settings":"fast"}}""");
        Assert.Single(events);
        Assert.Equal((10UL, 2UL), (events[0].InputTokens, events[0].OutputTokens));
        Assert.Equal("gpt-5.4", events[0].Model);
    }

    [Fact]
    public void SessionUsageObjectsKeepTheLastValueOfARepeatedKey()
    {
        var events = SessionEvents(
            """{"type":"event_msg","timestamp":"2026-01-02T00:00:00Z","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":999,"input_tokens":10,"output_tokens":2}}}}""",
            """{"type":"token_usage_record","timestamp":"2026-01-02T00:00:01Z","payload":{"response_id":"r","usage":{"input_tokens":999,"input_tokens":20,"output_tokens":3}}}""",
            """{"type":"compacted","timestamp":"2026-01-02T00:00:02Z","payload":{"compaction_response_id":"r"}}""");
        Assert.Equal(
            new[] { (10UL, 2UL), (20UL, 3UL) },
            events.Select(e => (e.InputTokens, e.OutputTokens)).ToArray());
    }

    [Fact]
    public void AMalformedUsageFieldIsNamedByItsStaticKeyPath()
    {
        var events = SessionEvents(
            """{"type":"event_msg","timestamp":"2026-01-02T00:00:00Z","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":{"x":"SECRET_CANARY"}}}}}""",
            """{"type":"event_msg","timestamp":{"x":"SECRET_CANARY"},"payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":10}}}}""",
            """{"type":"token_usage_record","timestamp":"2026-01-02T00:00:01Z","payload":{"response_id":"r","usage":{"input_tokens":10},"thread_token_usage":{"input_tokens":[]}}}""");
        Assert.Empty(events);
    }

    [Fact]
    public void ADamagedFieldNeverHidesTheCumulativeTotalFromTheNextDelta()
    {
        var pointers = new[]
        {
            "/timestamp", "/created_at", "/createdAt", "/model", "/model_name", "/metadata", "/usage", "/data",
            "/result", "/response", "/payload/model", "/payload/model_name", "/payload/metadata", "/payload/usage",
            "/payload/thread_token_usage", "/payload/thread_settings", "/payload/response_id",
            "/payload/compaction_response_id", "/payload/info/model", "/payload/info/model_name",
            "/payload/info/metadata", "/payload/info/last_token_usage",
        };
        Func<JsonNode?>[] damagedValues =
        {
            () => null,
            () => JsonValue.Create(true),
            () => JsonValue.Create(-1),
            () => JsonValue.Create(1.5),
            () => JsonValue.Create("SECRET_CANARY"),
            () => new JsonArray(),
            () => new JsonArray(Obj(("input_tokens", JsonValue.Create(1)))),
            () => new JsonObject(),
            () => Obj(("input_tokens", Obj(("SECRET_CANARY", JsonValue.Create(true))))),
        };
        JsonObject Total(string timestamp, ulong inputTokens) => Obj(
            ("timestamp", timestamp),
            ("type", "event_msg"),
            ("payload", Obj(
                ("type", "token_count"),
                ("info", Obj(("total_token_usage", Obj(
                    ("input_tokens", JsonValue.Create(inputTokens)),
                    ("output_tokens", JsonValue.Create(1)))))))));

        foreach (var pointer in pointers)
        {
            foreach (var damagedValue in damagedValues)
            {
                var damaged = Total("2026-01-02T00:00:01Z", 110);
                int split = pointer.LastIndexOf('/');
                var parentPath = pointer[..split];
                var key = pointer[(split + 1)..];
                JsonObject target = damaged;
                foreach (var segment in parentPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    target = target[segment]!.AsObject();
                }
                target[key] = damagedValue();
                var lines = new[]
                {
                    CodexFixtures.ToJson(Total("2026-01-02T00:00:00Z", 10)),
                    CodexFixtures.ToJson(damaged),
                    CodexFixtures.ToJson(Total("2026-01-02T00:00:02Z", 115)),
                };
                var events = SessionEvents(lines);
                Assert.True(
                    events.Count > 0 && events[^1].InputTokens == 5,
                    $"{pointer} = {CodexFixtures.ToJson(damaged)}");
            }
        }
    }

    [Fact]
    public void NumericTimestampsBeyondTheSupportedRangeDoNotDateUsage()
    {
        var events = SessionEvents(
            """{"type":"event_msg","timestamp":1767312000000000,"payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":10,"output_tokens":2}}}}""");
        Assert.Empty(events);

        events = SessionEvents(
            """{"type":"turn.completed","timestamp":1767312000000000,"created_at":"2026-01-02T00:00:00Z","usage":{"input_tokens":10,"output_tokens":2}}""");
        Assert.Single(events);
        Assert.Equal(DateUtils.ParseTsTimestamp("2026-01-02T00:00:00Z")!.Value, events[0].Timestamp);
    }

    [Fact]
    public void AttributesARecordOnlyToTheSnapshotThatFollowsIt()
    {
        JsonObject Usage(ulong inputTokens) => Obj(
            ("input_tokens", JsonValue.Create(inputTokens)),
            ("cached_input_tokens", JsonValue.Create(0)),
            ("output_tokens", JsonValue.Create(1)),
            ("total_tokens", JsonValue.Create(inputTokens + 1)));
        string TokenCount(string timestamp, ulong last, ulong total) => CodexFixtures.ToJson(Obj(
            ("timestamp", timestamp),
            ("type", "event_msg"),
            ("payload", Obj(
                ("type", "token_count"),
                ("info", Obj(
                    ("model", "gpt-5.2"),
                    ("last_token_usage", Usage(last)),
                    ("total_token_usage", Usage(total))))))));
        using var fixture = CodexFixtures.FsFixture(("session.jsonl", string.Join("\n", new[]
        {
            CodexFixtures.ToJson(Obj(
                ("timestamp", "2026-11-01T09:00:00.000Z"),
                ("type", "token_usage_record"),
                ("payload", Obj(("response_id", "resp_unmatched"), ("usage", Usage(10)))))),
            TokenCount("2026-11-01T09:00:01.000Z", 20, 20),
            TokenCount("2026-11-01T09:00:02.000Z", 10, 30),
        })));

        var events = CodexFixtures.RolloutEvents(fixture.Root);

        Assert.Equal(
            new (ulong, string?)[] { (20, null), (10, null) },
            events.Select(e => (e.InputTokens, e.RecordResponseId)).ToArray());
    }
}
