using System.Text;

namespace CodexUsage.Paths;

// Port of ccusage-cli home.rs path helpers + walk.rs.
internal static class PathUtil
{
    /// <summary>Comparer for path identities (Windows canonical paths are case-insensitive).</summary>
    public static StringComparer IdentityComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    // Port of home.rs: path_identity (`canonicalize`, falling back to the path itself).
    public static string PathIdentity(string path)
    {
        try
        {
            if (!Directory.Exists(path) && !File.Exists(path))
            {
                return path;
            }
            var full = Path.GetFullPath(path);
            FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
            var target = info.ResolveLinkTarget(true);
            var resolved = target?.FullName ?? full;
            var root = Path.GetPathRoot(resolved);
            if (resolved.Length > (root?.Length ?? 0))
            {
                resolved = resolved.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return resolved;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException)
        {
            return path;
        }
    }

    /// <summary>Rust <c>PathBuf</c> equality is component-wise: separators collapse, "." components vanish.</summary>
    public static string ComponentKey(string path)
    {
        var sb = new StringBuilder();
        var rooted = path.Length > 0 && (path[0] == '/' || path[0] == '\\');
        if (rooted)
        {
            sb.Append('\\');
        }
        foreach (var part in path.Split('/', '\\'))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }
            if (sb.Length > 0 && sb[^1] != '\\')
            {
                sb.Append('\\');
            }
            sb.Append(part);
        }
        return sb.ToString();
    }

    /// <summary>Rust <c>Path::trim_prefix</c> on component keys: the part of <paramref name="path"/> after <paramref name="prefix"/>
    /// (the path unchanged when it does not start with it).</summary>
    public static string TrimPrefix(string path, string prefix)
    {
        var p = ComponentKey(path);
        var pre = ComponentKey(prefix);
        if (pre.Length == 0)
        {
            return p;
        }
        if (p.Length > pre.Length && p.StartsWith(pre, StringComparison.Ordinal) && p[pre.Length] == '\\')
        {
            return p[(pre.Length + 1)..];
        }
        return p.Length == pre.Length && p == pre ? "" : p;
    }

    /// <summary>Order of Rust <c>OsStr::cmp</c> on Windows (WTF-8 bytes = code point order); ordinal elsewhere.</summary>
    public sealed class CodePointComparer : IComparer<string>
    {
        public static readonly CodePointComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var a = x!.EnumerateRunes().GetEnumerator();
            var b = y!.EnumerateRunes().GetEnumerator();
            while (true)
            {
                var ha = a.MoveNext();
                var hb = b.MoveNext();
                if (!ha || !hb)
                {
                    return ha == hb ? 0 : ha ? 1 : -1;
                }
                var c = a.Current.Value.CompareTo(b.Current.Value);
                if (c != 0)
                {
                    return c;
                }
            }
        }
    }
}

internal enum EntryKind
{
    Dir,
    File,
    Symlink,
    Other,
}

// Port of walk.rs (diagnostics dropped).
internal static class Walk
{
    // Port of walk.rs: collect_files_matching
    public static void CollectFilesMatching(string dir, Func<string, bool> matches, List<string> files) =>
        VisitFilesMatching(dir, matches, path =>
        {
            files.Add(path);
            return true;
        });

    // Port of walk.rs: collect_files_with_extension
    public static void CollectFilesWithExtension(string dir, string extension, List<string> files) =>
        CollectFilesMatching(dir, path => RustPath.Extension(path) == extension, files);

    // Port of walk.rs: any_file_matching
    public static bool AnyFileMatching(string dir, Func<string, bool> matches) =>
        VisitFilesMatching(dir, matches, _ => false);

    /// <summary>
    /// Port of walk.rs: visit_files_matching. <paramref name="visit"/> returns true to continue (ControlFlow::Continue),
    /// false to break. Returns true when the visitor broke (ControlFlow::Break).
    /// </summary>
    public static bool VisitFilesMatching(string dir, Func<string, bool> matches, Func<string, bool> visit)
    {
        var walk = new FileWalk(matches, visit);
        if (!walk.VisitDirectory(dir, PathUtil.PathIdentity(dir)))
        {
            return true;
        }
        while (walk.LinksAfterOrdinaryTree.Count > 0)
        {
            var path = walk.LinksAfterOrdinaryTree.Dequeue();
            if (!walk.VisitSymlink(path))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class FileWalk
    {
        private readonly Func<string, bool> _matches;
        private readonly Func<string, bool> _visit;
        private readonly HashSet<string> _seen = new(PathUtil.IdentityComparer);
        public readonly Queue<string> LinksAfterOrdinaryTree = new();

        public FileWalk(Func<string, bool> matches, Func<string, bool> visit)
        {
            _matches = matches;
            _visit = visit;
        }

        // Each Visit* returns true for ControlFlow::Continue.
        public bool VisitDirectory(string dir, string identity)
        {
            if (!_seen.Add(identity))
            {
                return true;
            }
            foreach (var (path, kind) in DirEntries(dir))
            {
                if (kind == EntryKind.Symlink)
                {
                    LinksAfterOrdinaryTree.Enqueue(path);
                }
                else if (IsCandidate(path, kind))
                {
                    var name = Path.GetFileName(path);
                    if (name.Length != 0)
                    {
                        if (!VisitEntry(path, kind, Path.Combine(identity, name)))
                        {
                            return false;
                        }
                    }
                }
            }
            return true;
        }

        public bool VisitSymlink(string path)
        {
            EntryKind kind;
            if (Directory.Exists(path))
            {
                kind = EntryKind.Dir;
            }
            else if (File.Exists(path))
            {
                kind = EntryKind.File;
            }
            else
            {
                return true;
            }
            if (!IsCandidate(path, kind))
            {
                return true;
            }
            var identity = PathUtil.PathIdentity(path);
            if (identity == path)
            {
                return true;
            }
            return VisitEntry(path, kind, identity);
        }

        private bool IsCandidate(string path, EntryKind kind) =>
            kind == EntryKind.Dir || (kind == EntryKind.File && _matches(path));

        private bool VisitEntry(string path, EntryKind kind, string identity)
        {
            if (kind == EntryKind.Dir)
            {
                return VisitDirectory(path, identity);
            }
            return _seen.Add(identity) ? _visit(path) : true;
        }
    }

    // Port of walk.rs: dir_entries (sorted by full path, code point order).
    public static List<(string Path, EntryKind Kind)> DirEntries(string dir)
    {
        var entries = new List<(string Path, EntryKind Kind)>();
        try
        {
            foreach (var info in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                EntryKind kind;
                try
                {
                    if (info.LinkTarget is not null)
                    {
                        kind = EntryKind.Symlink;
                    }
                    else if ((info.Attributes & FileAttributes.Directory) != 0)
                    {
                        kind = EntryKind.Dir;
                    }
                    else
                    {
                        kind = EntryKind.File;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                entries.Add((Path.Combine(dir, info.Name), kind));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException)
        {
            // Rust: read_dir failure returns no entries; an entry error drops just that entry
            // (diagnostics dropped). Keep whatever was enumerated before the failure.
        }
        entries.Sort((a, b) => PathUtil.CodePointComparer.Instance.Compare(a.Path, b.Path));
        return entries;
    }
}
