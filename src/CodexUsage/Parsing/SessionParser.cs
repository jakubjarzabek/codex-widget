using System.Text;
using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Paths;
using CodexUsage.Replay;

namespace CodexUsage.Parsing;

// Port of parser.rs: CodexForkReplay
// NOTE(2026-11-09, Codex VS Code 0.164.0-alpha.11.1, #2051): Spawned subagents drop inherited `token_usage_record` lines, so the first record ends replay even if the timestamps coincide. User forks copy those lines.
internal readonly record struct CodexForkReplay(
    IReadOnlyList<CodexRawUsage> ParentUsage,
    string? MissingParent,
    string? ChildId,
    bool EndsAtUsageRecord);

// Port of parser.rs: CodexLineKind
internal enum CodexLineKind
{
    Session,
    Headless,
    Escaped,
}

// Port of parser.rs: CodexPendingUsage
internal sealed class CodexPendingUsage
{
    public required CodexTokenUsageEvent Event { get; init; }
    public CodexRawUsage? ThreadTokenUsage { get; init; }
}

// Port of parser.rs: CodexCompactionUsageState
internal sealed class CodexCompactionUsageState
{
    public HashSet<string> CompactedResponseIds = new(StringComparer.Ordinal);
    public Dictionary<string, CodexPendingUsage> PendingUsage = new(StringComparer.Ordinal);
    public HashSet<string> EmittedResponseIds = new(StringComparer.Ordinal);
    public string? LatestUsageResponseId;
    public bool LatestRecordAwaitsSnapshot;
    public Dictionary<string, long?>? RecordedUsageTimestamps;
}

// Port of parser.rs: CodexSessionUsageState
internal sealed class CodexSessionUsageState
{
    public CodexRawUsage? PreviousTotals;
    public string? CurrentModel;
    public bool CurrentModelIsFallback;
    public CodexServiceTier? CurrentServiceTier;
    public CodexCompactionUsageState CompactionUsage = new();
}

// Port of adapters/codex/src/parser.rs
internal static class SessionParser
{
    // Port of parser.rs: visit_codex_session_file_with_compaction_history (diagnostics dropped)
    public static void VisitCodexSessionFileWithCompactionHistory(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Dictionary<string, long?>? compactionHistory,
        Action<CodexTokenUsageEvent> visit) =>
        VisitCodexSessionFileWithCompactionHistory(sessionsDir, path, forkReplay, compactionHistory, visit, out _);

    // `complete`: the file was read to the end without an interruption (the result is safe to cache).
    internal static void VisitCodexSessionFileWithCompactionHistory(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Dictionary<string, long?>? compactionHistory,
        Action<CodexTokenUsageEvent> visit,
        out bool complete)
    {
        var result = VisitCodexSessionFileInner(sessionsDir, path, forkReplay, compactionHistory, visit, null, false);
        complete = IsComplete(result);
    }

    // Port of parser.rs: visit_codex_session_file_with_diagnostics (cfg(test) only; no diagnostics argument here)
    internal static void VisitCodexSessionFileWithDiagnostics(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Action<CodexTokenUsageEvent> visit)
    {
        VisitCodexSessionFileInner(sessionsDir, path, forkReplay, null, visit, null, false);
    }

    // Port of parser.rs: visit_codex_session_file_unless_fork
    public static CodexSessionMetadata? VisitCodexSessionFileUnlessFork(
        string sessionsDir,
        string path,
        Action<CodexTokenUsageEvent> visit) =>
        VisitCodexSessionFileUnlessFork(sessionsDir, path, visit, out _);

    internal static CodexSessionMetadata? VisitCodexSessionFileUnlessFork(
        string sessionsDir,
        string path,
        Action<CodexTokenUsageEvent> visit,
        out bool complete)
    {
        var slot = new MetadataSlot();
        var result = VisitCodexSessionFileInner(sessionsDir, path, null, null, visit, slot, true);
        complete = IsComplete(result);
        return result.Status != ReadStatus.Err ? slot.Value : null;
    }

    // Port of parser.rs: visit_codex_session_file_with_metadata
    public static CodexSessionMetadata? VisitCodexSessionFileWithMetadata(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Action<CodexTokenUsageEvent> visit) =>
        VisitCodexSessionFileWithMetadata(sessionsDir, path, forkReplay, visit, out _);

    internal static CodexSessionMetadata? VisitCodexSessionFileWithMetadata(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Action<CodexTokenUsageEvent> visit,
        out bool complete)
    {
        var slot = new MetadataSlot();
        var result = VisitCodexSessionFileInner(sessionsDir, path, forkReplay, null, visit, slot, false);
        complete = IsComplete(result);
        return result.Status != ReadStatus.Err ? slot.Value : null;
    }

    private static bool IsComplete(ReadResult<bool> result) =>
        result.Status != ReadStatus.Err && result.Interruption is null;

    // Stands in for the `Some((&mut CodexSessionMetadata, bool))` first_line argument
    private sealed class MetadataSlot
    {
        public CodexSessionMetadata Value = new();
    }

    // Port of parser.rs: visit_codex_session_file_inner
    // `firstLine` = Some((metadata, stop)) when `slot` is non-null (stop == `stopAtFork`).
    private static ReadResult<bool> VisitCodexSessionFileInner(
        string sessionsDir,
        string path,
        CodexForkReplay? forkReplay,
        Dictionary<string, long?>? compactionHistory,
        Action<CodexTokenUsageEvent> visit,
        MetadataSlot? slot,
        bool stopAtForkRequested)
    {
        var sessionId = CodexSessionId(sessionsDir, path);
        var state = new CodexSessionUsageState();
        if (compactionHistory is not null)
        {
            state.CompactionUsage.RecordedUsageTimestamps = new Dictionary<string, long?>(StringComparer.Ordinal);
        }
        long? fallbackTimestamp = null;
        var replay = new CodexReplayFilter(forkReplay);
        string? missingParent = null;
        bool seenSessionMeta = false;
        bool firstLinePending = slot is not null;

        LineFlow<bool> VisitLine(in Line current, string openedPath)
        {
            var line = current.Raw;
            bool stopAtFork = false;
            CodexSessionMetadata? firstMetadata = null;
            if (firstLinePending)
            {
                firstLinePending = false;
                stopAtFork = stopAtForkRequested;
                slot!.Value = SessionMetadata.SessionMetadataFromLine(path, line);
                firstMetadata = slot.Value;
            }
            if (stopAtFork && firstMetadata is not null && firstMetadata.IsFork())
            {
                return LineFlow<bool>.Break(true);
            }
            bool hasMetadata = firstMetadata is not null && firstMetadata.IsSessionMeta;
            if (hasMetadata
                || (!seenSessionMeta
                    && !replay.IsDone
                    && SessionMetaMarkerMatches(line)
                    && SessionMetadata.SessionMetadataFromLine(path, line).IsSessionMeta))
            {
                seenSessionMeta = true;
                return LineFlow<bool>.Continue();
            }
            if (CodexLineUsageKind(line) is null)
            {
                return LineFlow<bool>.Continue();
            }
            var value = CodexLogEntry.Parse(line);
            if (value is null)
            {
                // Err: the decode error is a diagnostic (dropped); the line is skipped either way.
                return LineFlow<bool>.Continue();
            }
            if (IsSessionUsageType(value.EntryType, value.Payload?.PayloadType))
            {
                if (OwnershipMarker(value) is { } marker
                    && replay.ObserveMarker(marker, value.Payload?.ThreadId, visit) is { IsMissingParent: true } resolution)
                {
                    missingParent = resolution.MissingParentId;
                }
                VisitCodexSessionEntry(sessionId, value, state, replay, visit);
            }
            else
            {
                Exec.AddCodexExecEvent(
                    sessionId,
                    value,
                    () => fallbackTimestamp ??= CodexTimestamps.FileModifiedTimestamp(openedPath),
                    ref state.CurrentModel,
                    ref state.CurrentModelIsFallback,
                    @event => replay.Visit(@event, visit));
            }
            return LineFlow<bool>.Continue();
        }

        var result = RolloutReader.Read<bool>(path, RolloutReader.READ_BUFFER_SIZE, true, VisitLine);
        switch (result.Status)
        {
            case ReadStatus.Err:
            case ReadStatus.Broke:
                return result;
        }

        if (replay.Finish(visit) is { IsMissingParent: true } finished)
        {
            missingParent = finished.MissingParentId;
        }
        // `if let Some(parent_id) = missing_parent { diagnostics.record(...) }` is diagnostics only.
        _ = missingParent;

        if (compactionHistory is not null && state.CompactionUsage.RecordedUsageTimestamps is { } timestamps)
        {
            foreach (var (responseId, timestamp) in timestamps)
            {
                // timestamps.retain(|response_id, _| compacted_response_ids.contains(response_id)); history.extend(..)
                if (state.CompactionUsage.CompactedResponseIds.Contains(responseId))
                {
                    compactionHistory[responseId] = timestamp;
                }
            }
        }
        return result;
    }

    // Port of parser.rs: ownership_marker
    private static CodexOwnershipMarker? OwnershipMarker(CodexLogEntry value)
    {
        switch (value.EntryType)
        {
            case "token_usage_record":
                return CodexOwnershipMarker.UsageRecord;
            case "event_msg" when value.Payload?.PayloadType == "thread_settings_applied":
                return CodexOwnershipMarker.ThreadSettings;
            default:
                return null;
        }
    }

    // Port of parser.rs: is_session_usage_type
    private static bool IsSessionUsageType(string? entryType, string? payloadType) =>
        entryType is "turn_context" or "token_usage_record" or "compacted"
        || (entryType == "event_msg" && payloadType is "token_count" or "thread_settings_applied");

    // Port of parser.rs: visit_codex_session_entry (the `location` diagnostics argument is dropped)
    private static void VisitCodexSessionEntry(
        string sessionId,
        CodexLogEntry value,
        CodexSessionUsageState state,
        CodexReplayFilter replay,
        Action<CodexTokenUsageEvent> visit)
    {
        var compactionUsage = state.CompactionUsage;
        var entryType = value.EntryType;
        if (entryType == "compacted")
        {
            var compactedId = TrimmedNonEmpty(value.Payload?.CompactionResponseId);
            if (compactedId is null)
            {
                return;
            }
            compactionUsage.CompactedResponseIds.Add(compactedId);
            if (compactionUsage.PendingUsage.Remove(compactedId, out var pending)
                && compactionUsage.EmittedResponseIds.Add(compactedId))
            {
                replay.Visit(pending.Event, visit);
            }
            return;
        }
        if (entryType == "token_usage_record")
        {
            if (value.Payload is not { } payload)
            {
                return;
            }
            var responseId = TrimmedNonEmpty(payload.ResponseId);
            if (responseId is null)
            {
                return;
            }
            if (compactionUsage.EmittedResponseIds.Contains(responseId))
            {
                return;
            }
            CodexRawUsage rawUsage;
            switch (payload.Usage.Kind)
            {
                case CodexUsageCandidateKind.Missing:
                    return;
                case CodexUsageCandidateKind.Malformed:
                    // location.invalid_usage(...)
                    return;
                default:
                    rawUsage = UsageNormalize.NormalizeCodexRawUsage(payload.Usage.Decoded()!.Value);
                    break;
            }
            if (payload.ThreadTokenUsage.Kind == CodexUsageCandidateKind.Malformed)
            {
                // location.invalid_usage(...)
                return;
            }
            if (CodexTimestamps.CodexUsageTimestamp(value.Timestamp) is not { } usageTimestamp)
            {
                // location.rejected_timestamp(...)
                return;
            }
            var (timestamp, lastActivity) = usageTimestamp;
            if (rawUsage.IsEmpty)
            {
                return;
            }

            // timestamps.entry(response_id.clone()).or_insert(Some(timestamp))
            compactionUsage.RecordedUsageTimestamps?.TryAdd(responseId, timestamp);

            var parsedModel = ModelResolve.CodexModelFromPayload(payload);
            bool modelWasInferred = parsedModel is null;
            string? requestModel = state.CurrentModel;
            bool requestModelIsFallback = state.CurrentModelIsFallback;
            var (model, isFallbackModel) = ModelResolve.ResolveCodexUsageModel(
                parsedModel,
                timestamp,
                ref requestModel,
                ref requestModelIsFallback);
            var @event = new CodexTokenUsageEvent
            {
                SessionId = sessionId,
                ResponseId = responseId,
                RecordResponseId = null,
                Timestamp = timestamp,
                LastActivity = lastActivity,
                Model = model,
                InputTokens = rawUsage.InputTokens,
                CachedInputTokens = rawUsage.CachedInputTokens,
                CacheCreationTokens = rawUsage.CacheCreationTokens,
                OutputTokens = rawUsage.OutputTokens,
                ReasoningOutputTokens = rawUsage.ReasoningOutputTokens,
                TotalTokens = rawUsage.TotalTokens,
                IsFallbackModel = isFallbackModel || modelWasInferred,
                ServiceTier = state.CurrentServiceTier,
            };

            compactionUsage.LatestUsageResponseId = responseId;
            compactionUsage.LatestRecordAwaitsSnapshot = true;

            if (compactionUsage.CompactedResponseIds.Contains(responseId))
            {
                if (compactionUsage.EmittedResponseIds.Add(responseId))
                {
                    replay.Visit(@event, visit);
                }
            }
            else
            {
                // pending_usage.entry(response_id).or_insert(..)
                if (!compactionUsage.PendingUsage.ContainsKey(responseId))
                {
                    var threadTokenUsage = payload.ThreadTokenUsage.Decoded();
                    compactionUsage.PendingUsage[responseId] = new CodexPendingUsage
                    {
                        Event = @event,
                        ThreadTokenUsage = threadTokenUsage is { } t ? UsageNormalize.NormalizeCodexRawUsage(t) : null,
                    };
                }
            }
            return;
        }
        if (entryType == "turn_context")
        {
            if (value.Payload is { } turnPayload && ModelResolve.CodexModelFromPayload(turnPayload) is { } turnModel)
            {
                state.CurrentModel = turnModel;
                state.CurrentModelIsFallback = false;
            }
            return;
        }
        if (entryType != "event_msg")
        {
            return;
        }
        if (value.Payload is not { } eventPayload)
        {
            return;
        }
        if (eventPayload.PayloadType == "thread_settings_applied")
        {
            if (CodexTimestamps.CodexSessionTimestamp(value.Timestamp) is null)
            {
                return;
            }
            // NOTE(2026-07-26, Codex CLI 0.144.0, #1438): Auto-review rollouts can emit `thread_settings_applied` without `service_tier`. Keep the last recorded tier when that key is absent.
            if (eventPayload.ThreadSettings?.ServiceTier is { } recorded)
            {
                state.CurrentServiceTier = CodexServiceTiers.FromCodexName(recorded);
            }
            return;
        }
        if (eventPayload.PayloadType != "token_count")
        {
            return;
        }
        var info = eventPayload.Info;
        if (info is not null && UsageNormalize.MalformedTokenCountField(info))
        {
            UsageNormalize.CodexTokenCountUsage(info, ref state.PreviousTotals);
            // location.invalid_usage(field)
            return;
        }
        var parsedTimestamp = CodexTimestamps.CodexUsageTimestamp(value.Timestamp);
        var countUsage = UsageNormalize.CodexTokenCountUsage(info, ref state.PreviousTotals);
        var totalUsage = countUsage.TotalUsage;
        bool cumulativeAdvanced = countUsage.CumulativeAdvanced;
        var delta = countUsage.Delta;
        // cumulative_advanced && std::mem::take(&mut latest_record_awaits_snapshot)
        bool recordAwaitsSnapshot = false;
        if (cumulativeAdvanced)
        {
            recordAwaitsSnapshot = compactionUsage.LatestRecordAwaitsSnapshot;
            compactionUsage.LatestRecordAwaitsSnapshot = false;
        }
        if (parsedTimestamp is not { } parsed)
        {
            // location.rejected_timestamp(...) when the info carried usage
            return;
        }
        var (countTimestamp, countLastActivity) = parsed;
        if (delta is not { } countRawUsage)
        {
            return;
        }
        if (countRawUsage.IsEmpty)
        {
            return;
        }

        // NOTE(2026-10-02, #1821): Local compaction emits an advancing `token_count` between its response record and compaction marker. Remote v2 omits that snapshot, so its usage can be missing from the cumulative counts.
        string? recordResponseId = null;
        if (cumulativeAdvanced
            && compactionUsage.LatestUsageResponseId is { } latestResponseId
            && compactionUsage.PendingUsage.TryGetValue(latestResponseId, out var latestPending)
            && (latestPending.Event.RawUsage() == countRawUsage
                || (latestPending.ThreadTokenUsage is { } recorded2
                    && totalUsage is { } total
                    && recorded2 == UsageNormalize.NormalizeCodexRawUsage(total))))
        {
            recordResponseId = recordAwaitsSnapshot ? latestResponseId : null;
            compactionUsage.PendingUsage.Remove(latestResponseId);
            compactionUsage.EmittedResponseIds.Add(latestResponseId);
        }

        var countParsedModel = ModelResolve.CodexModelFromPayload(eventPayload)
            ?? (info is not null ? ModelResolve.CodexModelFromInfo(info) : null);
        var (countModel, countIsFallbackModel) = ModelResolve.ResolveCodexUsageModel(
            countParsedModel,
            countTimestamp,
            ref state.CurrentModel,
            ref state.CurrentModelIsFallback);

        replay.Visit(
            new CodexTokenUsageEvent
            {
                SessionId = sessionId,
                ResponseId = null,
                RecordResponseId = recordResponseId,
                Timestamp = countTimestamp,
                LastActivity = countLastActivity,
                Model = countModel,
                InputTokens = countRawUsage.InputTokens,
                CachedInputTokens = countRawUsage.CachedInputTokens,
                CacheCreationTokens = countRawUsage.CacheCreationTokens,
                OutputTokens = countRawUsage.OutputTokens,
                ReasoningOutputTokens = countRawUsage.ReasoningOutputTokens,
                TotalTokens = countRawUsage.TotalTokens,
                IsFallbackModel = countIsFallbackModel,
                ServiceTier = state.CurrentServiceTier,
            },
            visit);
    }

    // `.map(str::trim).filter(|id| !id.is_empty())`
    private static string? TrimmedNonEmpty(string? value)
    {
        if (value is null)
        {
            return null;
        }
        var trimmed = Wire.RustTrim(value);
        return trimmed.Length > 0 ? trimmed : null;
    }

    // Port of parser.rs: SESSION_META_MARKER.matches. The Rust prefilter is an exact "could spell `session_meta`"
    // test (verbatim or with JSON escapes); the caller always verifies with a real parse, so a conservative
    // superset (contains the marker, or contains any escape) yields the identical outcome.
    private static bool SessionMetaMarkerMatches(ReadOnlySpan<byte> line) =>
        line.IndexOf("session_meta"u8) >= 0 || line.IndexOf((byte)'\\') >= 0;

    // Port of parser.rs: codex_line_usage_kind
    internal static CodexLineKind? CodexLineUsageKind(ReadOnlySpan<byte> line)
    {
        if (VerbatimLineUsageKind(line) is { } kind)
        {
            return kind;
        }
        return EscapedUsageMarkers.MatchesEscaped(line) ? CodexLineKind.Escaped : null;
    }

    // Port of parser.rs: verbatim_line_usage_kind
    private static CodexLineKind? VerbatimLineUsageKind(ReadOnlySpan<byte> line)
    {
        var (hasTurnContext, hasEventMsg, hasTokenCount, hasThreadSettingsApplied, hasTokenUsageRecord, hasCompacted) =
            CodexLineTypeFlags(line);
        if (hasTurnContext
            || hasTokenUsageRecord
            || hasCompacted
            || (hasEventMsg && (hasTokenCount || hasThreadSettingsApplied)))
        {
            return CodexLineKind.Session;
        }
        return HasHeadlessUsageField(line) ? CodexLineKind.Headless : null;
    }

    // Port of parser.rs: has_headless_usage_field
    internal static bool HasHeadlessUsageField(ReadOnlySpan<byte> line)
    {
        // KEY_END_FINDER = Finder::new(br#"":"#)
        ReadOnlySpan<byte> keyEnd = "\":"u8;
        int from = 0;
        while (from <= line.Length)
        {
            int found = line[from..].IndexOf(keyEnd);
            if (found < 0)
            {
                return false;
            }
            int end = from + found;
            var key = line[..end];
            if (key.EndsWith("\"usage"u8)
                || key.EndsWith("\"input_tokens"u8)
                || key.EndsWith("\"prompt_tokens"u8))
            {
                return true;
            }
            from = end + keyEnd.Length;
        }
        return false;
    }

    // Port of parser.rs: codex_line_type_flags
    private static (bool, bool, bool, bool, bool, bool) CodexLineTypeFlags(ReadOnlySpan<byte> line)
    {
        ReadOnlySpan<byte> typeKey = "\"type\""u8;
        int start = 0;
        bool hasTurnContext = false;
        bool hasEventMsg = false;
        bool hasTokenCount = false;
        bool hasThreadSettingsApplied = false;
        bool hasTokenUsageRecord = false;
        bool hasCompacted = false;
        while (start < line.Length)
        {
            int index = line[start..].IndexOf(typeKey);
            if (index < 0)
            {
                break;
            }
            int keyStart = start + index;
            int cursor = SkipJsonWhitespace(line, keyStart + typeKey.Length);
            if (cursor >= line.Length || line[cursor] != (byte)':')
            {
                start = keyStart + typeKey.Length;
                continue;
            }
            cursor = SkipJsonWhitespace(line, cursor + 1);
            if (cursor >= line.Length || line[cursor] != (byte)'"')
            {
                start = cursor + 1;
                continue;
            }
            cursor += 1;
            hasTurnContext |= JsonStringValueMatches(line, cursor, "turn_context"u8);
            hasEventMsg |= JsonStringValueMatches(line, cursor, "event_msg"u8);
            hasTokenCount |= JsonStringValueMatches(line, cursor, "token_count"u8);
            hasThreadSettingsApplied |= JsonStringValueMatches(line, cursor, "thread_settings_applied"u8);
            hasTokenUsageRecord |= JsonStringValueMatches(line, cursor, "token_usage_record"u8);
            hasCompacted |= JsonStringValueMatches(line, cursor, "compacted"u8);
            if (hasTurnContext
                || hasTokenUsageRecord
                || hasCompacted
                || (hasEventMsg && (hasTokenCount || hasThreadSettingsApplied)))
            {
                return (hasTurnContext, hasEventMsg, hasTokenCount, hasThreadSettingsApplied, hasTokenUsageRecord, hasCompacted);
            }
            start = cursor + 1;
        }
        return (hasTurnContext, hasEventMsg, hasTokenCount, hasThreadSettingsApplied, hasTokenUsageRecord, hasCompacted);
    }

    // Port of parser.rs: json_string_value_matches
    private static bool JsonStringValueMatches(ReadOnlySpan<byte> line, int start, ReadOnlySpan<byte> value) =>
        start + value.Length <= line.Length
        && line.Slice(start, value.Length).SequenceEqual(value)
        && start + value.Length < line.Length
        && line[start + value.Length] == (byte)'"';

    // Port of parser.rs: skip_json_whitespace
    private static int SkipJsonWhitespace(ReadOnlySpan<byte> line, int index)
    {
        while (index < line.Length && line[index] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t')
        {
            index++;
        }
        return index;
    }

    // Port of parser.rs: codex_session_id
    public static string CodexSessionId(string sessionsDir, string path)
    {
        var relative = PathUtil.TrimPrefix(path, sessionsDir);
        var key = RustPath.WithoutExtension(RolloutReader.UncompressedRolloutPath(relative));
        // Path::components(): a leading root is its own component (`\`), a drive prefix is followed by the root.
        var components = new List<string>();
        if (key.Length > 0 && (key[0] == '\\' || key[0] == '/'))
        {
            components.Add("\\");
        }
        var parts = key.Split('\\', '/');
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0 || part == ".")
            {
                continue;
            }
            components.Add(part);
            if (i == 0 && part.Length == 2 && part[1] == ':' && char.IsAsciiLetter(part[0])
                && parts.Length > 1)
            {
                components.Add("\\");
            }
        }
        var sessionId = string.Join("/", components);
        if (sessionId.Length == 0)
        {
            sessionId = "unknown";
        }
        return sessionId;
    }

    // Port of parser.rs: ESCAPED_USAGE_MARKERS (ccusage-core fast/prefilter.rs: LinePrefilter::any + matches_escaped)
    private static class EscapedUsageMarkers
    {
        private static readonly Marker[] Markers =
        {
            new("\"type\""u8),
            new("turn_context"u8),
            new("event_msg"u8),
            new("token_count"u8),
            new("thread_settings_applied"u8),
            new("token_usage_record"u8),
            new("compacted"u8),
            new("\"usage\""u8),
            new("\"input_tokens\""u8),
            new("\"prompt_tokens\""u8),
        };

        private static readonly bool[] Escapable = BuildEscapable();
        private static readonly bool ShortEscapable = BuildShortEscapable();

        private static bool[] BuildEscapable()
        {
            var set = new bool[256];
            foreach (var marker in Markers)
            {
                for (int i = 0; i < marker.Bytes.Length; i++)
                {
                    if (marker.Content[i])
                    {
                        set[marker.Bytes[i]] = true;
                    }
                }
            }
            return set;
        }

        private static bool BuildShortEscapable()
        {
            // SHORT_ESCAPE_BYTES = ['"', '\\', '/', 0x08, 0x0c, '\n', '\r', '\t']
            foreach (byte b in new byte[] { (byte)'"', (byte)'\\', (byte)'/', 0x08, 0x0c, (byte)'\n', (byte)'\r', (byte)'\t' })
            {
                if (Escapable[b])
                {
                    return true;
                }
            }
            return false;
        }

        private sealed class Marker
        {
            public readonly byte[] Bytes;
            public readonly bool[] Content;

            public Marker(ReadOnlySpan<byte> marker)
            {
                Bytes = marker.ToArray();
                bool inString = Bytes.Length == 0 || Bytes[0] != (byte)'"';
                Content = new bool[Bytes.Length];
                for (int i = 0; i < Bytes.Length; i++)
                {
                    if (Bytes[i] == (byte)'"')
                    {
                        inString = !inString;
                        Content[i] = false;
                    }
                    else
                    {
                        Content[i] = inString;
                    }
                }
            }

            // Port of prefilter.rs: Marker::spelled_around
            public bool SpelledAround(ReadOnlySpan<byte> line, int start, int end, byte value)
            {
                if (!Escapable[value])
                {
                    return false;
                }
                int limit = Math.Min(Bytes.Length, start + 1);
                for (int index = 0; index < limit; index++)
                {
                    if (Bytes[index] == value
                        && Content[index]
                        && line.Slice(start - index, index).SequenceEqual(Bytes.AsSpan(0, index))
                        && MatchesAt(index + 1, line[end..]))
                    {
                        return true;
                    }
                }
                return false;
            }

            // Port of prefilter.rs: Marker::matches_at
            private bool MatchesAt(int index, ReadOnlySpan<byte> rest)
            {
                for (int i = index; i < Bytes.Length; i++)
                {
                    byte expected = Bytes[i];
                    bool isContent = Content[i];
                    int len;
                    if (rest.Length > 0 && rest[0] == (byte)'\\' && isContent)
                    {
                        var (decoded, escapeLen) = DecodeEscape(rest);
                        if (decoded is { } b && b == expected)
                        {
                            len = escapeLen;
                        }
                        else
                        {
                            return false;
                        }
                    }
                    else if (rest.Length > 0 && rest[0] == expected)
                    {
                        len = 1;
                    }
                    else
                    {
                        return false;
                    }
                    rest = rest[len..];
                }
                return true;
            }
        }

        // Port of prefilter.rs: LinePrefilter::matches_escaped
        public static bool MatchesEscaped(ReadOnlySpan<byte> line)
        {
            // pending = every marker; all = false
            ulong pending = (1UL << Markers.Length) - 1;
            int from = 0;
            while (NextEscape(line, from) is { } start)
            {
                var (decoded, len) = DecodeEscape(line[start..]);
                from = start + len;
                if (decoded is not { } value || !Escapable[value])
                {
                    continue;
                }
                for (int index = 0; index < Markers.Length; index++)
                {
                    if (((pending >> index) & 1) == 1 && Markers[index].SpelledAround(line, start, from, value))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // Port of prefilter.rs: LinePrefilter::next_escape
        private static int? NextEscape(ReadOnlySpan<byte> line, int from)
        {
            if (ShortEscapable)
            {
                int offset = line[from..].IndexOf((byte)'\\');
                return offset >= 0 ? from + offset : null;
            }
            ReadOnlySpan<byte> unicodeEscape = "\\u00"u8;
            while (true)
            {
                int found = line[from..].IndexOf(unicodeEscape);
                if (found < 0)
                {
                    return null;
                }
                int start = from + found;
                if (PrecededByPairedBackslashes(line, start))
                {
                    return start;
                }
                from = start + 2;
            }
        }

        // Port of prefilter.rs: preceded_by_paired_backslashes
        private static bool PrecededByPairedBackslashes(ReadOnlySpan<byte> line, int start)
        {
            int count = 0;
            for (int i = start - 1; i >= 0 && line[i] == (byte)'\\'; i--)
            {
                count++;
            }
            return count % 2 == 0;
        }

        // Port of prefilter.rs: decode_escape
        private static (byte? Decoded, int Len) DecodeEscape(ReadOnlySpan<byte> escape)
        {
            if (escape.Length < 2)
            {
                return (null, 1);
            }
            byte decoded;
            switch (escape[1])
            {
                case (byte)'"': decoded = (byte)'"'; break;
                case (byte)'\\': decoded = (byte)'\\'; break;
                case (byte)'/': decoded = (byte)'/'; break;
                case (byte)'b': decoded = 0x08; break;
                case (byte)'f': decoded = 0x0c; break;
                case (byte)'n': decoded = (byte)'\n'; break;
                case (byte)'r': decoded = (byte)'\r'; break;
                case (byte)'t': decoded = (byte)'\t'; break;
                case (byte)'u':
                {
                    if (escape.Length < 6)
                    {
                        return (null, 2);
                    }
                    uint code = 0;
                    for (int i = 2; i < 6; i++)
                    {
                        byte digit = escape[i];
                        int d;
                        if (digit >= (byte)'0' && digit <= (byte)'9') d = digit - '0';
                        else if (digit >= (byte)'a' && digit <= (byte)'f') d = digit - 'a' + 10;
                        else if (digit >= (byte)'A' && digit <= (byte)'F') d = digit - 'A' + 10;
                        else return (null, 2);
                        code = (code << 4) | (uint)d;
                    }
                    // u8::try_from(code).ok().filter(u8::is_ascii)
                    return (code < 0x80 ? (byte)code : null, 6);
                }
                default:
                    return (null, 2);
            }
            return (decoded, 2);
        }
    }
}
