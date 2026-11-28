using System.Text.Json.Nodes;
using ReportKind = CodexUsage.Report.ReportKind;
using CodexUsage.Tests.TestSupport;

namespace CodexUsage.Tests.Aggregate;

// Ports of adapters/codex/src/aggregate/tests.rs (the Daily-kind assertions; Session reports are out of scope).
public class AggregateTests
{
    private static string ForkTokenCountLine(string timestamp, ulong last, ulong total) =>
        CodexFixtures.ToJson(new JsonObject
        {
            ["timestamp"] = timestamp,
            ["type"] = "event_msg",
            ["payload"] = new JsonObject
            {
                ["type"] = "token_count",
                ["info"] = new JsonObject
                {
                    ["model"] = "gpt-5.2",
                    ["last_token_usage"] = new JsonObject { ["input_tokens"] = last, ["output_tokens"] = 1, ["total_tokens"] = last + 1 },
                    ["total_token_usage"] = new JsonObject { ["input_tokens"] = total, ["output_tokens"] = 1, ["total_tokens"] = total + 1 },
                },
            },
        });

    private static string SessionMetaLine(string timestamp, string id, string? parent)
    {
        var payload = new JsonObject { ["id"] = id };
        if (parent is not null)
        {
            payload["forked_from_id"] = parent;
        }
        return CodexFixtures.ToJson(new JsonObject { ["timestamp"] = timestamp, ["type"] = "session_meta", ["payload"] = payload });
    }

    private static List<(string, ulong)> InputTokensByPeriod(string dir, ReportKind kind) =>
        CodexFixtures.LoadGroupsFromDirectory(dir, kind).Select(e => (e.Key, e.Value.InputTokens)).ToList();

    private static ulong TotalInput(IEnumerable<CodexUsage.Model.CodexGroup> groups) =>
        groups.Aggregate(0UL, (sum, g) => sum + g.InputTokens);

    private static (string Parent, string Fork) ParentAndForkRequestingAtTheSameInstant() => (
        string.Join("\n",
            SessionMetaLine("2026-05-12T08:00:00.000Z", "parent-xyz", null),
            ForkTokenCountLine("2026-05-12T08:01:00.000Z", 1_000, 1_000),
            ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, 1_100)),
        string.Join("\n",
            SessionMetaLine("2026-05-12T08:30:00.000Z", "fork-abc", "parent-xyz"),
            ForkTokenCountLine("2026-05-12T08:30:00.000Z", 1_000, 1_000),
            ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, 1_100)));

    [Fact]
    public void SkipsReplayedHistoryOfForksReadDuringThePass()
    {
        var parent = string.Join("\n",
            SessionMetaLine("2026-05-12T08:00:00.000Z", "parent-xyz", null),
            ForkTokenCountLine("2026-05-12T08:01:00.000Z", 1_000, 1_000),
            ForkTokenCountLine("2026-05-12T08:02:00.000Z", 500, 1_500));
        var fork = string.Join("\n",
            SessionMetaLine("2026-05-12T08:03:00.000Z", "fork-abc", "parent-xyz"),
            ForkTokenCountLine("2026-05-12T08:03:00.000Z", 1_000, 1_000),
            ForkTokenCountLine("2026-05-12T08:03:00.000Z", 500, 1_500),
            ForkTokenCountLine("2026-05-12T08:04:00.000Z", 100, 1_600));
        using var fixture = CodexFixtures.FsFixture(
            ("codex/sessions/2026/05/12/rollout-2026-05-12T08-00-00-parent-xyz.jsonl", parent),
            ("codex/archived_sessions/rollout-2026-05-12T08-03-00-fork-abc.jsonl", fork),
            ("single/2026/05/12/rollout-2026-05-12T08-00-00-parent-xyz.jsonl", parent),
            ("single/2026/05/12/rollout-2026-05-12T08-03-00-fork-abc.jsonl", fork));
        var sources = new[]
        {
            new CodexUsage.Paths.CodexUsageSource(fixture.PathOf("codex/sessions"), fixture.PathOf("codex")),
            new CodexUsage.Paths.CodexUsageSource(fixture.PathOf("codex/archived_sessions"), fixture.PathOf("codex")),
        };
        // Daily kind: the replayed 1000 + 500 of the fork are skipped: 1500 (parent) + 100 (fork).
        Assert.Equal(1_600UL, TotalInput(CodexFixtures.LoadGroupsFromSources(sources, ReportKind.Daily).Values));
        Assert.Equal(1_600UL, TotalInput(CodexFixtures.LoadGroupsFromDirectory(fixture.PathOf("single"), ReportKind.Daily).Values));
        Assert.Equal(1_600UL, TotalInput(
            CodexFixtures.LoadGroupsFromSources(sources, ReportKind.Daily, since: new DateOnly(2026, 1, 1)).Values));
    }

    [Fact]
    public void CountsAForkAndItsParentRequestingAtTheSameInstantTwice()
    {
        var (parent, fork) = ParentAndForkRequestingAtTheSameInstant();
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/2026/05/12/rollout-2026-05-12T08-00-00-parent-xyz.jsonl", parent),
            ("sessions/2026/05/12/rollout-2026-05-12T08-30-00-fork-abc.jsonl", fork));
        Assert.Equal([("2026-05-12", 1_200UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    [Fact]
    public void CountsACopyWithoutForkMetadataOnce()
    {
        var request = ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, 1_100);
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/a-original.jsonl", SessionMetaLine("2026-05-12T08:00:00.000Z", "original", null) + "\n" + request),
            ("sessions/b-copy.jsonl", SessionMetaLine("2026-05-12T08:00:00.000Z", "copy", null) + "\n" + request));
        Assert.Equal([("2026-05-12", 100UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    [Fact]
    public void CollapsesAParentCopyWhileKeepingTheForkRequest()
    {
        var (parent, fork) = ParentAndForkRequestingAtTheSameInstant();
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/0-copy.jsonl", ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, 1_100)),
            ("sessions/2026/05/12/rollout-2026-05-12T08-00-00-parent-xyz.jsonl", parent),
            ("sessions/2026/05/12/rollout-2026-05-12T08-30-00-fork-abc.jsonl", fork));
        Assert.Equal([("2026-05-12", 1_200UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    private static (string Parent, string Fork) ForkPair(string parent, string fork, ulong prefix)
    {
        var request = ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, prefix + 100);
        return (
            string.Join("\n", SessionMetaLine("2026-05-12T08:00:00.000Z", parent, null),
                ForkTokenCountLine("2026-05-12T08:01:00.000Z", prefix, prefix), request),
            string.Join("\n", SessionMetaLine("2026-05-12T08:30:00.000Z", fork, parent),
                ForkTokenCountLine("2026-05-12T08:30:00.000Z", prefix, prefix), request));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACopyOfAnAncestorDoesNotAddARequestAcrossForkPairs(bool withCopy)
    {
        var (parentA, forkB) = ForkPair("parent-a", "fork-b", 1_000);
        var (parentC, forkD) = ForkPair("parent-c", "fork-d", 2_000);
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/a.jsonl", parentA), ("sessions/b.jsonl", forkB),
            ("sessions/c.jsonl", parentC), ("sessions/d.jsonl", forkD));
        if (withCopy)
        {
            fixture.WriteFile("sessions/archived-a.jsonl", parentA);
        }
        Assert.Equal([("2026-05-12", 3_200UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    [Fact]
    public void CountsAReferenceBackedForkAndItsParentRequestingAtTheSameInstantTwice()
    {
        var request = ForkTokenCountLine("2026-05-12T09:00:00.000Z", 100, 100);
        var forkMeta = """{"timestamp":"2026-05-12T08:30:00.000Z","type":"session_meta","payload":{"id":"fork-abc","forked_from_id":"parent-xyz","history_base":{"thread_id":"parent-xyz","end_ordinal_exclusive":1}}}""";
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/parent.jsonl", SessionMetaLine("2026-05-12T08:00:00.000Z", "parent-xyz", null) + "\n" + request),
            ("sessions/fork.jsonl", forkMeta + "\n" + request));
        Assert.Equal([("2026-05-12", 200UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    private static string IdenticalRequestLine() =>
        """{"timestamp":"2026-11-01T09:00:00.000Z","type":"event_msg","payload":{"type":"token_count","info":{"model":"gpt-5.2","last_token_usage":{"input_tokens":1000,"cached_input_tokens":100,"output_tokens":10,"total_tokens":1010}}}}""";

    private static string IdenticalRequestsRollout() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "issue_2046.jsonl"));

    [Fact]
    public void CountsIdenticalRequestsWithinOneRollout()
    {
        using var fixture = CodexFixtures.FsFixture((
            "sessions/2026/11/01/rollout-2026-11-01T09-42-09-01a1967c-0000-7000-8000-00000000000a.jsonl", IdenticalRequestsRollout()));
        var events = CodexFixtures.RolloutEvents(fixture.PathOf("sessions"))
            .Select(e => (e.InputTokens, e.CachedInputTokens, e.OutputTokens)).ToList();
        Assert.Equal([(10_000UL, 2_000UL, 100UL), (10_000UL, 2_000UL, 100UL)], events);
        var totals = CodexFixtures.LoadGroupsFromDirectory(fixture.PathOf("sessions"), ReportKind.Daily).Values
            .Select(g => (g.InputTokens - g.CachedInputTokens, g.CachedInputTokens, g.OutputTokens)).ToList();
        Assert.Equal([(16_000UL, 4_000UL, 200UL)], totals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CountsEachCopiedRequestOnceAcrossRollouts(bool copyOfBoth)
    {
        var request = IdenticalRequestLine();
        var bothRequests = request + "\n" + request;
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/a-original.jsonl", bothRequests), ("sessions/b-copy.jsonl", copyOfBoth ? bothRequests : request));
        Assert.Equal([("2026-11-01", 2_000UL)], InputTokensByPeriod(fixture.PathOf("sessions"), ReportKind.Daily));
    }

    [Theory]
    [InlineData(true, 32_000UL, 8_000UL, 400UL, 40_400UL)]
    [InlineData(false, 16_000UL, 4_000UL, 200UL, 20_200UL)]
    public void CountsSpawnedSiblingsWithIdenticalUsageAndDedupesCopiedRecords(
        bool distinctSibling, ulong input, ulong cached, ulong output, ulong total)
    {
        var rollout = IdenticalRequestsRollout();
        var second = distinctSibling
            ? rollout.Replace("00000000000a", "00000000000b").Replace("resp_child_1", "resp_child_3").Replace("resp_child_2", "resp_child_4")
            : rollout.Replace("00000000000a", "00000000000c");
        using var fixture = CodexFixtures.FsFixture(
            ("sessions/2026/11/01/rollout-2026-11-01T09-42-09-01a1967c-0000-7000-8000-00000000000a.jsonl", rollout),
            ("sessions/2026/11/01/rollout-2026-11-01T09-42-09-01a1967c-0000-7000-8000-00000000000b.jsonl", second));
        var group = CodexFixtures.LoadGroupsFromDirectory(fixture.PathOf("sessions"), ReportKind.Daily)["2026-11-01"];
        Assert.Equal((input, cached, output, total),
            (group.InputTokens - group.CachedInputTokens, group.CachedInputTokens, group.OutputTokens, group.TotalTokens));
    }
}
