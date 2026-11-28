using System.Text;
using CodexUsage.Paths;
using ZstdSharp;

namespace CodexUsage.Tests.Paths;

// Ports of reader.rs tests plus jsonl read behaviour used by the codex adapter.
public class ReaderTests
{
    private static byte[] Zstd(string text) => new Compressor().Wrap(Encoding.UTF8.GetBytes(text)).ToArray();

    private static List<(int Index, string Text, bool Unterminated, string Opened)> ReadAll(
        string path, ReadPolicy policy, out ReadResult<int> result)
    {
        var lines = new List<(int, string, bool, string)>();
        result = Jsonl.Read<int>(path, policy, (in Line line, string opened) =>
        {
            lines.Add((line.Index, Encoding.UTF8.GetString(line.Bytes), line.Unterminated, opened));
            return LineFlow<int>.Continue();
        });
        return lines;
    }

    [Fact]
    public void RecognizesPlainAndCompressedRolloutsOnly()
    {
        Assert.True(RolloutReader.IsRolloutFile("a/session.jsonl"));
        Assert.True(RolloutReader.IsRolloutFile("a/session.jsonl.zst"));
        Assert.False(RolloutReader.IsRolloutFile("a/session.zst"));
        Assert.False(RolloutReader.IsRolloutFile("a/session.json.zst"));
        Assert.False(RolloutReader.IsRolloutFile("a/session.json"));
    }

    [Fact]
    public void MapsCompressedRolloutsToTheirPlainPath()
    {
        Assert.Equal("a/session.jsonl", RolloutReader.UncompressedRolloutPath("a/session.jsonl.zst"));
        Assert.Equal("a/session.jsonl", RolloutReader.UncompressedRolloutPath("a/session.jsonl"));
    }

    [Fact]
    public void ReadsPlainLinesWithTerminatorsAndNumbering()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("a.jsonl", "one\ntwo\r\n\nlast");

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 3, true), out var result);

        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Equal(
            new[] { (0, "one", false), (1, "two\r", false), (2, "", false), (3, "last", true) },
            lines.Select(l => (l.Index, l.Text, l.Unterminated)));
    }

    [Fact]
    public void RawIncludesTheTrailingNewlineAndNumbersAreOneBased()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("a.jsonl", "x\ny");
        var raws = new List<(string, int)>();

        Jsonl.Read<int>(path, ReadPolicy.Plain, (in Line line, string _) =>
        {
            raws.Add((Encoding.UTF8.GetString(line.Raw), line.Number));
            return LineFlow<int>.Continue();
        });

        Assert.Equal(new[] { ("x\n", 1), ("y", 2) }, raws);
    }

    [Fact]
    public void LongLinesGrowTheBuffer()
    {
        using var fixture = new TempDir();
        var big = new string('x', 300_000);
        var path = fixture.WriteFile("big.jsonl", big + "\nsmall\n");

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 7, true), out _);

        Assert.Equal(new[] { big, "small" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void VisitorBreakReturnsItsValue()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("a.jsonl", "one\ntwo\n");

        var result = Jsonl.Read<string>(path, ReadPolicy.Plain, (in Line line, string _) =>
            LineFlow<string>.Break(Encoding.UTF8.GetString(line.Bytes)));

        Assert.Equal(ReadStatus.Broke, result.Status);
        Assert.Equal("one", result.Value);
    }

    [Fact]
    public void MissingFileIsAnErr()
    {
        using var fixture = new TempDir();
        var path = fixture.PathOf("missing.jsonl");

        var result = Jsonl.Read<int>(path, RolloutReader.RolloutPolicy(path, 1024, true), (in Line _, string _) => LineFlow<int>.Continue());

        Assert.Equal(ReadStatus.Err, result.Status);
    }

    [Fact]
    public void ReadingFallsBackToTheOtherEncodingWhenTheFileVanished()
    {
        using var fixture = new TempDir();
        fixture.WriteFile("s.jsonl.zst", Zstd("a\nb\n"));
        var requested = fixture.PathOf("s.jsonl");

        var lines = ReadAll(requested, RolloutReader.RolloutPolicy(requested, 1024, true), out var result);

        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Equal(new[] { "a", "b" }, lines.Select(l => l.Text));
        Assert.All(lines, l => Assert.Equal(fixture.PathOf("s.jsonl.zst"), l.Opened));
    }

    [Fact]
    public void ReadingFallsBackFromCompressedToPlain()
    {
        using var fixture = new TempDir();
        fixture.WriteFile("s.jsonl", "a\n");
        var requested = fixture.PathOf("s.jsonl.zst");

        var lines = ReadAll(requested, RolloutReader.RolloutPolicy(requested, 1024, true), out _);

        Assert.Equal(new[] { "a" }, lines.Select(l => l.Text));
        Assert.Equal(fixture.PathOf("s.jsonl"), lines[0].Opened);
    }

    [Fact]
    public void ReadsACompressedRolloutLineByLine()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("s.jsonl.zst", Zstd("{\"a\":1}\n{\"b\":2}\nunterminated"));

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 8, true), out var result);

        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Null(result.Interruption);
        Assert.Equal(
            new[] { (0, "{\"a\":1}", false), (1, "{\"b\":2}", false), (2, "unterminated", true) },
            lines.Select(l => (l.Index, l.Text, l.Unterminated)));
    }

    [Fact]
    public void ReadsConcatenatedZstdFrames()
    {
        using var fixture = new TempDir();
        var bytes = Zstd("one\ntw").Concat(Zstd("o\nthree\n")).ToArray();
        var path = fixture.WriteFile("s.jsonl.zst", bytes);

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 4, true), out var result);

        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Equal(new[] { "one", "two", "three" }, lines.Select(l => l.Text));
    }

    [Fact]
    public void AnEmptyCompressedFileIsAnErrBecauseItEndsInsideItsFirstFrame()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("s.jsonl.zst", "");

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 1024, true), out var result);

        Assert.Empty(lines);
        Assert.Equal(ReadStatus.Err, result.Status);
        Assert.Equal(Interruption.RejectRecords, result.Interruption);
    }

    [Fact]
    public void AnEmptyPlainFileCompletesWithoutLines()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("s.jsonl", "");

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 1024, true), out var result);

        Assert.Empty(lines);
        Assert.Equal(ReadStatus.Completed, result.Status);
    }

    [Fact]
    public void ATornZstdFrameKeepsEarlierRecordsWhenKeepingRecords()
    {
        using var fixture = new TempDir();
        var first = Zstd("{\"tokens\":1}\n");
        var torn = Zstd("{\"tokens\":2}\n");
        var path = fixture.WriteFile("s.jsonl.zst", first.Concat(torn.Take(torn.Length / 2)).ToArray());

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 1024, true), out var result);

        Assert.Equal(new[] { "{\"tokens\":1}" }, lines.Select(l => l.Text));
        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Equal(Interruption.KeepUnit, result.Interruption);
    }

    [Fact]
    public void ATornFirstFrameIsRejected()
    {
        using var fixture = new TempDir();
        var torn = Zstd("{\"tokens\":2}\n");
        var path = fixture.WriteFile("s.jsonl.zst", torn.Take(torn.Length / 2).ToArray());

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 1024, true), out var result);

        Assert.Empty(lines);
        Assert.Equal(ReadStatus.Err, result.Status);
        Assert.Equal(Interruption.RejectRecords, result.Interruption);
    }

    [Fact]
    public void ATornFrameWithTheProbePolicyRejectsEvenAfterLines()
    {
        using var fixture = new TempDir();
        var first = Zstd("a\n");
        var torn = Zstd("b\n");
        var path = fixture.WriteFile("s.jsonl.zst", first.Concat(torn.Take(torn.Length / 2)).ToArray());

        var lines = ReadAll(path, RolloutReader.RolloutPolicy(path, 1024, false), out var result);

        // Rust does not retract visited lines: the visitor already saw "a".
        Assert.Equal(new[] { "a" }, lines.Select(l => l.Text));
        Assert.Equal(ReadStatus.Err, result.Status);
    }

    [Fact]
    public void KeepInterruptionDistinguishesEofFromOtherErrors()
    {
        Assert.Equal(Interruption.RejectRecords, RolloutReader.KeepInterruption(new ReadFailure(IoErrorKind.UnexpectedEof, 0, 0)));
        Assert.Equal(Interruption.RejectRecords, RolloutReader.KeepInterruption(new ReadFailure(IoErrorKind.Other, 0, 0)));
        Assert.Equal(Interruption.KeepUnit, RolloutReader.KeepInterruption(new ReadFailure(IoErrorKind.UnexpectedEof, 2, 0)));
        Assert.Equal(Interruption.KeepRecords, RolloutReader.KeepInterruption(new ReadFailure(IoErrorKind.Other, 2, 0)));
        Assert.Equal(Interruption.RejectRecords, RolloutReader.RejectInterruption(new ReadFailure(IoErrorKind.Other, 2, 0)));
    }

    // Port of jsonl.rs test an_interruption_can_keep_the_buffered_unterminated_line
    [Fact]
    public void AnInterruptionCanKeepTheBufferedUnterminatedLine()
    {
        using var fixture = new TempDir();
        var compressed = Zstd("complete\npartial").Concat(Encoding.UTF8.GetBytes("invalid next frame")).ToArray();
        var path = fixture.WriteFile("interrupted.jsonl.zst", compressed);
        var policy = ReadPolicy.Plain with
        {
            Compressed = true,
            KeepInterruptedTail = _ => true,
            Interrupted = _ => Interruption.KeepRecords,
        };

        var lines = ReadAll(path, policy, out var result);

        Assert.Equal(ReadStatus.Completed, result.Status);
        Assert.Equal(
            new[] { (0, "complete", false), (1, "partial", true) },
            lines.Select(l => (l.Index, l.Text, l.Unterminated)));
    }

    [Fact]
    public void FileMtimeIsUtcMillisecondsOrNull()
    {
        using var fixture = new TempDir();
        var path = fixture.WriteFile("a.jsonl", "");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 31, 0, 0, 0, 123, DateTimeKind.Utc));

        Assert.Equal(DateTimeOffset.Parse("2026-01-31T00:00:00.123Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds(), FileTimes.FileMtime(path));
        Assert.Null(FileTimes.FileMtime(fixture.PathOf("missing.jsonl")));
    }
}
