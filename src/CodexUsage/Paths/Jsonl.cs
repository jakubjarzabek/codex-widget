using ZstdSharp;

namespace CodexUsage.Paths;

// Subset of Rust std::io::ErrorKind that the jsonl reader distinguishes.
internal enum IoErrorKind
{
    NotFound,
    UnexpectedEof,
    Other,
}

internal sealed class JsonlIoException : IOException
{
    public IoErrorKind Kind { get; }

    public JsonlIoException(IoErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public static IoErrorKind KindOf(Exception error) => error switch
    {
        JsonlIoException e => e.Kind,
        FileNotFoundException or DirectoryNotFoundException => IoErrorKind.NotFound,
        EndOfStreamException => IoErrorKind.UnexpectedEof,
        _ => IoErrorKind.Other,
    };
}

// Port of jsonl.rs: Interruption. The payloads (UnitError text / SkipKind) are diagnostics and dropped;
// only the keep-vs-reject control flow of `finish` remains.
internal enum Interruption
{
    /// <summary>Err; records seen so far are rejected (default policy).</summary>
    Reject,
    /// <summary>Ok; the read ends here, earlier records are kept (frame torn, unit noted).</summary>
    KeepUnit,
    /// <summary>Ok; the read ends here, earlier records are kept.</summary>
    KeepRecords,
    /// <summary>Err; records seen so far are rejected.</summary>
    RejectRecords,
}

// Port of jsonl.rs: ReadFailure
internal readonly record struct ReadFailure(IoErrorKind ErrorKind, int CompleteLines, int TailBytes);

// Port of jsonl.rs: ReadPolicy (diagnostics-only fields `open_failure`, `stage_diagnostics` dropped).
internal readonly record struct ReadPolicy(
    int Capacity,
    bool Compressed,
    Func<string, string>? RetryMissing,
    Func<IoErrorKind, bool> KeepInterruptedTail,
    Func<ReadFailure, Interruption> Interrupted)
{
    // Port of jsonl.rs: ReadPolicy::PLAIN
    public static ReadPolicy Plain => new(
        Jsonl.DefaultBufferSize,
        false,
        null,
        static _ => false,
        static _ => Interruption.Reject);
}

// Port of jsonl.rs: Line (index + raw; `json`/`opened` are decode helpers, not needed by callers).
internal readonly struct Line
{
    private readonly byte[] _buffer;
    private readonly int _start;
    private readonly int _length;

    public Line(int index, byte[] buffer, int start, int length)
    {
        Index = index;
        _buffer = buffer;
        _start = start;
        _length = length;
    }

    /// <summary>0-based physical line index.</summary>
    public int Index { get; }

    /// <summary>Rust <c>Line::number</c>: 1-based line number.</summary>
    public int Number => Index + 1;

    /// <summary>Rust <c>current.raw</c>: the line as stored, including its "\n" terminator when present.
    /// Valid only during the visitor call (the buffer is reused).</summary>
    public ReadOnlySpan<byte> Raw => new(_buffer, _start, _length);

    /// <summary>Rust <c>Line::bytes</c>: raw without a single trailing "\n".</summary>
    public ReadOnlySpan<byte> Bytes
    {
        get
        {
            var raw = Raw;
            return raw.Length > 0 && raw[^1] == (byte)'\n' ? raw[..^1] : raw;
        }
    }

    /// <summary>Rust <c>Line::unterminated</c>.</summary>
    public bool Unterminated => _length == 0 || _buffer[_start + _length - 1] != (byte)'\n';
}

/// <summary>Port of <c>ControlFlow&lt;B&gt;</c> returned by the line visitor.</summary>
internal readonly struct LineFlow<B>
{
    public bool IsBreak { get; }
    public B? Value { get; }

    private LineFlow(bool isBreak, B? value)
    {
        IsBreak = isBreak;
        Value = value;
    }

    public static LineFlow<B> Continue() => new(false, default);
    public static LineFlow<B> Break(B value) => new(true, value);
}

internal enum ReadStatus
{
    /// <summary>Rust <c>Err(UnitError)</c>: open/read failure, or the interruption policy rejected the records.
    /// Lines already passed to the visitor are NOT retracted by Rust; see <see cref="Jsonl.Read{B}"/>.</summary>
    Err,
    /// <summary>Rust <c>Ok(Some(value))</c>: the visitor broke.</summary>
    Broke,
    /// <summary>Rust <c>Ok(None)</c>: read to the end (or interrupted with records kept).</summary>
    Completed,
}

/// <summary>Result of <see cref="Jsonl.Read{B}"/>.</summary>
/// <param name="Interruption">Set when the read failed midway (after open): the policy outcome.
/// <c>KeepUnit</c>/<c>KeepRecords</c> pair with <c>Completed</c>; <c>Reject</c>/<c>RejectRecords</c> with <c>Err</c>.</param>
internal readonly record struct ReadResult<B>(ReadStatus Status, B? Value, Interruption? Interruption)
{
    public bool IsErr => Status == ReadStatus.Err;
}

// Port of adapters/common/src/jsonl.rs (read path only).
internal static class Jsonl
{
    public const int DefaultBufferSize = 8 * 1024;

    /// <summary>Visitor: receives the line, and the path that was actually opened (differs from the requested
    /// path after <c>retry_missing</c>).</summary>
    public delegate LineFlow<B> LineVisitor<B>(in Line line, string openedPath);

    private sealed class Opened
    {
        public required Stream Stream;
        public required string Path;
    }

    // Port of jsonl.rs: open_input
    private static Stream OpenInput(string path, int capacity, bool compressed)
    {
        FileStream file;
        try
        {
            // Rust opens with FILE_SHARE_READ|WRITE|DELETE on Windows; Codex may still be appending.
            file = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                                          or NotSupportedException or System.Security.SecurityException)
        {
            throw new JsonlIoException(JsonlIoException.KindOf(error), error.Message, error);
        }

        if (!compressed)
        {
            return file;
        }
        return new ZstdFrameStream(file);
    }

    // Port of jsonl.rs: open (diagnostics emission dropped; control flow identical).
    private static Opened? Open(string path, ReadPolicy policy)
    {
        try
        {
            return new Opened { Stream = OpenInput(path, policy.Capacity, policy.Compressed), Path = path };
        }
        catch (JsonlIoException error) when (error.Kind == IoErrorKind.NotFound && policy.RetryMissing is not null)
        {
            var alternate = policy.RetryMissing(path);
            try
            {
                return new Opened { Stream = OpenInput(alternate, policy.Capacity, !policy.Compressed), Path = alternate };
            }
            catch (JsonlIoException)
            {
                return null;
            }
        }
        catch (JsonlIoException)
        {
            return null;
        }
    }

    // Port of jsonl.rs: finish. true = Ok, false = Err.
    private static bool Finish(ReadPolicy policy, ReadFailure? failure, out Interruption? interruption)
    {
        interruption = null;
        if (failure is { } f)
        {
            var outcome = policy.Interrupted(f);
            interruption = outcome;
            return outcome is Interruption.KeepUnit or Interruption.KeepRecords;
        }
        return true;
    }

    /// <summary>
    /// Port of jsonl.rs: <c>read</c>.
    /// <para>
    /// Lines are streamed to <paramref name="visit"/> as they are read; Rust does NOT buffer or retract them. When the
    /// result is <see cref="ReadStatus.Err"/> after some lines were visited (possible with
    /// <see cref="Interruption.RejectRecords"/>, e.g. a reject policy), the consumer's effects stay. With the keep
    /// policy (<c>RolloutReader.RolloutPolicy(..., keepRecords: true)</c>) an interruption after at least one complete
    /// line is Ok, and a failure before the first complete line is Err with nothing visited, so no discard is needed.
    /// </para>
    /// </summary>
    public static ReadResult<B> Read<B>(string path, ReadPolicy policy, LineVisitor<B> visit)
    {
        var opened = Open(path, policy);
        if (opened is null)
        {
            return new ReadResult<B>(ReadStatus.Err, default, null);
        }

        using var stream = opened.Stream;
        var capacity = Math.Max(policy.Capacity, 1);
        var reader = new LineReader(stream, new byte[capacity]);
        var index = 0;
        ReadFailure? failure = null;
        bool broke = false;
        B? found = default;
        while (true)
        {
            int start, length;
            try
            {
                if (!reader.NextLine(out start, out length))
                {
                    break;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ZstdException
                                              or UnauthorizedAccessException)
            {
                var kind = JsonlIoException.KindOf(error);
                var tailLength = reader.RestLength;
                if (tailLength != 0 && policy.KeepInterruptedTail(kind))
                {
                    var tail = new Line(index, reader.Buffer, reader.RestStart, tailLength);
                    _ = visit(in tail, opened.Path);
                }
                failure = new ReadFailure(kind, index, tailLength);
                break;
            }

            var line = new Line(index, reader.Buffer, start, length);
            var flow = visit(in line, opened.Path);
            if (flow.IsBreak)
            {
                broke = true;
                found = flow.Value;
                break;
            }
            index++;
        }

        var ok = Finish(policy, failure, out var interruption);
        if (!ok)
        {
            return new ReadResult<B>(ReadStatus.Err, default, interruption);
        }
        return broke
            ? new ReadResult<B>(ReadStatus.Broke, found, interruption)
            : new ReadResult<B>(ReadStatus.Completed, default, interruption);
    }
}

// Port of ccusage-core fast/line_reader.rs: LineReader (same buffer growth: compact, then double when full).
internal sealed class LineReader
{
    private readonly Stream _reader;
    private byte[] _buffer;
    private int _start;
    private int _scanned;
    private int _end;
    private bool _eof;

    public LineReader(Stream reader, byte[] buffer)
    {
        _reader = reader;
        _buffer = buffer.Length == 0 ? new byte[1] : buffer;
    }

    public byte[] Buffer => _buffer;

    /// <summary>Bytes received after the last line <see cref="NextLine"/> returned (valid after a read error).</summary>
    public int RestStart => _start;
    public int RestLength => _end - _start;

    /// <summary>Includes the trailing newline unless the final line is unterminated. Returns false at end of input.</summary>
    public bool NextLine(out int start, out int length)
    {
        int lineEnd;
        while (true)
        {
            var newline = _buffer.AsSpan(_scanned, _end - _scanned).IndexOf((byte)'\n');
            if (newline >= 0)
            {
                lineEnd = _scanned + newline + 1;
                break;
            }
            _scanned = _end;
            if (_eof)
            {
                if (_start == _end)
                {
                    start = 0;
                    length = 0;
                    return false;
                }
                lineEnd = _end;
                break;
            }
            Fill();
        }
        start = _start;
        length = lineEnd - _start;
        _start = lineEnd;
        _scanned = lineEnd;
        return true;
    }

    private void Fill()
    {
        if (_start > 0)
        {
            Array.Copy(_buffer, _start, _buffer, 0, _end - _start);
            _end -= _start;
            _scanned -= _start;
            _start = 0;
        }
        if (_end == _buffer.Length)
        {
            Array.Resize(ref _buffer, _buffer.Length * 2);
        }
        var read = _reader.Read(_buffer, _end, _buffer.Length - _end);
        if (read == 0)
        {
            _eof = true;
            return;
        }
        _end += read;
    }
}

/// <summary>
/// Concatenated-frame zstd decoder (Rust: ccusage-zstd ZstdLines semantics). Input that ends inside a frame, and an
/// empty file, surface as <see cref="IoErrorKind.UnexpectedEof"/>; corrupt data surfaces as <see cref="IoErrorKind.Other"/>.
/// </summary>
internal sealed class ZstdFrameStream : Stream
{
    private readonly FileStream _file;
    private readonly DecompressionStream _decoder;
    private JsonlIoException? _error;

    public ZstdFrameStream(FileStream file)
    {
        _file = file;
        _decoder = new DecompressionStream(file, leaveOpen: true);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_error is not null)
        {
            // Rust ZstdLines: every later call returns the same error.
            throw new JsonlIoException(_error.Kind, _error.Message);
        }
        try
        {
            var read = _decoder.Read(buffer, offset, count);
            if (read == 0 && count > 0 && _file.Position == 0)
            {
                // Rust direct.rs: empty input is "torn", not clean EOF.
                throw new JsonlIoException(IoErrorKind.UnexpectedEof, "zstd input has no complete frame");
            }
            return read;
        }
        catch (JsonlIoException error)
        {
            _error = error;
            throw;
        }
        catch (Exception error) when (error is EndOfStreamException)
        {
            _error = new JsonlIoException(IoErrorKind.UnexpectedEof, error.Message, error);
            throw _error;
        }
        catch (Exception error) when (error is ZstdException or InvalidDataException or IOException)
        {
            _error = new JsonlIoException(JsonlIoException.KindOf(error), error.Message, error);
            throw _error;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _decoder.Dispose();
            _file.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
