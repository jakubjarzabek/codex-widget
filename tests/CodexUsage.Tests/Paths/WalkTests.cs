using CodexUsage.Paths;

namespace CodexUsage.Tests.Paths;

// Ports of walk/tests.rs (symlink tests are unix-only in Rust).
public class WalkTests
{
    [Fact]
    public void DiscoveryIsSortedAndStopsAtTheFirstMatch()
    {
        using var fixture = new TempDir();
        fixture.WriteFile("z.jsonl", "");
        var first = fixture.WriteFile("a/first.jsonl", "");
        fixture.WriteFile("a/second.jsonl", "");
        var visited = new List<string>();

        Assert.True(Walk.AnyFileMatching(fixture.Root, path => RustPath.Extension(path) == "jsonl"));
        var broke = Walk.VisitFilesMatching(fixture.Root, _ => true, path =>
        {
            visited.Add(path);
            return false;
        });

        Assert.True(broke);
        Assert.Equal(new[] { first }, visited.Select(TempDir.Full));
    }

    [Fact]
    public void DirectoryEntriesAndRecursiveCollectionHavePathOrder()
    {
        using var fixture = new TempDir();
        foreach (var name in new[] { "z.jsonl", "b/z.jsonl", "b/a.jsonl", "a.jsonl" })
        {
            fixture.WriteFile(name, "");
        }
        var files = new List<string>();

        Walk.CollectFilesWithExtension(fixture.Root, "jsonl", files);

        Assert.Equal(new[] { "a.jsonl", "b/a.jsonl", "b/z.jsonl", "z.jsonl" }.Select(fixture.PathOf), files.Select(TempDir.Full));
    }

    [Fact]
    public void CollectsNestedFilesAcceptedByThePredicate()
    {
        using var fixture = new TempDir();
        var kept = fixture.WriteFile("a/b/kept.jsonl", "");
        fixture.WriteFile("a/skipped.txt", "");
        var files = new List<string>();

        Walk.CollectFilesMatching(fixture.Root, path => RustPath.Extension(path) == "jsonl", files);

        Assert.Equal(new[] { kept }, files.Select(TempDir.Full));
    }

    [Fact]
    public void DiscoveryReportsFailedRootsWithoutLosingHealthyRoots()
    {
        using var fixture = new TempDir();
        var failed = fixture.WriteFile("not-a-directory", "");
        var healthy = fixture.WriteFile("healthy/nested/session.jsonl", "");
        var files = new List<string>();
        foreach (var root in new[] { fixture.PathOf("missing"), failed, fixture.PathOf("healthy") })
        {
            Walk.CollectFilesWithExtension(root, "jsonl", files);
        }

        Assert.Equal(new[] { healthy }, files.Select(TempDir.Full));
    }

    [Fact]
    public void OrderingIsOrdinalNotCultureSensitive()
    {
        using var fixture = new TempDir();
        foreach (var name in new[] { "b1.jsonl", "B2.jsonl", "a.jsonl", "_.jsonl" })
        {
            fixture.WriteFile(name, "");
        }
        var files = new List<string>();

        Walk.CollectFilesWithExtension(fixture.Root, "jsonl", files);

        Assert.Equal(new[] { "B2.jsonl", "_.jsonl", "a.jsonl", "b1.jsonl" }, files.Select(p => Path.GetFileName(p)));
    }
}
