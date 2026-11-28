using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexUsage.Aggregate;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Replay;
using ReportKind = CodexUsage.Report.ReportKind;
using CodexReport = CodexUsage.Report.CodexReport;
using CodexUsage.Parsing;
using CodexUsage.Paths;
using CodexUsage.Tests.Paths;

namespace CodexUsage.Tests.TestSupport;

/// <summary>
/// Port of adapters/codex/src/test_support.rs (the parts that do not need the aggregate/replay-plan code:
/// <c>load_groups_*</c> / <c>load_rollouts</c> and <c>CodexReplayPlan</c> belong to later tasks).
/// </summary>
internal static class CodexFixtures
{
    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>serde_json <c>Value::to_string()</c>: compact JSON.</summary>
    public static string ToJson(JsonNode node) => node.ToJsonString(CompactOptions);

    // Port of test_support.rs: directory_source
    public static CodexUsageSource DirectorySource(string dir) => new(dir, dir);

    // Port of test_support.rs: token_count_line
    public static string TokenCountLine(string timestamp, string model, JsonNode lastTokenUsage) =>
        ToJson(new JsonObject
        {
            ["timestamp"] = timestamp,
            ["type"] = "event_msg",
            ["payload"] = new JsonObject
            {
                ["type"] = "token_count",
                ["info"] = new JsonObject { ["model"] = model, ["last_token_usage"] = lastTokenUsage },
            },
        });

    // Port of test_support.rs: service_tier_line
    public static string ServiceTierLine(string timestamp, string serviceTier) =>
        ToJson(new JsonObject
        {
            ["timestamp"] = timestamp,
            ["type"] = "event_msg",
            ["payload"] = new JsonObject
            {
                ["type"] = "thread_settings_applied",
                ["thread_settings"] = new JsonObject { ["service_tier"] = serviceTier },
            },
        });

    // Port of test_support.rs: load_groups_from_sources (timezone UTC unless given, embedded pricing)
    public static SortedDictionary<string, CodexGroup> LoadGroupsFromSources(
        IReadOnlyList<CodexUsageSource> sources, ReportKind kind, string timezone = "UTC",
        DateOnly? since = null, DateOnly? until = null)
    {
        var window = new ReportWindow(CodexReport.ToIso(since), CodexReport.ToIso(until), DateUtils.ResolveTz(timezone));
        return Aggregator.LoadGroupsFromSources(sources, window, kind, PricingMap.LoadEmbedded());
    }

    // Port of test_support.rs: load_groups_from_directory
    public static SortedDictionary<string, CodexGroup> LoadGroupsFromDirectory(
        string dir, ReportKind kind, string timezone = "UTC") =>
        LoadGroupsFromSources([DirectorySource(dir)], kind, timezone);

    // Port of test_support.rs: load_rollouts
    public static SortedDictionary<string, CodexGroup> LoadRollouts(
        IEnumerable<(string Path, IReadOnlyList<string> Lines)> rollouts, ReportKind kind)
    {
        using var fixture = new TempDir();
        foreach (var (path, lines) in rollouts)
        {
            fixture.WriteFile(path, string.Join("\n", lines));
        }
        return LoadGroupsFromDirectory(fixture.Root, kind);
    }

    // Port of test_support.rs: rollout_events
    public static List<CodexTokenUsageEvent> RolloutEvents(string dir) => RolloutEventsWithSingleThread(dir, true);

    // Port of test_support.rs: rollout_events_with_single_thread (single_thread is irrelevant: always sequential)
    public static List<CodexTokenUsageEvent> RolloutEventsWithSingleThread(string dir, bool singleThread)
    {
        _ = singleThread;
        var files = CollectCodexUsageFiles(dir);
        var selection = new[] { (dir, (IReadOnlyList<string>)files) };
        var plan = CodexReplayPlan.ForSelection(selection, selection);
        var events = new List<CodexTokenUsageEvent>();
        foreach (var file in files)
        {
            SessionParser.VisitCodexSessionFileWithDiagnostics(dir, file, plan.ForkReplay(file), @event =>
            {
                if (!plan.IsReplayedCompaction(file, @event.ResponseId))
                {
                    events.Add(@event);
                }
            });
        }
        return events;
    }

    // Port of test_support.rs: set_file_modified
    public static void SetFileModified(string path, long timestamp) =>
        File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddMilliseconds(timestamp));

    // Port of test_support.rs: collect_codex_usage_files
    public static List<string> CollectCodexUsageFiles(string dir)
    {
        var files = new List<string>();
        CodexHomes.VisitDedupedCodexUsageFiles(new[] { DirectorySource(dir) }, (_, file) => files.Add(file));
        return files;
    }

    /// <summary>Port of <c>fs_fixture!({ "name": content, .. })</c>.</summary>
    public static TempDir FsFixture(params (string Path, string Content)[] files)
    {
        var dir = new TempDir();
        foreach (var (path, content) in files)
        {
            dir.WriteFile(path, content);
        }
        return dir;
    }
}
