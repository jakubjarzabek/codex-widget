using System.Security;
using CodexUsage.Model;
using CodexUsage.Parsing;
using CodexUsage.Paths;
using CodexUsage.Replay;

namespace CodexUsage.Cache;

// Not a port of ccusage: ccusage is a one-shot CLI. This keeps per-file parse results between the loads of one
// UsageService so that a refresh only reads the rollouts that changed.

/// <summary>Size and last-write time of a rollout file; a different stamp means the file must be parsed again.</summary>
internal readonly record struct FileStamp(long Length, long LastWriteTicks)
{
    /// <summary>
    /// null = do not cache: the file does not exist, cannot be stat'ed, or is a link (a link's own size and time do not
    /// follow its target). A fresh <see cref="FileInfo"/> is used on purpose, not directory-enumeration data: NTFS leaves
    /// the directory entry's size/time stale while another process keeps the file open for writing.
    /// </summary>
    public static FileStamp? Of(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                return null;
            }
            // The mtime also feeds the fallback timestamp of headless events, so it is part of the stamp.
            return new FileStamp(info.Length, info.LastWriteTimeUtc.Ticks);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException or SecurityException)
        {
            return null;
        }
    }
}

/// <summary>Metadata (null when the read failed) and events of one rollout read.</summary>
internal sealed record CachedRollout(CodexSessionMetadata? Metadata, CodexTokenUsageEvent[] Events);

/// <summary>
/// Parse results per rollout file. Only complete reads are stored (an error or an interrupted read is returned as
/// parsed but retried on the next load). Cached events and parent usage are shared between loads; nothing mutates them.
/// Not thread-safe: <see cref="UsageService"/> locks around it.
/// </summary>
internal sealed class RolloutCache
{
    private sealed class Entry(FileStamp stamp)
    {
        public FileStamp Stamp { get; } = stamp;
        // The three read modes treat `session_meta` lines differently, so they cannot share a result.
        public CachedRollout? Head;
        public ParentUsage? Parent;
        public CachedRollout? Fork;
        public CodexForkReplay? ForkReplay;
    }

    private readonly Dictionary<(string SessionsDir, string Path), Entry> _entries = new();

    internal int Reads { get; private set; }
    internal int Count => _entries.Count;

    public CachedRollout ReadUnlessFork(string sessionsDir, string path)
    {
        var entry = EntryFor(sessionsDir, path);
        if (entry?.Head is { } cached)
        {
            return cached;
        }
        Reads++;
        var events = new List<CodexTokenUsageEvent>();
        var metadata = SessionParser.VisitCodexSessionFileUnlessFork(sessionsDir, path, events.Add, out bool complete);
        var result = new CachedRollout(metadata, events.ToArray());
        if (entry is not null && complete)
        {
            entry.Head = result;
        }
        return result;
    }

    public CachedRollout ReadFork(string sessionsDir, string path, CodexForkReplay? replay)
    {
        var entry = EntryFor(sessionsDir, path);
        if (entry?.Fork is { } cached && SameReplay(entry.ForkReplay, replay))
        {
            return cached;
        }
        Reads++;
        var events = new List<CodexTokenUsageEvent>();
        var metadata = SessionParser.VisitCodexSessionFileWithMetadata(sessionsDir, path, replay, events.Add, out bool complete);
        var result = new CachedRollout(metadata, events.ToArray());
        if (entry is not null && complete)
        {
            entry.Fork = result;
            entry.ForkReplay = replay;
        }
        return result;
    }

    public ParentUsage ReadParent(string sessionsDir, string path)
    {
        var entry = EntryFor(sessionsDir, path);
        if (entry?.Parent is { } cached)
        {
            return cached;
        }
        Reads++;
        var usage = CodexReplayPlan.ReadUsageEvents(sessionsDir, path, out bool complete);
        if (entry is not null && complete)
        {
            entry.Parent = usage;
        }
        return usage;
    }

    /// <summary>Drops the entries of files that are no longer listed.</summary>
    public void Retain(IEnumerable<CodexUsageFile> files)
    {
        var keep = new HashSet<(string, string)>(files.Select(f => (f.SessionsDir, f.Path)));
        foreach (var key in _entries.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _entries.Remove(key);
        }
    }

    // The stamp is taken BEFORE the file is opened, so bytes appended during the read are picked up by the next load.
    // A different stamp replaces the whole entry; a null stamp removes it and nothing is cached.
    private Entry? EntryFor(string sessionsDir, string path)
    {
        var key = (sessionsDir, path);
        if (FileStamp.Of(path) is not { } current)
        {
            _entries.Remove(key);
            return null;
        }
        if (!_entries.TryGetValue(key, out var entry) || entry.Stamp != current)
        {
            _entries[key] = entry = new Entry(current);
        }
        return entry;
    }

    // Compared by content on purpose: an active parent grows on every refresh but a child's inherited prefix
    // normally stays the same, so its children are not re-read.
    private static bool SameReplay(CodexForkReplay? a, CodexForkReplay? b)
    {
        if (a is not { } x || b is not { } y)
        {
            return a is null && b is null;
        }
        return string.Equals(x.MissingParent, y.MissingParent, StringComparison.Ordinal)
               && string.Equals(x.ChildId, y.ChildId, StringComparison.Ordinal)
               && x.EndsAtUsageRecord == y.EndsAtUsageRecord
               && x.ParentUsage.SequenceEqual(y.ParentUsage);
    }
}
