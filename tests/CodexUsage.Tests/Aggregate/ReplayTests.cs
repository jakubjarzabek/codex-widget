using CodexUsage.Parsing;
using CodexUsage.Replay;
using CodexUsage.Report;
using CodexUsage.Tests.TestSupport;

namespace CodexUsage.Tests.Aggregate;

// Ports of the tests in adapters/codex/src/replay.rs
public class ReplayTests
{
    private const string ParentId = "01a0bb8c-c7c0-7630-9d82-860b875930f0";
    private const string ChildId = "01a0cc9d-d8d1-8741-ae93-971c986041a1";

    private static string Usage(string timestamp) =>
        "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"model\":\"gpt-5\",\"last_token_usage\":{\"input_tokens\":100,\"output_tokens\":50,\"total_tokens\":150}}}}";

    [Theory]
    [InlineData("child.jsonl", """{"thread_id":"01a0bb8c-c7c0-7630-9d82-860b875930f0","end_ordinal_exclusive":2}""", 300UL)]
    [InlineData("non-object-history.jsonl", "\"parent\"", 150UL)]
    [InlineData("rollout-2026-09-19T12-01-00-01a0cc9d-d8d1-8741-ae93-971c986041a1_01a0ddae-e9e2-7852-bfa4-a82da97152b2.jsonl", "null", 300UL)]
    [InlineData("backup-01a0cc9d-d8d1-8741-ae93-971c986041a1_01a0ddae-e9e2-7852-bfa4-a82da97152b2.jsonl", "null", 150UL)]
    [InlineData("rollout-backup-01a0cc9d-d8d1-8741-ae93-971c986041a1_01a0ddae-e9e2-7852-bfa4-a82da97152b2.jsonl", "null", 150UL)]
    public void ReferenceBackedHistoryKeepsUsageWhilePhysicalForksDedupe(string childFile, string historyBase, ulong expected)
    {
        using var fixture = CodexFixtures.FsFixture(
            ("parent.jsonl", string.Join("\n",
                $$$"""{"timestamp":"2026-09-19T12:00:00Z","type":"session_meta","payload":{"id":"{{{ParentId}}}"}}""",
                Usage("2026-09-19T12:00:01Z"))),
            (childFile, string.Join("\n",
                "{\"timestamp\":\"2026-09-19T12:01:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + ChildId + "\",\"forked_from_id\":\"" + ParentId + "\",\"history_base\":" + historyBase + "}}",
                Usage("2026-09-19T12:02:00Z"))));
        var groups = CodexFixtures.LoadGroupsFromDirectory(fixture.Root, ReportKind.Daily);
        Assert.Equal(expected, groups.Values.Aggregate(0UL, (sum, g) => sum + g.TotalTokens));
    }

    // Port of bounded_forks_warn_when_the_parent_is_unreadable_or_missing (token counts only; the warnings are diagnostics)
    [Theory]
    [InlineData("both", 150UL)]
    [InlineData("unreadable", 300UL)]
    [InlineData("missing", 300UL)]
    public void BoundedForksCountTokensWhenTheParentIsUnreadableOrMissing(string scenario, ulong expectedTokens)
    {
        var replayed = Usage("2026-09-19T12:00:01Z");
        using var fixture = CodexFixtures.FsFixture(
            ("child.jsonl", string.Join("\n",
                """{"type":"session_meta","timestamp":"2026-09-19T12:01:00Z","payload":{"id":"child","forked_from_id":"parent"}}""",
                replayed, Usage("2026-09-19T12:02:00Z"))),
            ("parent.jsonl", string.Join("\n",
                """{"type":"session_meta","timestamp":"2026-09-19T12:00:00Z","payload":{"id":"parent"}}""", replayed)),
            ("parent.jsonl.zst", "invalid zstd"),
            ("other.jsonl.zst", "invalid zstd"));
        var child = fixture.PathOf("child.jsonl");
        var available = new List<string> { child, fixture.PathOf("other.jsonl.zst") };
        available.AddRange(scenario switch
        {
            "both" => new[] { fixture.PathOf("parent.jsonl"), fixture.PathOf("parent.jsonl.zst") },
            "unreadable" => new[] { fixture.PathOf("parent.jsonl.zst") },
            _ => Array.Empty<string>(),
        });
        var plan = CodexReplayPlan.ForSelection(
            [(fixture.Root, (IReadOnlyList<string>)new[] { child })],
            [(fixture.Root, (IReadOnlyList<string>)available)]);
        ulong tokens = 0;
        SessionParser.VisitCodexSessionFileWithDiagnostics(fixture.Root, child, plan.ForkReplay(child), e => tokens += e.TotalTokens);
        Assert.Equal(expectedTokens, tokens);
        Assert.Equal(scenario == "unreadable", plan.ParentByChild[child].Unreadable);
    }
}
