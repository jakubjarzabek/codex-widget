using System.Text;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Replay;
using CodexUsage.Tests.Paths;

namespace CodexUsage.Tests.Parsing;

// replay.rs metadata tests (ports) plus end-to-end checks of the parser entry points.
public class SessionParserBehaviorTests
{
    private static byte[] B(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public void MetadataKeepsASpawnParentWhenOptionalFieldsAreMalformed()
    {
        var metadata = SessionMetadata.SessionMetadataFromLine("session.jsonl", B("""
            {
            "type": "session_meta",
            "timestamp": 1767312000,
            "payload": {
                "id": false,
                "forked_from_id": [],
                "source": {"subagent": {"thread_spawn": {"parent_thread_id": "parent"}}},
                "base_instructions": {"irrelevant": null}
            }
        }
        """));
        Assert.True(metadata.IsFork());
        Assert.Equal("parent", metadata.ParentId);
        Assert.Null(metadata.SessionId);
        Assert.True(metadata.Spawned);
        Assert.Equal(1_767_312_000_000L, metadata.Timestamp);
    }

    [Fact]
    public void MetadataUsesTheLastDuplicateIdentity()
    {
        var metadata = SessionMetadata.SessionMetadataFromLine("session.jsonl", B("""
            {
            "type": "session_meta",
            "payload": {"id": "first", "id": "last", "forked_from_id": "old", "forked_from_id": "parent"}
        }
        """));
        Assert.Equal("last", metadata.SessionId);
        Assert.Equal("parent", metadata.ParentId);
    }

    private const string Usage1 =
        """{"timestamp":"2026-09-19T12:00:01Z","type":"event_msg","payload":{"type":"token_count","info":{"model":"gpt-5","last_token_usage":{"input_tokens":100,"output_tokens":50,"total_tokens":150}}}}""";
    private const string Usage2 =
        """{"timestamp":"2026-09-19T12:02:00Z","type":"event_msg","payload":{"type":"token_count","info":{"model":"gpt-5","last_token_usage":{"input_tokens":100,"output_tokens":50,"total_tokens":150}}}}""";

    [Fact]
    public void ServiceTierIsKeptWhenTheKeyIsMissingAndClearedWhenUnknown()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("session.jsonl", string.Join("\n", new[]
        {
            """{"type":"event_msg","timestamp":"2026-09-19T12:00:00Z","payload":{"type":"thread_settings_applied","thread_settings":{"service_tier":"priority"}}}""",
            Usage1,
            """{"type":"event_msg","timestamp":"2026-09-19T12:00:02Z","payload":{"type":"thread_settings_applied","thread_settings":{}}}""",
            Usage1,
            """{"type":"event_msg","timestamp":"2026-09-19T12:00:03Z","payload":{"type":"thread_settings_applied","thread_settings":{"service_tier":"bogus"}}}""",
            Usage1,
        }));
        var events = new List<CodexTokenUsageEvent>();
        SessionParser.VisitCodexSessionFileWithDiagnostics(dir.Root, path, null, events.Add);
        Assert.Equal(
            new CodexServiceTier?[] { CodexServiceTier.Fast, CodexServiceTier.Fast, null },
            events.Select(e => e.ServiceTier).ToArray());
    }

    [Fact]
    public void SessionIdIsTheRelativePathWithoutExtensions()
    {
        using var dir = new TempDir();
        Assert.Equal("2026/09/rollout-x", SessionParser.CodexSessionId(dir.Root, dir.PathOf("2026/09/rollout-x.jsonl")));
        Assert.Equal("2026/09/rollout-x", SessionParser.CodexSessionId(dir.Root, dir.PathOf("2026/09/rollout-x.jsonl.zst")));
        Assert.Equal("a.b", SessionParser.CodexSessionId(dir.Root, dir.PathOf("a.b.jsonl")));
        Assert.Equal("unknown", SessionParser.CodexSessionId(dir.Root, dir.Root));
    }

    [Fact]
    public void VisitUnlessForkStopsAtAForkedFirstLine()
    {
        using var dir = new TempDir();
        var fork = dir.WriteFile("fork.jsonl", string.Join("\n", new[]
        {
            """{"type":"session_meta","timestamp":"2026-09-19T12:00:00Z","payload":{"id":"child","forked_from_id":"parent"}}""",
            Usage1,
        }));
        var plain = dir.WriteFile("plain.jsonl", string.Join("\n", new[]
        {
            """{"type":"session_meta","timestamp":"2026-09-19T12:00:00Z","payload":{"id":"plain"}}""",
            Usage1,
        }));
        var events = new List<CodexTokenUsageEvent>();

        var forkMetadata = SessionParser.VisitCodexSessionFileUnlessFork(dir.Root, fork, events.Add);
        Assert.NotNull(forkMetadata);
        Assert.True(forkMetadata!.IsFork());
        Assert.Equal("parent", forkMetadata.ParentId);
        Assert.Empty(events);

        var plainMetadata = SessionParser.VisitCodexSessionFileUnlessFork(dir.Root, plain, events.Add);
        Assert.NotNull(plainMetadata);
        Assert.False(plainMetadata!.IsFork());
        Assert.Equal("plain", plainMetadata.SessionId);
        Assert.Single(events);

        Assert.Null(SessionParser.VisitCodexSessionFileUnlessFork(dir.Root, dir.PathOf("missing.jsonl"), events.Add));
    }

    [Fact]
    public void ForkReplayDropsTheInheritedParentUsage()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("child.jsonl", string.Join("\n", new[]
        {
            """{"type":"session_meta","timestamp":"2026-09-19T12:00:00Z","payload":{"id":"child","forked_from_id":"parent"}}""",
            Usage1,
            Usage2,
        }));
        var parentUsage = new[] { new CodexRawUsage { InputTokens = 100, OutputTokens = 50, TotalTokens = 150 } };
        var events = new List<CodexTokenUsageEvent>();

        var metadata = SessionParser.VisitCodexSessionFileWithMetadata(
            dir.Root, path, new CodexForkReplay(parentUsage, null, null, false), events.Add);

        Assert.NotNull(metadata);
        Assert.True(metadata!.IsSessionMeta);
        Assert.Single(events);
        Assert.Equal(DateUtils.ParseTsTimestamp("2026-09-19T12:02:00Z")!.Value, events[0].Timestamp);
    }

    [Fact]
    public void CompactionHistoryKeepsOnlyCompactedResponseIds()
    {
        using var dir = new TempDir();
        var path = dir.WriteFile("session.jsonl", string.Join("\n", new[]
        {
            """{"type":"token_usage_record","timestamp":"2026-09-01T00:00:02Z","payload":{"response_id":"r1","usage":{"input_tokens":300,"output_tokens":30}}}""",
            """{"type":"token_usage_record","timestamp":"2026-09-01T00:00:03Z","payload":{"response_id":"r2","usage":{"input_tokens":300,"output_tokens":30}}}""",
            """{"type":"compacted","timestamp":"2026-09-01T00:00:04Z","payload":{"compaction_response_id":"r1"}}""",
        }));
        var history = new Dictionary<string, long?>(StringComparer.Ordinal);
        var events = new List<CodexTokenUsageEvent>();

        SessionParser.VisitCodexSessionFileWithCompactionHistory(dir.Root, path, null, history, events.Add);

        Assert.Single(events);
        Assert.Equal("r1", events[0].ResponseId);
        Assert.Equal(
            new Dictionary<string, long?> { ["r1"] = DateUtils.ParseTsTimestamp("2026-09-01T00:00:02Z") },
            history);
    }

    [Fact]
    public void RolloutIdentityParsesThreadAndRolloutIds()
    {
        const string child = "01a0cc9d-d8d1-8741-ae93-971c986041a1";
        const string replacement = "01a0ddae-e9e2-7852-bfa4-a82da97152b2";
        Assert.Equal(
            (child, replacement),
            SessionMetadata.RolloutIdentity($"rollout-2026-09-19T12-01-00-{child}_{replacement}.jsonl"));
        Assert.Equal((child, child), SessionMetadata.RolloutIdentity($"rollout-2026-09-19T12-01-00-{child}.jsonl.zst"));
        Assert.Null(SessionMetadata.RolloutIdentity($"backup-{child}_{replacement}.jsonl"));
        Assert.Null(SessionMetadata.RolloutIdentity($"rollout-backup-{child}_{replacement}.jsonl"));
    }
}
