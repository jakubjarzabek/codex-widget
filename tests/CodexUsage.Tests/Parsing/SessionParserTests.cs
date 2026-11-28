using System.Text;
using System.Text.Json.Nodes;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Tests.TestSupport;

namespace CodexUsage.Tests.Parsing;

// Ports of adapters/codex/src/parser/tests.rs
public class SessionParserTests
{
    private static JsonObject Obj(params (string Key, JsonNode? Value)[] fields)
    {
        var obj = new JsonObject();
        foreach (var (key, value) in fields)
        {
            obj[key] = value;
        }
        return obj;
    }

    private static JsonNode? Num(ulong value) => JsonValue.Create(value);

    private static byte[] B(string text) => Encoding.UTF8.GetBytes(text);

    private static List<CodexTokenUsageEvent> Events(string content, string file = "session.jsonl")
    {
        using var fixture = CodexFixtures.FsFixture((file, content));
        return CodexFixtures.RolloutEvents(fixture.Root);
    }

    [Fact]
    public void UsageWithOnlyATotalIsEmptyInEveryRecordKind()
    {
        Func<JsonNode> totalOnly = () => Obj(("total_tokens", Num(50)));
        var records = new[]
        {
            Obj(
                ("timestamp", "2026-01-02T00:00:00Z"),
                ("type", "event_msg"),
                ("payload", Obj(
                    ("type", "token_count"),
                    ("info", Obj(("model", "gpt-5"), ("last_token_usage", totalOnly())))))),
            Obj(
                ("timestamp", "2026-01-02T00:00:00Z"),
                ("type", "turn.completed"),
                ("usage", totalOnly())),
        };
        foreach (var record in records)
        {
            var json = CodexFixtures.ToJson(record);
            Assert.True(Events(json).Count == 0, json);
        }
        var lines = new[]
        {
            Obj(("type", "turn_context"), ("payload", Obj(("model", "gpt-5")))),
            Obj(
                ("timestamp", "2026-01-02T00:00:00Z"),
                ("type", "token_usage_record"),
                ("payload", Obj(("response_id", "response-1"), ("usage", totalOnly())))),
            Obj(("type", "compacted"), ("payload", Obj(("compaction_response_id", "response-1")))),
        };
        Assert.Empty(Events(string.Join("\n", lines.Select(CodexFixtures.ToJson))));
    }

    [Theory]
    [InlineData("standard", CodexServiceTier.Standard)]
    [InlineData("default", CodexServiceTier.Standard)]
    [InlineData("priority", CodexServiceTier.Fast)]
    [InlineData("fast", CodexServiceTier.Fast)]
    [InlineData("flex", CodexServiceTier.Flex)]
    [InlineData("ultrafast", CodexServiceTier.Ultrafast)]
    public void MapsRecordedServiceTierSpellings(string value, CodexServiceTier expected)
    {
        Assert.Equal(expected, CodexServiceTiers.FromCodexName(value));
    }

    [Fact]
    public void MapsEmptyServiceTierToNone()
    {
        Assert.Null(CodexServiceTiers.FromCodexName(""));
    }

    [Fact]
    public void RecognizesThreadSettingsAppliedAsSessionLine()
    {
        foreach (var line in new[]
        {
            """{"type":"event_msg","payload":{"type":"thread_settings_applied","thread_settings":{"service_tier":"priority"}}}""",
            """{ "type": "event_msg", "payload": { "type": "thread_settings_applied", "thread_settings": { "service_tier": "default" } } }""",
        })
        {
            Assert.Equal(CodexLineKind.Session, SessionParser.CodexLineUsageKind(B(line)));
        }
    }

    [Fact]
    public void LoadsLargeSpacedTokenCountsWithCompactPayloadTypes()
    {
        var line = CodexFixtures.ToJson(Obj(
                ("timestamp", "2026-09-01T00:00:01Z"),
                ("type", "event_msg"),
                ("payload", Obj(
                    ("type", "token_count"),
                    ("info", Obj(("last_token_usage", Obj(("input_tokens", Num(100)), ("output_tokens", Num(20)))))),
                    ("padding", new string('x', 70 * 1024))))))
            .Replace("\"type\":\"event_msg\"", "\"type\" : \"event_msg\"");

        var events = Events(string.Join("\n", new[]
        {
            """{"type":"turn_context","payload":{"model":"gpt-5-mini"}}""",
            line,
        }));

        Assert.Single(events);
        Assert.Equal(120UL, events[0].TotalTokens);
    }

    [Fact]
    public void LoadsHeadlessUsageWithNestedSessionTypeNames()
    {
        foreach (var (entryType, padding) in new (string?, int)[]
        {
            ("result", 70 * 1024),
            (null, 70 * 1024),
            ("result", 0),
        })
        {
            var record = Obj(
                ("timestamp", "2026-09-01T00:00:01Z"),
                ("model", "gpt-5-mini"),
                ("usage", Obj(("input_tokens", Num(100)), ("output_tokens", Num(20)))),
                ("data", Obj(
                    ("type", "event_msg"),
                    ("nested", Obj(("type", "token_count"))),
                    ("padding", new string('x', padding)))));
            if (entryType is not null)
            {
                record["type"] = entryType;
            }
            var line = CodexFixtures.ToJson(record)
                .Replace("\"type\":\"event_msg\"", "\"type\" : \"event_msg\"")
                .Replace("\"type\":\"token_count\"", "\"type\" : \"token_count\"");

            var events = Events(line, "headless.jsonl");

            Assert.Single(events);
            Assert.Equal(100UL, events[0].InputTokens);
            Assert.Equal(20UL, events[0].OutputTokens);
            Assert.Equal(120UL, events[0].TotalTokens);
        }
    }

    [Fact]
    public void LoadsHeadlessCreatedAtAfterSessionCandidateDecodeFails()
    {
        foreach (Func<JsonNode> timestamp in new Func<JsonNode>[]
        {
            () => JsonValue.Create(false),
            () => Obj(("SECRET_CANARY", JsonValue.Create(true))),
        })
        {
            var record = Obj(
                ("type", "result"),
                ("timestamp", timestamp()),
                ("created_at", "2026-09-01T00:00:01Z"),
                ("model", "gpt-5-mini"),
                ("usage", Obj(("input_tokens", Num(100)), ("output_tokens", Num(20)))),
                ("data", Obj(
                    ("type", "event_msg"),
                    ("nested", Obj(("type", "token_count"))),
                    ("padding", new string('x', 70 * 1024)))));
            var line = CodexFixtures.ToJson(record)
                .Replace("\"type\":\"event_msg\"", "\"type\" : \"event_msg\"")
                .Replace("\"type\":\"token_count\"", "\"type\" : \"token_count\"");

            var events = Events(line, "headless.jsonl");

            Assert.Single(events);
            Assert.Equal("2026-09-01T00:00:01.000Z", events[0].LastActivity);
            Assert.Equal(100UL, events[0].InputTokens);
            Assert.Equal(20UL, events[0].OutputTokens);
            Assert.Equal(120UL, events[0].TotalTokens);
        }
    }

    [Fact]
    public void HeadlessDecoderRecoversMalformedOptionalFieldsAndUsage()
    {
        foreach (var line in new[]
        {
            """{"timestamp":false,"created_at":"2026-09-01T00:00:01Z","model":{},"model_name":"gpt-5-mini","usage":{"input_tokens":10,"output_tokens":2}}""",
            """{"timestamp":[],"metadata":{"model":false},"data":{"model_name":"gpt-5-mini","createdAt":1788220801000,"usage":{"input_tokens":10,"output_tokens":2}}}""",
            """{"usage":{"input_tokens":[]},"response":{"usage":{"input_tokens":10,"output_tokens":2}}}""",
            """{"usage":{"input_tokens":{}},"result":{"usage":{"input_tokens":10,"output_tokens":2}}}""",
            """{"payload":{"info":{"last_token_usage":{"input_tokens":{}}}},"usage":{"input_tokens":10,"output_tokens":2}}""",
            """{"metadata":{"model":[]},"response":{"metadata":{"model":{}},"usage":{"input_tokens":10,"output_tokens":2}}}""",
        })
        {
            var typed = CodexLogEntry.Parse(B(line));
            Assert.NotNull(typed);
            var usage = UsageNormalize.NormalizeHeadlessCodexUsage(typed);
            Assert.False(usage.IsErr);
            Assert.Equal(10UL, usage.Usage!.Value.InputTokens);
            Assert.Equal(2UL, usage.Usage!.Value.OutputTokens);
            var events = Events(line, "headless.jsonl");
            Assert.True(events.Count == 1, line);
            Assert.True(events[0].InputTokens == 10, line);
            Assert.True(events[0].OutputTokens == 2, line);
        }
    }

    [Fact]
    public void HeadlessDecoderKeepsTheLastDuplicateField()
    {
        foreach (var line in new[]
        {
            """{"model":"old","model":"gpt-5-mini","usage":{"input_tokens":999},"usage":{"input_tokens":10,"output_tokens":2}}""",
            """{"data":{"model":"old","model":"gpt-5-mini","usage":{"input_tokens":999,"input_tokens":10,"output_tokens":2}}}""",
            """{"data":{"usage":{"input_tokens":999}},"data":{"model":"gpt-5-mini","usage":{"input_tokens":10,"output_tokens":2}}}""",
        })
        {
            var typed = CodexLogEntry.Parse(B(line));
            Assert.NotNull(typed);
            Assert.Equal("gpt-5-mini", ModelResolve.CodexModelFromResult(typed));
            Assert.Equal(10UL, UsageNormalize.NormalizeHeadlessCodexUsage(typed).Usage!.Value.InputTokens);
            var events = Events(line, "headless.jsonl");
            Assert.Single(events);
            Assert.Equal("gpt-5-mini", events[0].Model);
            Assert.Equal(10UL, events[0].InputTokens);
        }
    }

    [Fact]
    public void SessionUsageIgnoresUnrelatedHeadlessFields()
    {
        var events = Events("""{"type":"event_msg","timestamp":"2026-01-02T00:00:00Z","model":{},"created_at":false,"data":{"model":[]},"payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":10,"output_tokens":2}}}}""");
        Assert.Single(events);
        Assert.Equal(10UL, events[0].InputTokens);
        Assert.Equal("gpt-5", events[0].Model);
    }

    [Fact]
    public void RecognizesCompactionUsageLinesWithJsonWhitespace()
    {
        foreach (var line in new[]
        {
            """{"type":"token_usage_record","payload":{}}""",
            """{ "type" : "token_usage_record", "payload" : {} }""",
            """{ "type" : "compacted", "payload" : {} }""",
        })
        {
            Assert.Equal(CodexLineKind.Session, SessionParser.CodexLineUsageKind(B(line)));
        }
    }

    [Fact]
    public void CountsOnlyUsageRecordsLinkedToCompactionEvents()
    {
        string TokenCount(string timestamp) => CodexFixtures.ToJson(Obj(
            ("timestamp", timestamp),
            ("type", "event_msg"),
            ("payload", Obj(
                ("type", "token_count"),
                ("info", Obj(("total_token_usage", Obj(
                    ("input_tokens", Num(100)),
                    ("cached_input_tokens", Num(80)),
                    ("output_tokens", Num(20)),
                    ("reasoning_output_tokens", Num(0)),
                    ("total_tokens", Num(120))))))))));
        string TokenUsageRecord(string timestamp, string responseId, ulong inputTokens) => CodexFixtures.ToJson(Obj(
            ("timestamp", timestamp),
            ("type", "token_usage_record"),
            ("payload", Obj(
                ("response_id", responseId),
                ("usage", Obj(
                    ("input_tokens", Num(inputTokens)),
                    ("cached_input_tokens", Num(inputTokens - 20)),
                    ("output_tokens", Num(20)),
                    ("reasoning_output_tokens", Num(0)),
                    ("total_tokens", Num(inputTokens + 20))))))));
        string Compacted(string timestamp, string responseId) => CodexFixtures.ToJson(Obj(
            ("timestamp", timestamp),
            ("type", "compacted"),
            ("payload", Obj(("compaction_response_id", responseId)))));

        var events = Events(string.Join("\n", new[]
        {
            CodexFixtures.ToJson(Obj(
                ("timestamp", "2026-09-01T00:00:00.000Z"),
                ("type", "turn_context"),
                ("payload", Obj(("model", "gpt-reserve"))))),
            TokenCount("2026-09-01T00:00:01.000Z"),
            TokenUsageRecord("2026-09-01T00:00:02.000Z", "compact-before", 300),
            Compacted("2026-09-01T00:00:03.000Z", "compact-before"),
            Compacted("2026-09-01T00:00:04.000Z", "compact-before"),
            Compacted("2026-09-01T00:00:05.000Z", "compact-after"),
            TokenUsageRecord("2026-09-01T00:00:06.000Z", "compact-after", 200),
            TokenUsageRecord("2026-09-01T00:00:07.000Z", "not-a-compaction", 500),
            TokenCount("2026-09-01T00:00:08.000Z"),
        }));

        Assert.Equal(3, events.Count);
        var compactedUsages = events.Where(e => e.InputTokens > 100).ToList();
        Assert.Equal(2, compactedUsages.Count);
        Assert.Equal(300UL, compactedUsages[0].InputTokens);
        Assert.Equal(280UL, compactedUsages[0].CachedInputTokens);
        Assert.Equal(20UL, compactedUsages[0].OutputTokens);
        Assert.Equal(320UL, compactedUsages[0].TotalTokens);
        Assert.Equal("gpt-reserve", compactedUsages[0].Model);
        Assert.True(compactedUsages[0].IsFallbackModel);
        Assert.Equal(200UL, compactedUsages[1].InputTokens);
    }

    [Fact]
    public void UsageRecordModelsDoNotReplaceTheActiveTurnModel()
    {
        foreach (var marker in new[]
        {
            """{"type":"compacted","payload":{"compaction_response_id":"response-1"}}""",
            """{"type":"compacted","payload":{"compaction_response_id":"different-response"}}""",
        })
        {
            var events = Events(string.Join("\n", new[]
            {
                """{"type":"turn_context","payload":{"model":"gpt-5"}}""",
                """{"timestamp":"2026-09-01T00:00:01Z","type":"token_usage_record","payload":{"response_id":"response-1","model":"gpt-5-mini","usage":{"input_tokens":300,"output_tokens":30}}}""",
                marker,
                """{"timestamp":"2026-09-01T00:00:02Z","type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":100,"output_tokens":20}}}}""",
            }));
            Assert.Equal("gpt-5", events[^1].Model);
            Assert.False(events[^1].IsFallbackModel);
        }
    }

    [Fact]
    public void RecognizesSpacedCompactionTypesWithCompactNestedTypes()
    {
        foreach (var line in new[]
        {
            """{"type" : "token_usage_record","payload":{"type":"request"}}""",
            """{"type" : "compacted","payload":{"type":"summary"}}""",
        })
        {
            Assert.Equal(CodexLineKind.Session, SessionParser.CodexLineUsageKind(B(line)));
        }
    }

    [Fact]
    public void HeadlessUsageFieldSearchMatchesThePreviousImplementation()
    {
        var markers = new[]
        {
            B("\"usage\":"),
            B("\"input_tokens\":"),
            B("\"prompt_tokens\":"),
        };
        var fragments = new[]
        {
            B("\"usage\":"),
            B("\"input_tokens\":"),
            B("\"prompt_tokens\":"),
            B("\"usage\" :"),
            B("\"cached_input_tokens\":"),
            B("\"my_usage\":"),
            B("\"usage_details\":"),
            B("\\\"usage\\\":"),
            B("\\\\u0061"),
            B("\\u0061"),
            B(""),
            B(":"),
            B("{"),
            B("}"),
            B("\\"),
            B("\\\\"),
            B(" "),
        };
        ulong state = 0xbb67_ae85_84ca_a73bUL;
        int Next(int bound)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            return (int)(state % (ulong)bound);
        }
        for (int iteration = 0; iteration < 50_000; iteration++)
        {
            var line = new List<byte>();
            int count = Next(32);
            for (int i = 0; i < count; i++)
            {
                line.AddRange(fragments[Next(fragments.Length)]);
            }
            var bytes = line.ToArray();
            bool expected = markers.Any(marker => bytes.AsSpan().IndexOf(marker) >= 0);
            Assert.True(
                SessionParser.HasHeadlessUsageField(bytes) == expected,
                Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public void RecognizesHeadlessUsageFieldsOnlyAsWholeKeys()
    {
        foreach (var line in new[]
        {
            """{"type":"turn.completed","usage":{"input_tokens":1}}""",
            """{"stats":{"input_tokens":1}}""",
            """{"x":1,"prompt_tokens":2}""",
            "{\"type\":\"turn.completed\",\"us\\u0061ge\":{\"input_tokens\":1}}",
        })
        {
            Assert.Equal(CodexLineKind.Headless, SessionParser.CodexLineUsageKind(B(line)));
        }
        foreach (var line in new[]
        {
            """{"usage" :{"input_tokens" :1}}""",
            """{"text":"\"usage\":1","cached_input_tokens":1}""",
            """{"my_usage":1,"prompt_tokens_details":{}}""",
        })
        {
            Assert.Null(SessionParser.CodexLineUsageKind(B(line)));
        }
    }

    [Fact]
    public void RecognizesUsageLinesWhoseMarkersAreSpelledWithEscapes()
    {
        foreach (var line in new[]
        {
            "{\"type\":\"turn\\u005fcontext\",\"payload\":{}}",
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token\\u005fcount\"}}",
            "{\"type\":\"compact\\u0065d\",\"payload\":{}}",
            "{\"type\":\"turn.completed\",\"us\\u0061ge\":{\"output_tokens\":1}}",
        })
        {
            Assert.Equal(CodexLineKind.Escaped, SessionParser.CodexLineUsageKind(B(line)));
        }
        Assert.Null(SessionParser.CodexLineUsageKind(
            B("""{"type":"response_item","payload":{"text":"a\nb \u001b[1m"}}""")));
    }

    [Fact]
    public void LoadsTokenCountsWhoseTypesAreSpelledWithEscapes()
    {
        var events = Events(string.Join("\n", new[]
        {
            "{\"type\":\"turn\\u005fcontext\",\"payload\":{\"model\":\"gpt-5-mini\"}}",
            "{\"timestamp\":\"2026-09-01T00:00:01Z\",\"type\":\"event\\u005fmsg\",\"payload\":{\"type\":\"token\\u005fcount\",\"info\":{\"total_token_usage\":{\"input_tokens\":100,\"output_tokens\":20}}}}",
        }));
        Assert.Single(events);
        Assert.Equal(120UL, events[0].TotalTokens);
        Assert.Equal("gpt-5-mini", events[0].Model);
    }

    [Fact]
    public void LoadsTokenCountsWithSpacesAfterTypeColons()
    {
        var events = Events(string.Join("\n", new[]
        {
            """{"type": "turn_context", "payload": {"model": "gpt-5-mini"}}""",
            """{"timestamp": "2026-09-01T00:00:01Z", "type": "event_msg", "payload": {"type": "token_count", "info": {"total_token_usage": {"input_tokens": 100, "output_tokens": 20}}}}""",
        }));
        Assert.Single(events);
        Assert.Equal(120UL, events[0].TotalTokens);
        Assert.Equal("gpt-5-mini", events[0].Model);
    }

    [Fact]
    public void CountsCompactionUsageWithoutChangingCumulativeBaseline()
    {
        var events = Events(string.Join("\n", new[]
        {
            """{"type":"turn_context","payload":{"model":"gpt-5"}}""",
            """{"timestamp":"2026-09-01T00:00:01Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":100,"output_tokens":20}}}}""",
            """{"timestamp":"2026-09-01T00:00:02Z","type":"token_usage_record","payload":{"response_id":"compaction-1","usage":{"input_tokens":300,"cached_input_tokens":200,"output_tokens":30}}}""",
            """{"timestamp":"2026-09-01T00:00:03Z","type":"compacted","payload":{"compaction_response_id":"compaction-1"}}""",
            """{"timestamp":"2026-09-01T00:00:04Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":150,"output_tokens":30}}}}""",
        }));

        Assert.Equal(3, events.Count);
        Assert.Equal(new ulong[] { 120, 330, 60 }, events.Select(e => e.TotalTokens).ToArray());
        Assert.Equal(200UL, events[1].CachedInputTokens);
        Assert.Equal("gpt-5", events[1].Model);
        Assert.True(events[1].IsFallbackModel);
    }
}
