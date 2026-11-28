using System.Globalization;
using System.Text;
using ZstdSharp;

namespace CodexUsage.Tests.Golden;

/// <summary>
/// Port of tests/golden/codex.rs: <c>seed(root)</c> (and the helpers it needs). Writes the fixture tree under
/// <c>root/codex</c> and returns the two Codex homes in the <c>CODEX_HOME</c> order the Rust uses.
/// </summary>
internal static class GoldenSeed
{
    public const string FixedNow = "2026-01-02T12:00:00Z";
    public const string WindowSince = "20251231";
    public const string WindowUntil = "20260101";

    private const string GPT5 = "gpt-5";
    private const string GPT55 = "gpt-5.5";
    private const string SOL = "gpt-6.1-sol";
    private const string CODEX = "gpt-5-codex";
    private const string UNPRICED = "codex-mystery-1";

    private const string MAIN = "11111111-1111-4111-8111-111111111111";
    private const string COMPACTING = "22222222-2222-4222-8222-222222222222";
    private const string USER_FORK = "33333333-3333-4333-8333-333333333333";
    private const string SUBAGENT = "44444444-4444-4444-8444-444444444444";
    private const string ORPHAN_FORK = "55555555-5555-4555-8555-555555555555";
    private const string LEGACY = "77777777-7777-4777-8777-777777777777";
    private const string COMPRESSED = "88888888-8888-4888-8888-888888888888";
    private const string BOTH_ENCODINGS = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string LEGACY_FORK = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string COMPACTING_FORK = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
    private const string ARCHIVED_COPY = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
    private const string MISSING_PARENT = "99999999-9999-4999-8999-999999999999";
    private const string REPLACEMENT = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
    private const string SUBAGENT_SIBLING = "ffffffff-ffff-4fff-8fff-ffffffffffff";

    private static string Rollout(string date, string time, string id) =>
        $"{date.Replace('-', '/')}/rollout-{date}T{time}-{id}.jsonl";

    private static string U(ulong input, ulong cached, ulong output, ulong reasoning) =>
        $$"""{"input_tokens":{{input}},"cached_input_tokens":{{cached}},"output_tokens":{{output}},"reasoning_output_tokens":{{reasoning}},"total_tokens":{{input + output}}}""";

    private static string Meta(string timestamp, string id, string extra) =>
        $$$"""{"timestamp":"{{{timestamp}}}","type":"session_meta","payload":{"id":"{{{id}}}","cli_version":"0.144.0"{{{extra}}}}}""";

    private static string Turn(string timestamp, string model) =>
        $$$"""{"timestamp":"{{{timestamp}}}","type":"turn_context","payload":{{{{model}}}}}""";

    private static string Count(string timestamp, string? last, string? total)
    {
        var info = string.Join(",", new[]
        {
            last is null ? null : "\"last_token_usage\":" + last,
            total is null ? null : "\"total_token_usage\":" + total,
        }.Where(x => x is not null));
        return "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{" + info + "}}}";
    }

    private static string Settings(string timestamp, string settings) =>
        "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"thread_settings_applied\",\"thread_settings\":{" + settings + "}}}";

    private static string Record(string timestamp, string responseId, string usage, string extra) =>
        "{\"timestamp\":\"" + timestamp + "\",\"type\":\"token_usage_record\",\"payload\":{\"response_id\":\"" + responseId + "\",\"usage\":" + usage + extra + "}}";

    private static string Compacted(string timestamp, string responseId) =>
        $$$"""{"timestamp":"{{{timestamp}}}","type":"compacted","payload":{"compaction_response_id":"{{{responseId}}}"}}""";

    private static string[] RemoteCompactionWithRepeatedMarker(Func<string, string> stamp) =>
    [
        Record(stamp("2025-12-31T16:05:00.000Z"), "resp-remote-1", U(5000, 4000, 500, 0), ""),
        Compacted(stamp("2025-12-31T16:05:01.000Z"), "resp-remote-1"),
        Compacted(stamp("2025-12-31T16:05:02.000Z"), "resp-remote-1"),
    ];

    private static string[] LocalCompactionAlreadyInTokenCount(Func<string, string> stamp) =>
    [
        Record(stamp("2025-12-31T16:10:00.000Z"), "resp-local-1", U(800, 0, 80, 0),
            ",\"thread_token_usage\":" + U(1800, 400, 180, 0)),
        Count(stamp("2025-12-31T16:10:01.000Z"), null, U(1800, 400, 180, 0)),
        Compacted(stamp("2025-12-31T16:10:02.000Z"), "resp-local-1"),
    ];

    private static string[] UnmatchedOrEmptyCompactionRecords(Func<string, string> stamp) =>
    [
        Record(stamp("2025-12-31T16:15:00.000Z"), "resp-not-compaction", U(9999, 0, 9999, 0), ""),
        Record(stamp("2025-12-31T16:16:00.000Z"), "  ", U(9999, 0, 9999, 0), ""),
        Record(stamp("2025-12-31T16:17:00.000Z"), "resp-zero", U(0, 0, 0, 0), ""),
        Compacted(stamp("2025-12-31T16:17:01.000Z"), "resp-zero"),
    ];

    private static string[] RemoteCompactionMarkerBeforeRecord(Func<string, string> stamp) =>
    [
        Compacted(stamp("2026-01-01T01:00:00.000Z"), "resp-remote-2"),
        Record(stamp("2026-01-01T01:00:01.000Z"), "resp-remote-2", U(2000, 1500, 200, 50),
            ",\"model\":\"" + GPT5 + "\""),
    ];

    private static List<string> CompactingHistory(Func<string, string> stamp)
    {
        var lines = new List<string>
        {
            Turn(stamp("2025-12-31T16:00:05.000Z"), ModelField("model_name", CODEX)),
            Count(stamp("2025-12-31T16:00:10.000Z"), null, U(1000, 400, 100, 0)),
        };
        lines.AddRange(RemoteCompactionWithRepeatedMarker(stamp));
        lines.AddRange(LocalCompactionAlreadyInTokenCount(stamp));
        lines.AddRange(UnmatchedOrEmptyCompactionRecords(stamp));
        lines.AddRange(RemoteCompactionMarkerBeforeRecord(stamp));
        lines.Add(Count(stamp("2026-01-01T01:05:00.000Z"), U(300, 100, 30, 0), U(2100, 500, 210, 0)));
        return lines;
    }

    private static string ModelField(string key, string model) => "\"" + key + "\":\"" + model + "\"";

    private static long Secs(string iso) =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeSeconds();

    private static DateTime Instant(string iso) =>
        DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime;

    /// <summary>Returns the homes: [work, personal].</summary>
    public static string[] Seed(string root)
    {
        void WriteBytes(string relative, byte[] contents, string modified)
        {
            var path = Path.Combine(root, "codex", relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, contents);
            File.SetLastWriteTimeUtc(path, Instant(modified));
        }
        void Write(string relative, IEnumerable<string> lines, string modified) =>
            WriteBytes(relative, new UTF8Encoding(false).GetBytes(string.Join("\n", lines)), modified);
        byte[] Compress(IEnumerable<string> lines) =>
            new Compressor(3).Wrap(new UTF8Encoding(false).GetBytes(string.Join("\n", lines))).ToArray();
        string ModelJson(string model) => ModelField("model", model);

        Write("work/config.toml", ["""
service_tier = "fast"
profile = "slow"

[profiles.slow]
service_tier = "flex"

[profiles.unused]
service_tier = "fast"

""".Replace("\r\n", "\n")], "2025-12-30T00:00:00Z");

        var main = Rollout("2025-12-30", "10-00-00", MAIN);
        var firstTurn = Count("2025-12-30T10:01:00.000Z", U(1000, 200, 100, 20), U(1000, 200, 100, 20));
        Write($"work/sessions/{main}",
        [
            Meta("2025-12-30T10:00:00.000Z", MAIN, ""),
            Turn("2025-12-30T10:00:01.000Z", ModelJson(GPT55)),
            """{"timestamp":"2025-12-30T10:00:05.000Z","type":"event_msg","payload":{"type":"token_count","info":null}}""",
            firstTurn,
            Count("2025-12-30T10:01:01.000Z", U(9999, 0, 9999, 0), U(1000, 200, 100, 20)),
            Settings("2025-12-30T10:01:30.000Z", "\"service_tier\":\"priority\""),
            Count("2025-12-30T10:02:00.000Z", null, U(3000, 1200, 400, 50)),
            Settings("2025-12-30T10:03:00.000Z", "\"approval_policy\":\"never\""),
            Count("2025-12-31T09:00:00.000Z", U(500, 100, 50, 0), U(3500, 1300, 450, 50)),
            Settings("2025-12-31T15:00:00.000Z", "\"service_tier\":\"warp\""),
            Count("2025-12-31T15:30:00.000Z", U(700, 300, 70, 10), U(4200, 1600, 520, 60)),
            Turn("2026-01-01T11:59:00.000Z", ModelJson(UNPRICED)),
            Count("2026-01-01T12:00:00.000Z", U(300, 0, 30, 0), U(4500, 1600, 550, 60)),
            Turn("2026-01-01T12:09:00.000Z", "\"metadata\":{\"model\":\"" + GPT55 + "\"}"),
            Count("2026-01-01T12:10:00.000Z", null, U(100, 50, 10, 0)),
            Count("2026-01-01T12:11:00.000Z", null, U(400, 150, 40, 0)),
            """{"timestamp":"2026-01-01T13:00:00.000Z","type":"event_msg","payload":{"type":"token_count","info":{"last_token_usage":{"input_tokens":9999,"outp""",
            """{"timestamp":"2026-01-01T13:01:00.000Z","type":"response_item","payload":{"type":"message","usage":{"input_tokens":7777,"output_tokens":7777}}}""",
            """{"timestamp":"2026-01-01T13:02:00.000Z","type":"event_msg","payload":{"type":"agent_message","message":"token_count 9999"}}""",
            "{\"timestamp\":" + Secs("2026-01-02T08:00:00Z") + ",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":" + U(600, 200, 60, 0) + ",\"total_token_usage\":" + U(1000, 350, 100, 0) + "}}}",
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":" + U(9999, 0, 9999, 0) + "}}}",
            "{\"timestamp\":\"2026-01-02T08:30:00.000Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"model\":\"gpt-5-mini\",\"last_token_usage\":" + U(200, 0, 20, 0) + ",\"total_token_usage\":" + U(1200, 350, 120, 0) + "}}}",
        ], "2026-01-02T08:31:00Z");

        var twins = Count("2025-12-30T23:40:00.000Z", U(60, 0, 6, 0), null);
        Write($"personal/{main}",
        [
            Meta("2025-12-30T10:00:00.000Z", MAIN, ""),
            Turn("2025-12-30T10:00:01.000Z", ModelJson(GPT55)),
            Settings("2025-12-30T10:00:30.000Z", "\"service_tier\":\"default\""),
            firstTurn,
            Settings("2025-12-30T23:00:00.000Z", "\"service_tier\":\"ultrafast\""),
            Turn("2025-12-30T23:00:01.000Z", ModelJson(SOL)),
            Count("2025-12-30T23:30:00.000Z", U(450, 50, 45, 5), U(1450, 250, 145, 25)),
            twins,
            twins,
        ], "2025-12-30T23:41:00Z");

        var compacting = new List<string> { Meta("2025-12-31T16:00:00.000Z", COMPACTING, "") };
        compacting.AddRange(CompactingHistory(t => t));
        Write($"work/sessions/{Rollout("2025-12-31", "16-00-00", COMPACTING)}", compacting, "2026-01-01T01:06:00Z");

        // seed_fork_with_copied_compactions
        var compactingFork = new List<string>
        {
            Meta("2026-01-01T02:00:00.000Z", COMPACTING_FORK, ",\"forked_from_id\":\"" + COMPACTING + "\""),
        };
        compactingFork.AddRange(CompactingHistory(_ => "2026-01-01T02:00:00.000Z"));
        compactingFork.AddRange(
        [
            Record("2026-01-01T02:10:00.000Z", "resp-fork-own", U(1500, 1200, 150, 0), ""),
            Compacted("2026-01-01T02:10:01.000Z", "resp-fork-own"),
            Count("2026-01-01T02:11:00.000Z", U(220, 20, 22, 0), U(2320, 520, 232, 0)),
        ]);
        Write($"work/sessions/{Rollout("2026-01-01", "02-00-00", COMPACTING_FORK)}", compactingFork, "2026-01-01T02:12:00Z");

        // seed_archived_copy_with_service_tier
        Write($"work/archived_sessions/rollout-2025-12-31T16-00-00-{ARCHIVED_COPY}.jsonl",
        [
            Meta("2025-12-31T16:00:00.000Z", ARCHIVED_COPY, ""),
            Turn("2025-12-31T16:00:05.000Z", ModelField("model_name", CODEX)),
            Count("2025-12-31T16:00:10.000Z", null, U(1000, 400, 100, 0)),
            Settings("2025-12-31T16:04:59.000Z", "\"service_tier\":\"priority\""),
            Record("2025-12-31T16:05:00.000Z", "resp-remote-1", U(5000, 4000, 500, 0), ""),
            Compacted("2025-12-31T16:05:01.000Z", "resp-remote-1"),
        ], "2025-12-31T16:06:00Z");

        Write($"work/sessions/{Rollout("2025-12-31", "10-00-00", USER_FORK)}",
        [
            Meta("2025-12-31T10:00:00.000Z", USER_FORK, ",\"forked_from_id\":\"" + MAIN + "\""),
            Turn("2025-12-31T10:00:00.005Z", ModelJson(GPT55)),
            Count("2025-12-31T10:00:00.010Z", U(1000, 200, 100, 20), U(1000, 200, 100, 20)),
            Count("2025-12-31T10:00:00.020Z", null, U(3000, 1200, 400, 50)),
            Count("2025-12-31T10:00:00.030Z", U(500, 100, 50, 0), U(3500, 1300, 450, 50)),
            Count("2025-12-31T10:05:00.000Z", U(400, 100, 40, 0), U(3900, 1400, 490, 50)),
            Count("2025-12-31T15:30:00.000Z", U(700, 300, 70, 10), U(4600, 1700, 560, 60)),
            Count("2025-12-31T15:30:01.000Z", U(700, 300, 70, 10), U(5300, 2000, 630, 70)),
        ], "2025-12-31T15:31:00Z");

        const string spawnSource = ",\"source\":{\"subagent\":{\"thread_spawn\":{\"parent_thread_id\":\"" + MAIN + "\"}}}";
        Write($"work/sessions/{Rollout("2026-01-01", "12-05-00", SUBAGENT)}",
        [
            Meta("2026-01-01T12:05:00.000Z", SUBAGENT, spawnSource),
            Turn("2026-01-01T12:05:00.010Z", ModelJson(CODEX)),
            Settings("2026-01-01T12:05:00.020Z", "\"service_tier\":\"flex\""),
            Count("2026-01-01T12:05:00.100Z", U(1000, 200, 100, 20), U(1000, 200, 100, 20)),
            Count("2026-01-01T12:05:00.200Z", null, U(3000, 1200, 400, 50)),
            Record("2026-01-01T12:05:00.400Z", "resp-subagent-own", U(500, 100, 50, 0), ""),
            Count("2026-01-01T12:05:00.500Z", U(500, 100, 50, 0), U(3500, 1300, 450, 50)),
            Count("2026-01-01T12:06:00.000Z", U(250, 50, 25, 5), U(3750, 1350, 475, 55)),
        ], "2026-01-01T12:07:00Z");

        Write($"work/sessions/{Rollout("2026-01-01", "12-05-00", SUBAGENT_SIBLING)}",
        [
            Meta("2026-01-01T12:05:00.000Z", SUBAGENT_SIBLING, spawnSource),
            Turn("2026-01-01T12:05:00.010Z", ModelJson(CODEX)),
            Settings("2026-01-01T12:05:00.020Z", "\"service_tier\":\"flex\""),
            Record("2026-01-01T12:05:00.400Z", "resp-subagent-sibling-own", U(500, 100, 50, 0), ""),
            Count("2026-01-01T12:05:00.500Z", U(500, 100, 50, 0), U(500, 100, 50, 0)),
            Record("2026-01-01T12:05:59.900Z", "resp-subagent-sibling-later", U(250, 50, 25, 5), ""),
            Count("2026-01-01T12:06:00.000Z", U(250, 50, 25, 5), U(750, 150, 75, 5)),
        ], "2026-01-01T12:07:00Z");

        Write($"work/archived_sessions/rollout-2025-12-30T20-00-00-{ORPHAN_FORK}.jsonl",
        [
            Meta("2025-12-30T20:00:00.000Z", ORPHAN_FORK, ",\"forked_from_id\":\"" + MISSING_PARENT + "\""),
            Turn("2025-12-30T20:00:00.005Z", ModelJson(GPT5)),
            Count("2025-12-30T20:00:00.010Z", U(9999, 0, 999, 0), null),
            Count("2025-12-30T20:00:00.030Z", U(7777, 0, 777, 0), null),
            Count("2025-12-30T20:00:10.000Z", U(350, 50, 35, 0), null),
        ], "2025-12-30T20:01:00Z");

        Write($"work/sessions/{Rollout("2025-12-27", "22-00-00", LEGACY)}",
        [
            Meta("2025-12-27T21:59:59.000Z", LEGACY, ""),
            Count("2025-12-27T22:00:00.000Z", null, U(100, 0, 50, 0)),
        ], "2025-12-27T22:01:00Z");
        Write($"work/sessions/{Rollout("2025-12-31", "12-00-00", LEGACY_FORK)}",
        [
            Meta("2025-12-31T12:00:00.000Z", LEGACY_FORK, ",\"forked_from_id\":\"" + LEGACY + "\""),
            Turn("2025-12-31T12:00:00.001Z", ModelJson(GPT5)),
            Count("2025-12-31T12:00:00.005Z", null, U(100, 0, 50, 0)),
            Count("2025-12-31T12:01:00.000Z", U(130, 30, 13, 0), U(230, 30, 63, 0)),
        ], "2025-12-31T12:02:00Z");

        // seed_exec_json_with_timestamp_fallback
        Write("work/sessions/exec/headless-run.jsonl",
        [
            $$$"""{"timestamp":"2026-01-01T03:00:00.000Z","model":"{{{GPT5}}}","usage":{"prompt_tokens":900,"cached_tokens":300,"completion_tokens":90,"reasoning_tokens":9}}""",
            """{"timestamp":"2026-01-01T03:10:00.000Z","usage":{"input_tokens":500,"cached_input_tokens":200,"cache_write_input_tokens":400,"output_tokens":50}}""",
            """{"timestamp":"2026-01-01T03:30:00.000Z","usage":{"input_tokens":0,"output_tokens":0}}""",
            """{"timestamp":"2026-01-01T03:31:00.000Z","usage":"n/a","note":"9999"}""",
            "{\"created_at\":" + Secs("2026-01-02T03:00:00Z") + ",\"response\":{\"model\":\"" + GPT5 + "\",\"usage\":{\"input_tokens\":150,\"output_tokens\":15,\"total_tokens\":0}}}",
            """{"result":{"usage":{"input":120,"output":12}}}""",
            """{"timestamp":"2026-01-02T05:00:00Z","model":5,"usage":{"input_tokens":80,"output_tokens":8}}""",
            """{"timestamp":"2025-12-31T23:59:59.000Z","model":"codex-auto-review","usage":{"input_tokens":640,"cached_input_tokens":40,"output_tokens":64}}""",
        ], "2026-01-02T04:00:00Z");

        var compressed = Rollout("2026-01-02", "09-00-00", COMPRESSED);
        WriteBytes($"work/sessions/{compressed}.zst", Compress(
        [
            Meta("2026-01-02T09:00:00.000Z", COMPRESSED, ""),
            Turn("2026-01-02T09:00:00.001Z", ModelJson(GPT5)),
            Count("2026-01-02T09:00:00.000Z", U(1100, 100, 110, 0), null),
            Turn("2026-01-02T09:10:00.000Z", ModelJson(GPT55)),
            Count("2026-01-02T09:11:00.000Z", U(300_000, 250_000, 1000, 0), null),
            Count("2026-01-02T09:12:00.000Z", U(250_000, 200_000, 500, 0), null),
        ]), "2026-01-02T09:01:00Z");
        Write($"work/archived_sessions/{compressed}",
        [
            Turn("2026-01-02T09:00:00.001Z", ModelJson(GPT5)),
            Count("2026-01-02T09:30:00.000Z", U(9999, 0, 9999, 0), null),
        ], "2026-01-02T09:31:00Z");

        var both = Rollout("2026-01-01", "05-00-00", BOTH_ENCODINGS);
        Write($"work/sessions/{both}",
        [
            $$$"""{"timestamp": "2026-01-01T14:00:00.000+09:00", "type": "turn_context", "payload": {"model": "{{{GPT5}}}"}}""",
            """{"timestamp": "2026-01-01T14:00:00.000+09:00", "type": "event_msg", "payload": {"type": "thread_settings_applied", "thread_settings": {"service_tier": "standard"}}}""",
            """{"timestamp": "2026-01-01T14:00:00.000+09:00", "type": "event_msg", "payload": {"type": "token_count", "info": {"last_token_usage": {"input_tokens": 210, "cached_input_tokens": 10, "output_tokens": 21}}}}""",
        ], "2026-01-01T05:01:00Z");
        WriteBytes($"work/sessions/{both}.zst", Compress(
        [
            Turn("2026-01-01T05:00:00.000Z", ModelJson(GPT5)),
            Count("2026-01-01T05:30:00.000Z", U(7777, 0, 7777, 0), null),
        ]), "2026-01-01T05:31:00Z");

        Write("work/sessions/2025/12/30/rollout-2025-12-30T00-00-00-empty.jsonl", [], "2025-12-30T00:00:00Z");
        WriteBytes("work/sessions/2025/12/31/rollout-2025-12-31T00-00-00-corrupt.jsonl.zst",
            Encoding.ASCII.GetBytes("not a zstd frame"), "2025-12-31T00:00:00Z");
        string[] stray =
        [
            Turn("2025-12-31T08:00:00.000Z", ModelJson(GPT5)),
            Count("2025-12-31T08:00:01.000Z", U(9999, 0, 9999, 0), null),
        ];
        Write("work/sessions/2025/12/31/rollout-export.json", stray, "2025-12-31T08:01:00Z");
        WriteBytes("work/sessions/2025/12/31/notes.zst", Compress(stray), "2025-12-31T08:01:00Z");

        var replacement = Rollout("2026-01-02", "10-30-00", $"{MAIN}_{REPLACEMENT}");
        Write($"work/sessions/{replacement}",
        [
            Meta("2026-01-02T10:30:00.000Z", MAIN, ""),
            Turn("2026-01-02T10:30:00.001Z", ModelJson(GPT5)),
            Count("2026-01-02T10:31:00.000Z", U(500, 100, 50, 0), null),
        ], "2026-01-02T10:32:00Z");

        return
        [
            Path.Combine(root, "codex", "work"),
            Path.Combine(root, "codex", "personal"),
        ];
    }
}
