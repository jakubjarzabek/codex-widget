using CodexUsage.Parsing;
using CodexUsage.Paths;

namespace CodexUsage.Replay;

// Port of replay.rs: CodexSessionMetadata
internal sealed class CodexSessionMetadata
{
    public bool IsSessionMeta { get; init; }
    public string? SessionId { get; init; }
    public string? ParentId { get; init; }
    public string? LineageParentId { get; init; }
    public long? Timestamp { get; init; }
    public bool Spawned { get; init; }

    // Port of replay.rs: CodexSessionMetadata::is_fork
    public bool IsFork() => ParentId is not null;
}

// Port of replay.rs: read_codex_session_metadata / session_metadata_from_line
// (+ the session_id.rs helpers `rollout_identity`, `normalize_session_id`, `is_codex_uuid` they depend on)
internal static class SessionMetadata
{
    // Port of replay.rs: read_codex_session_metadata (diagnostics dropped)
    public static CodexSessionMetadata? ReadCodexSessionMetadata(string path)
    {
        var result = RolloutReader.Read<CodexSessionMetadata>(
            path,
            RolloutReader.PROBE_BUFFER_SIZE,
            false,
            (in Line line, string _) => LineFlow<CodexSessionMetadata>.Break(SessionMetadataFromLine(path, line.Raw)));
        if (result.IsErr)
        {
            return null;
        }
        // Ok(Some(metadata)) => metadata; Ok(None) => Option::unwrap_or_default
        return result.Status == ReadStatus.Broke ? result.Value! : new CodexSessionMetadata();
    }

    // Port of replay.rs: session_metadata_from_line
    public static CodexSessionMetadata SessionMetadataFromLine(string path, ReadOnlySpan<byte> line)
    {
        var value = CodexSessionMeta.Parse(line);
        if (value is null)
        {
            return new CodexSessionMetadata();
        }
        var payload = value.EntryType == "session_meta" ? value.Payload : null;
        string? spawnParentId = payload?.Source?.Subagent?.ThreadSpawn?.ParentThreadId;
        if (spawnParentId is { Length: 0 })
        {
            spawnParentId = null;
        }
        string? sessionId = payload?.Id;
        string? lineageParentId = null;
        if (payload is not null)
        {
            var forked = payload.ForkedFromId;
            lineageParentId = forked is { Length: > 0 } ? forked : spawnParentId;
        }
        string? parentId = null;
        if (lineageParentId is not null && payload is not null && payload.HistoryBase is null
            && !IsThreadRollout(path, sessionId))
        {
            parentId = lineageParentId;
        }
        return new CodexSessionMetadata
        {
            IsSessionMeta = value.EntryType == "session_meta",
            Timestamp = CodexTimestamps.CodexTimestampInstant(value.Timestamp),
            SessionId = sessionId,
            ParentId = parentId,
            LineageParentId = lineageParentId,
            Spawned = spawnParentId is not null,
        };
    }

    // path.file_name().to_str().and_then(rollout_identity)
    //     .is_some_and(|(thread, rollout)| thread != rollout && session_id == Some(thread))
    private static bool IsThreadRollout(string path, string? sessionId)
    {
        var name = RustFileName(path);
        if (name is null || RolloutIdentity(name) is not { } identity)
        {
            return false;
        }
        return identity.Thread != identity.Rollout && sessionId == identity.Thread;
    }

    // Rust Path::file_name: the last component, None for "..", "." and empty paths.
    private static string? RustFileName(string path)
    {
        var end = path.Length;
        while (end > 0 && (path[end - 1] == '/' || path[end - 1] == '\\'))
        {
            end--;
        }
        var start = end;
        while (start > 0 && path[start - 1] != '/' && path[start - 1] != '\\')
        {
            start--;
        }
        var name = path[start..end];
        return name.Length == 0 || name == ".." || name == "." ? null : name;
    }

    // Port of session_id.rs: normalize_session_id
    internal static string NormalizeSessionId(string value)
    {
        const string prefix = "codex://threads/";
        if (value.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = value[prefix.Length..];
        }
        if (value.EndsWith(".zst", StringComparison.Ordinal))
        {
            value = value[..^4];
        }
        if (value.EndsWith(".jsonl", StringComparison.Ordinal))
        {
            value = value[..^6];
        }
        return value;
    }

    // Port of session_id.rs: rollout_identity
    internal static (string Thread, string Rollout)? RolloutIdentity(string value)
    {
        var normalized = NormalizeSessionId(value);
        var name = normalized[(normalized.LastIndexOf('/') + 1)..];
        const string rolloutPrefix = "rollout-";
        if (!name.StartsWith(rolloutPrefix, StringComparison.Ordinal))
        {
            return null;
        }
        name = name[rolloutPrefix.Length..];
        if (name.Length < 20)
        {
            return null;
        }
        for (int index = 0; index < 20; index++)
        {
            char c = name[index];
            bool ok = index switch
            {
                4 or 7 or 13 or 16 or 19 => c == '-',
                10 => c == 'T',
                _ => c >= '0' && c <= '9',
            };
            if (!ok)
            {
                return null;
            }
        }
        var ids = name[20..];
        string threadId;
        string rolloutId;
        int underscore = ids.IndexOf('_');
        if (underscore >= 0)
        {
            threadId = ids[..underscore];
            rolloutId = ids[(underscore + 1)..];
        }
        else
        {
            threadId = ids;
            rolloutId = ids;
        }
        return IsCodexUuid(threadId) && IsCodexUuid(rolloutId) ? (threadId, rolloutId) : null;
    }

    // Port of session_id.rs: is_codex_uuid
    internal static bool IsCodexUuid(string value)
    {
        if (value.Length != 36)
        {
            return false;
        }
        for (int index = 0; index < value.Length; index++)
        {
            char c = value[index];
            bool ok = index is 8 or 13 or 18 or 23
                ? c == '-'
                : (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok)
            {
                return false;
            }
        }
        return true;
    }
}
