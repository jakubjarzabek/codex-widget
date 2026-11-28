namespace CodexUsage.Paths;

// Port of reader.rs
internal static class RolloutReader
{
    // Port of reader.rs: READ_BUFFER_SIZE
    public const int READ_BUFFER_SIZE = 128 * 1024;

    // Port of reader.rs: PROBE_BUFFER_SIZE
    // NOTE(2026-11-16, #2102): Codex embeds `base_instructions` in the first `session_meta` line. A 64 KiB probe fits the observed first lines of up to 49.4 KB without growing.
    public const int PROBE_BUFFER_SIZE = 64 * 1024;

    // Port of reader.rs: is_rollout_file
    public static bool IsRolloutFile(string path) =>
        RustPath.Extension(path) == "jsonl" || IsCompressedRollout(path);

    // Port of reader.rs: is_compressed_rollout
    private static bool IsCompressedRollout(string path)
    {
        if (RustPath.Extension(path) != "zst")
        {
            return false;
        }
        var stem = RustPath.FileStem(path);
        return stem is not null && RustPath.Extension(stem) == "jsonl";
    }

    // Port of reader.rs: uncompressed_rollout_path
    public static string UncompressedRolloutPath(string path) =>
        IsCompressedRollout(path) ? RustPath.WithoutExtension(path) : path;

    // Port of reader.rs: other_encoding_path
    private static string OtherEncodingPath(string path) =>
        IsCompressedRollout(path) ? RustPath.WithoutExtension(path) : path + ".zst";

    // Port of reader.rs: rollout_policy
    // NOTE(2026-10-14, #1890): Codex can compress or restore a rollout after discovery. The other encoding can still hold the same rollout.
    public static ReadPolicy RolloutPolicy(string path, int capacity, bool keepRecords) =>
        ReadPolicy.Plain with
        {
            Capacity = capacity,
            Compressed = IsCompressedRollout(path),
            RetryMissing = OtherEncodingPath,
            Interrupted = keepRecords ? KeepInterruption : RejectInterruption,
        };

    // Port of reader.rs: keep_interruption
    internal static Interruption KeepInterruption(ReadFailure failure)
    {
        if (failure.CompleteLines == 0)
        {
            return RejectInterruption(failure);
        }
        // "zstd stream ends inside a frame; earlier records were kept" vs "rollout read failed" (SkipKind::ReadInterrupted)
        return failure.ErrorKind == IoErrorKind.UnexpectedEof ? Interruption.KeepUnit : Interruption.KeepRecords;
    }

    // Port of reader.rs: reject_interruption
    internal static Interruption RejectInterruption(ReadFailure failure) => Interruption.RejectRecords;

    /// <summary>
    /// Mirrors <c>jsonl::read(path, diagnostics, rollout_policy(path, capacity, keepRecords), visit)</c>.
    /// Lines are streamed to the visitor; nothing is buffered or retracted (see <see cref="Jsonl.Read{B}"/>).
    /// </summary>
    public static ReadResult<B> Read<B>(string path, int capacity, bool keepRecords, Jsonl.LineVisitor<B> visit) =>
        Jsonl.Read(path, RolloutPolicy(path, capacity, keepRecords), visit);
}

/// <summary>Rust <c>std::path::Path</c> string semantics needed by the ports (extension, stem, component equality).</summary>
internal static class RustPath
{
    private static string FileName(string path)
    {
        var end = path.Length;
        while (end > 0 && IsSep(path[end - 1]))
        {
            end--;
        }
        var start = end;
        while (start > 0 && !IsSep(path[start - 1]))
        {
            start--;
        }
        return path[start..end];
    }

    private static bool IsSep(char c) => c == '/' || c == '\\';

    // Rust Path::extension: None for "..", for names without '.', and for dot-files like ".jsonl".
    public static string? Extension(string path)
    {
        var name = FileName(path);
        if (name == ".." || name == ".")
        {
            return null;
        }
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? null : name[(dot + 1)..];
    }

    // Rust Path::file_stem
    public static string? FileStem(string path)
    {
        var name = FileName(path);
        if (name.Length == 0 || name == "..")
        {
            return null;
        }
        var dot = name.LastIndexOf('.');
        return dot <= 0 ? name : name[..dot];
    }

    // Rust path.with_extension("")
    public static string WithoutExtension(string path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        if (name.Length == 0 || name == ".." || dot <= 0)
        {
            return path;
        }
        var end = path.Length;
        while (end > 0 && IsSep(path[end - 1]))
        {
            end--;
        }
        return path[..(end - (name.Length - dot))];
    }
}
