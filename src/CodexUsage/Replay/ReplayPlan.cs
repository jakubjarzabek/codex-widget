using CodexUsage.Cache;
using CodexUsage.Model;
using CodexUsage.Parsing;

namespace CodexUsage.Replay;

// Port of replay.rs: CodexReplayFile
internal sealed record CodexReplayFile(string Path, string SessionsDir, CodexSessionMetadata Metadata);

// Port of replay.rs: ParentReplay
internal sealed class ParentReplay
{
    public string? Path;
    public required string ParentId;
    public string? ChildId;
    public bool Unreadable;
    public long? ForkedAt;
    public bool Spawned;
}

// Port of replay.rs: ParentUsage
internal sealed class ParentUsage
{
    public List<long> Timestamps = new();
    public List<CodexRawUsage> Usage = new();
    public Dictionary<string, long?> Compactions = new(StringComparer.Ordinal);
}

// Port of replay.rs: CodexReplayPlan (sequential; diagnostics dropped)
internal sealed class CodexReplayPlan
{
    private readonly Dictionary<string, ParentReplay> _parentByChild;
    private readonly Dictionary<string, ParentUsage> _usageByParent;
    private readonly List<(string, string)> _lineageEdges;

    internal Dictionary<string, ParentReplay> ParentByChild => _parentByChild;
    internal Dictionary<string, ParentUsage> UsageByParent => _usageByParent;

    private CodexReplayPlan(
        Dictionary<string, ParentReplay> parentByChild,
        Dictionary<string, ParentUsage> usageByParent,
        List<(string, string)> lineageEdges)
    {
        _parentByChild = parentByChild;
        _usageByParent = usageByParent;
        _lineageEdges = lineageEdges;
    }

    // Port of replay.rs: CodexReplayPlan::for_selection
    // `selected` / `available`: (sessions_dir, files) groups.
    public static CodexReplayPlan ForSelection(
        IReadOnlyList<(string Dir, IReadOnlyList<string> Files)> selected,
        IReadOnlyList<(string Dir, IReadOnlyList<string> Files)> available)
    {
        var failedParentIds = new HashSet<string>(StringComparer.Ordinal);
        var files = ReadReplayFiles(CollectReplayFiles(selected), failedParentIds);
        return ForMetadata(files, available, failedParentIds);
    }

    // Port of replay.rs: CodexReplayPlan::for_metadata
    private static CodexReplayPlan ForMetadata(
        List<CodexReplayFile> files,
        IReadOnlyList<(string Dir, IReadOnlyList<string> Files)> available,
        HashSet<string> failedParentIds)
    {
        var children = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.Metadata.IsFork())
            {
                children.Add(file.Path);
            }
        }
        if (children.Count == 0)
        {
            return new CodexReplayPlan(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new());
        }
        var metadata = new Dictionary<string, CodexReplayFile>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            metadata[file.Path] = file;
        }
        var missing = CollectReplayFiles(available).Where(f => !metadata.ContainsKey(f.Path)).ToList();
        foreach (var file in ReadReplayFiles(missing, failedParentIds))
        {
            metadata[file.Path] = file;
        }
        var ordered = new List<CodexReplayFile>();
        foreach (var (_, paths) in available)
        {
            foreach (var path in paths)
            {
                if (metadata.Remove(path, out var file))
                {
                    ordered.Add(file);
                }
            }
        }
        return Create(ordered, (children, failedParentIds));
    }

    // Port of replay.rs: CodexReplayPlan::new
    public static CodexReplayPlan Create(
        List<CodexReplayFile> files,
        (HashSet<string> Children, HashSet<string> Failed)? selection = null,
        RolloutCache? cache = null)
    {
        var filesBySessionId = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.Metadata.SessionId is { } id)
            {
                if (!filesBySessionId.TryGetValue(id, out var list))
                {
                    filesBySessionId[id] = list = new List<string>();
                }
                list.Add(file.Path);
            }
        }
        var parentByChild = new Dictionary<string, ParentReplay>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (selection is { } sel && !sel.Children.Contains(file.Path))
            {
                continue;
            }
            if (file.Metadata.ParentId is not { } parentId)
            {
                continue;
            }
            string? path = FirstNonChildPath(filesBySessionId, parentId, file.Path);
            bool unreadable = path is null && selection is { } s && s.Failed.Contains(parentId);
            string? childId = file.Metadata.SessionId;
            if (childId is not null && childId.Trim().Length == 0)
            {
                childId = null;
            }
            // HashMap::collect: a later duplicate path overwrites the earlier one.
            parentByChild[file.Path] = new ParentReplay
            {
                Path = path,
                ParentId = parentId,
                ChildId = childId,
                Unreadable = unreadable,
                ForkedAt = file.Metadata.Timestamp,
                Spawned = file.Metadata.Spawned,
            };
        }
        var parentPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parent in parentByChild.Values)
        {
            if (parent.Path is not null)
            {
                parentPaths.Add(parent.Path);
            }
        }
        var parents = files.Where(f => parentPaths.Contains(f.Path)).Select(f => (f.Path, f.SessionsDir)).ToList();
        var usageByParent = new Dictionary<string, ParentUsage>(StringComparer.Ordinal);
        foreach (var (path, sessionsDir) in parents)
        {
            usageByParent[path] = cache is not null ? cache.ReadParent(sessionsDir, path) : ReadUsageEvents(sessionsDir, path, out _);
        }
        var edges = new List<(string, string)>();
        foreach (var file in files)
        {
            if (LineageEdge(file) is { } edge)
            {
                edges.Add(edge);
            }
        }
        return new CodexReplayPlan(parentByChild, usageByParent, edges);
    }

    // Port of replay.rs: CodexReplayPlan::lineage_edges
    public IReadOnlyList<(string, string)> LineageEdges() => _lineageEdges;

    // Port of replay.rs: CodexReplayPlan::fork_replay
    public CodexForkReplay? ForkReplay(string child)
    {
        if (!_parentByChild.TryGetValue(child, out var parent))
        {
            return null;
        }
        return new CodexForkReplay(
            ReplayPrefix(parent),
            parent.Path is null && !parent.Unreadable ? parent.ParentId : null,
            parent.ChildId,
            parent.Spawned);
    }

    // Port of replay.rs: CodexReplayPlan::replay_prefix
    private IReadOnlyList<CodexRawUsage> ReplayPrefix(ParentReplay parent)
    {
        if (parent.Path is null || !_usageByParent.TryGetValue(parent.Path, out var stream))
        {
            return Array.Empty<CodexRawUsage>();
        }
        int replayLen = stream.Usage.Count;
        if (parent.ForkedAt is { } forkedAt)
        {
            int position = stream.Timestamps.FindIndex(t => t > forkedAt);
            replayLen = position >= 0 ? position : stream.Usage.Count;
        }
        return stream.Usage.GetRange(0, replayLen);
    }

    // Port of replay.rs: CodexReplayPlan::is_replayed_compaction
    public bool IsReplayedCompaction(string child, string? responseId)
    {
        if (responseId is null || !_parentByChild.TryGetValue(child, out var parent))
        {
            return false;
        }
        if (parent.Path is null
            || !_usageByParent.TryGetValue(parent.Path, out var stream)
            || !stream.Compactions.TryGetValue(responseId, out var timestamp))
        {
            return false;
        }
        return parent.ForkedAt is not { } forkedAt || timestamp is not { } ts || ts <= forkedAt;
    }

    // Port of replay.rs: first_non_child_path
    private static string? FirstNonChildPath(
        Dictionary<string, List<string>> filesBySessionId, string parentId, string child)
    {
        if (!filesBySessionId.TryGetValue(parentId, out var candidates))
        {
            return null;
        }
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate, child, StringComparison.Ordinal))
            {
                return candidate;
            }
        }
        return null;
    }

    // Port of replay.rs: collect_replay_files
    internal static List<(string Path, string SessionsDir)> CollectReplayFiles(
        IEnumerable<(string Dir, IReadOnlyList<string> Files)> groups)
    {
        var result = new List<(string, string)>();
        foreach (var (dir, files) in groups)
        {
            foreach (var path in files)
            {
                result.Add((path, dir));
            }
        }
        return result;
    }

    // Port of replay.rs: lineage_edge
    private static (string, string)? LineageEdge(CodexReplayFile file) =>
        file.Metadata.SessionId is { } id && file.Metadata.LineageParentId is { } parent ? (id, parent) : null;

    // Port of replay.rs: read_lineage_edges
    public static List<(string, string)> ReadLineageEdges(IReadOnlyList<(string Path, string SessionsDir)> files)
    {
        var edges = new List<(string, string)>();
        foreach (var file in ReadReplayFiles(files, new HashSet<string>(StringComparer.Ordinal)))
        {
            if (LineageEdge(file) is { } edge)
            {
                edges.Add(edge);
            }
        }
        return edges;
    }

    // Port of replay.rs: read_replay_files + decode_probes
    private static List<CodexReplayFile> ReadReplayFiles(
        IReadOnlyList<(string Path, string SessionsDir)> files, HashSet<string> failedParentIds)
    {
        var result = new List<CodexReplayFile>();
        foreach (var (path, sessionsDir) in files)
        {
            var metadata = SessionMetadata.ReadCodexSessionMetadata(path);
            if (metadata is null)
            {
                var name = FileName(path);
                if (name is not null)
                {
                    var id = SessionMetadata.RolloutIdentity(name) is { } identity
                        ? identity.Thread
                        : SessionMetadata.NormalizeSessionId(name);
                    failedParentIds.Add(id);
                }
            }
            result.Add(new CodexReplayFile(path, sessionsDir, metadata ?? new CodexSessionMetadata()));
        }
        return result;
    }

    private static string? FileName(string path)
    {
        var name = System.IO.Path.GetFileName(path);
        return name.Length == 0 ? null : name;
    }

    // Port of replay.rs: read_usage_events
    internal static ParentUsage ReadUsageEvents(string sessionsDir, string path, out bool complete)
    {
        var stream = new ParentUsage();
        SessionParser.VisitCodexSessionFileWithCompactionHistory(
            sessionsDir,
            path,
            null,
            stream.Compactions,
            @event =>
            {
                if (@event.ResponseId is not null)
                {
                    return;
                }
                stream.Timestamps.Add(@event.Timestamp);
                stream.Usage.Add(@event.RawUsage());
            },
            out complete);
        return stream;
    }
}
