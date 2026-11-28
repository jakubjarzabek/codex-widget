using CodexUsage.Model;
using CodexUsage.Speed;

namespace CodexUsage.Paths;

// Port of paths.rs: CodexUsageSource
internal sealed record CodexUsageSource(string Dir, string DedupeScope, CodexServiceTier? ConfiguredTier)
{
    /// <summary>Port of paths/test_support.rs: CodexUsageSource::new.</summary>
    public CodexUsageSource(string dir, string dedupeScope) : this(dir, dedupeScope, null) { }
}

/// <summary>One discovered rollout: its path, the sessions dir it was found under, the source group, and the global file index.</summary>
internal sealed record CodexUsageFile(string Path, string SessionsDir, int Group, int Index);

// Port of paths.rs: CodexUsageFileGroup
internal sealed record CodexUsageFileGroup(CodexUsageSource Source, List<CodexUsageFile> Files);

/// <summary>Port of paths.rs (home / source / file discovery) and roots.rs / home.rs path parsing.</summary>
internal static class CodexHomes
{
    // Port of paths.rs: codex_home_paths  (RootsEnv::List("CODEX_HOME"))
    public static List<string> CodexHomePaths() => CodexHomePathsIn(Environment.GetEnvironmentVariable);

    /// <summary>Same as <see cref="CodexHomePaths()"/> with an injectable environment lookup (tests).</summary>
    internal static List<string> CodexHomePathsIn(Func<string, string?> getEnv)
    {
        var home = HomeDirIn(getEnv);
        var raw = getEnv("CODEX_HOME");
        List<string>? configured = null;
        if (raw is not null)
        {
            configured = ParsePaths(raw.Split(','), home);
        }
        var candidates = configured ?? DefaultCandidates(home);
        return Directories(candidates);
    }

    /// <summary>
    /// For explicit lists (<c>ReportRequest.CodexHomes</c>): each entry is handled like a <c>CODEX_HOME</c> entry
    /// (trim, drop blanks, expand <c>~</c>, dedupe by directory identity, drop non-directories). When no entry
    /// is left, falls back to <c>~/.codex</c>. Entries are not split on commas.
    /// </summary>
    public static List<string> NormalizeHomes(IEnumerable<string> raw) =>
        NormalizeHomesIn(raw, Environment.GetEnvironmentVariable);

    internal static List<string> NormalizeHomesIn(IEnumerable<string> raw, Func<string, string?> getEnv)
    {
        var home = HomeDirIn(getEnv);
        var candidates = ParsePaths(raw, home) ?? DefaultCandidates(home);
        return Directories(candidates);
    }

    // Port of roots.rs: RootsEnv::candidates default branch (default_candidates)
    private static List<string> DefaultCandidates(string? home) =>
        home is null ? new List<string>() : new List<string> { Path.Combine(home, ".codex") };

    // Port of home.rs: home_dir_in / home_dir_from_env
    internal static string? HomeDirIn(Func<string, string?> getEnv)
    {
        var home = getEnv("HOME");
        if (!string.IsNullOrEmpty(home))
        {
            return home;
        }
        var profile = getEnv("USERPROFILE");
        if (!string.IsNullOrEmpty(profile))
        {
            return profile;
        }
        var drive = getEnv("HOMEDRIVE");
        var path = getEnv("HOMEPATH");
        if (drive is null || path is null || drive.Length == 0 || path.Length == 0)
        {
            return null;
        }
        return drive + path;
    }

    // Port of home.rs: parse_paths (path_entries + expand_home). null when no entries remain.
    internal static List<string>? ParsePaths(IEnumerable<string> entries, string? home)
    {
        var kept = new List<string>();
        foreach (var entry in entries)
        {
            var trimmed = entry.Trim();
            if (trimmed.Length != 0)
            {
                kept.Add(trimmed);
            }
        }
        if (kept.Count == 0)
        {
            return null;
        }
        var result = new List<string>();
        foreach (var entry in kept)
        {
            var expanded = ExpandHome(entry, home);
            if (expanded is not null)
            {
                result.Add(expanded);
            }
        }
        return result;
    }

    // Port of home.rs: expand_home
    private static string? ExpandHome(string entry, string? home)
    {
        if (entry == "~")
        {
            return home;
        }
        if (!entry.StartsWith("~/", StringComparison.Ordinal))
        {
            return entry;
        }
        if (home is null)
        {
            return null;
        }
        var rest = entry[2..].Replace('/', Path.DirectorySeparatorChar);
        return Path.Combine(home, rest);
    }

    // Port of roots.rs: directories / directories_with
    internal static List<string> Directories(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(PathUtil.IdentityComparer);
        var result = new List<string>();
        foreach (var path in paths)
        {
            if (!Directory.Exists(path))
            {
                continue;
            }
            if (seen.Add(PathUtil.PathIdentity(path)))
            {
                result.Add(path);
            }
        }
        return result;
    }

    // Port of paths.rs: codex_usage_sources
    public static List<CodexUsageSource> CodexUsageSources() => CodexUsageSourcesFromHomes(CodexHomePaths());

    // Port of paths.rs: codex_usage_sources_from_homes
    public static List<CodexUsageSource> CodexUsageSourcesFromHomes(IEnumerable<string> homes)
    {
        var paths = new List<CodexUsageSource>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in homes)
        {
            var configuredTier = CodexSpeed.ConfiguredTier(path);
            CodexUsageSource Source(string dir) => new(dir, path, configuredTier);
            var sessions = Path.Combine(path, "sessions");
            var archivedSessions = Path.Combine(path, "archived_sessions");
            var foundUsageDir = false;
            if (Directory.Exists(sessions))
            {
                if (seen.Add(PathUtil.ComponentKey(sessions)))
                {
                    paths.Add(Source(sessions));
                }
                foundUsageDir = true;
            }
            if (Directory.Exists(archivedSessions))
            {
                if (seen.Add(PathUtil.ComponentKey(archivedSessions)))
                {
                    paths.Add(Source(archivedSessions));
                }
                foundUsageDir = true;
            }
            if (!foundUsageDir && seen.Add(PathUtil.ComponentKey(path)))
            {
                paths.Add(Source(path));
            }
        }
        return paths;
    }

    // Port of paths.rs: codex_usage_file_key
    private static (string Scope, string Relative) CodexUsageFileKey(CodexUsageSource source, string file)
    {
        var relative = PathUtil.TrimPrefix(file, source.Dir);
        return (PathUtil.ComponentKey(source.DedupeScope), RolloutReader.UncompressedRolloutPath(relative));
    }

    /// <summary>
    /// Port of paths.rs: visit_deduped_codex_usage_files. Sequential order: sources in order; per source a DFS walk in
    /// code-point path order. A file whose (dedupe scope, relative path minus <c>.zst</c>) key was already seen is
    /// skipped, so the FIRST one visited wins (plain <c>x.jsonl</c> sorts before <c>x.jsonl.zst</c> in the same
    /// directory; <c>sessions</c> precedes <c>archived_sessions</c>). The visitor gets (group, path); callers assign
    /// the global index as a running counter over visited files.
    /// </summary>
    public static void VisitDedupedCodexUsageFiles(IReadOnlyList<CodexUsageSource> sources, Action<int, string> visit)
    {
        var seen = new HashSet<(string, string)>();
        for (var group = 0; group < sources.Count; group++)
        {
            var source = sources[group];
            var g = group;
            Walk.VisitFilesMatching(
                source.Dir,
                RolloutReader.IsRolloutFile,
                path =>
                {
                    // NOTE(2026-10-14, #1890): Codex restores the plain `.jsonl` before deleting the compressed copy on resume. Prefer the plain rollout while both exist.
                    if (seen.Add(CodexUsageFileKey(source, path)))
                    {
                        visit(g, path);
                    }
                    return true;
                });
        }
    }

    // Port of paths.rs: collect_deduped_codex_usage_files (+ discovery.rs: index_discovered running index).
    public static List<CodexUsageFileGroup> CollectDedupedCodexUsageFiles(IReadOnlyList<CodexUsageSource> sources)
    {
        var groups = sources.Select(source => new CodexUsageFileGroup(source, new List<CodexUsageFile>())).ToList();
        var index = 0;
        VisitDedupedCodexUsageFiles(sources, (group, path) =>
        {
            groups[group].Files.Add(new CodexUsageFile(path, sources[group].Dir, group, index));
            index++;
        });
        return groups;
    }
}

// Port of adapters/common/src/timestamps.rs: file_mtime
internal static class FileTimes
{
    /// <summary>UTC milliseconds since the Unix epoch, or null when the metadata/mtime cannot be read or predates the epoch.</summary>
    public static long? FileMtime(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return null;
            }
            var ticks = File.GetLastWriteTimeUtc(path).Ticks - DateTime.UnixEpoch.Ticks;
            return ticks < 0 ? null : ticks / TimeSpan.TicksPerMillisecond;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException)
        {
            return null;
        }
    }
}
