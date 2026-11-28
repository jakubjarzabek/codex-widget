using CodexUsage.Paths;

namespace CodexUsage.Tests.Paths;

// Ports of paths.rs tests (since/eligibility tests and unix-only tests excluded).
public class PathsTests
{
    private static List<string> CodexUsagePathsFromHomes(params string[] homes) =>
        CodexHomes.CodexUsageSourcesFromHomes(homes).Select(source => TempDir.Full(source.Dir)).ToList();

    private static List<(string Dir, string Scope, string[] Files)> Collect(TempDir fixture, params string[] homes)
    {
        var sources = CodexHomes.CodexUsageSourcesFromHomes(homes);
        return CodexHomes.CollectDedupedCodexUsageFiles(sources)
            .Select(g => (TempDir.Full(g.Source.Dir), TempDir.Full(g.Source.DedupeScope), g.Files.Select(f => TempDir.Full(f.Path)).ToArray()))
            .ToList();
    }

    [Fact]
    public void IncludesArchivedSessionsNextToSessions()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("codex/sessions");
        fixture.CreateDirAll("codex/archived_sessions");

        var paths = CodexUsagePathsFromHomes(fixture.PathOf("codex"));

        Assert.Equal(new[] { fixture.PathOf("codex/sessions"), fixture.PathOf("codex/archived_sessions") }, paths);
    }

    [Fact]
    public void UsesSessionsWithoutMissingArchivedSessionsPath()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("codex/sessions");

        Assert.Equal(new[] { fixture.PathOf("codex/sessions") }, CodexUsagePathsFromHomes(fixture.PathOf("codex")));
    }

    [Fact]
    public void UsesArchivedSessionsWithoutDirectPathFallback()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("codex/archived_sessions");

        Assert.Equal(new[] { fixture.PathOf("codex/archived_sessions") }, CodexUsagePathsFromHomes(fixture.PathOf("codex")));
    }

    [Fact]
    public void FallsBackToDirectPathWhenNoSessionDirectoriesExist()
    {
        using var fixture = new TempDir();
        var home = fixture.CreateDirAll("codex");

        Assert.Equal(new[] { home }, CodexUsagePathsFromHomes(home));
    }

    [Fact]
    public void DeduplicatesUsagePathsAcrossRepeatedHomes()
    {
        using var fixture = new TempDir();
        var home = fixture.CreateDirAll("codex");
        fixture.CreateDirAll("codex/sessions");

        Assert.Equal(new[] { fixture.PathOf("codex/sessions") }, CodexUsagePathsFromHomes(home, home));
    }

    [Fact]
    public void KeepsActiveSessionFileWhenArchivedFileHasSameRelativePath()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("codex/sessions");
        fixture.CreateDirAll("codex/archived_sessions");
        fixture.WriteFile("codex/sessions/session.jsonl", "");
        fixture.WriteFile("codex/archived_sessions/session.jsonl", "");
        fixture.WriteFile("codex/archived_sessions/archive-only.jsonl", "");

        var groups = Collect(fixture, fixture.PathOf("codex"));

        Assert.Equal(2, groups.Count);
        Assert.Equal(fixture.PathOf("codex/sessions"), groups[0].Dir);
        Assert.Equal(fixture.PathOf("codex"), groups[0].Scope);
        Assert.Equal(new[] { fixture.PathOf("codex/sessions/session.jsonl") }, groups[0].Files);
        Assert.Equal(fixture.PathOf("codex/archived_sessions"), groups[1].Dir);
        Assert.Equal(new[] { fixture.PathOf("codex/archived_sessions/archive-only.jsonl") }, groups[1].Files);
    }

    [Fact]
    public void DeduplicatesRolloutsAcrossEncodingsAndSessionDirectories()
    {
        using var fixture = new TempDir();
        fixture.WriteFile("codex/sessions/both.jsonl", "");
        fixture.WriteFile("codex/sessions/both.jsonl.zst", "");
        fixture.WriteFile("codex/sessions/compressed.jsonl.zst", "");
        fixture.WriteFile("codex/sessions/other.zst", "");
        fixture.WriteFile("codex/archived_sessions/compressed.jsonl", "");
        fixture.WriteFile("codex/archived_sessions/both.jsonl.zst", "");
        fixture.WriteFile("codex/archived_sessions/archived.jsonl.zst", "");

        var groups = Collect(fixture, fixture.PathOf("codex"));

        Assert.Equal(2, groups.Count);
        Assert.Equal(
            new[] { fixture.PathOf("codex/sessions/both.jsonl"), fixture.PathOf("codex/sessions/compressed.jsonl.zst") },
            groups[0].Files);
        Assert.Equal(new[] { fixture.PathOf("codex/archived_sessions/archived.jsonl.zst") }, groups[1].Files);
    }

    [Fact]
    public void KeepsSameRelativeSessionFileAcrossDifferentHomes()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("work/sessions");
        fixture.CreateDirAll("personal/sessions");
        fixture.WriteFile("work/sessions/session.jsonl", "");
        fixture.WriteFile("personal/sessions/session.jsonl", "");

        var groups = Collect(fixture, fixture.PathOf("work"), fixture.PathOf("personal"));

        Assert.Equal(2, groups.Count);
        Assert.Equal(new[] { fixture.PathOf("work/sessions/session.jsonl") }, groups[0].Files);
        Assert.Equal(fixture.PathOf("work"), groups[0].Scope);
        Assert.Equal(new[] { fixture.PathOf("personal/sessions/session.jsonl") }, groups[1].Files);
        Assert.Equal(fixture.PathOf("personal"), groups[1].Scope);
    }

    [Fact]
    public void FileIndexIsAGlobalSequenceInDiscoveryOrder()
    {
        using var fixture = new TempDir();
        fixture.WriteFile("codex/sessions/b.jsonl", "");
        fixture.WriteFile("codex/sessions/a/x.jsonl", "");
        fixture.WriteFile("codex/archived_sessions/c.jsonl", "");
        fixture.WriteFile("codex/archived_sessions/b.jsonl", "");
        var sources = CodexHomes.CodexUsageSourcesFromHomes(new[] { fixture.PathOf("codex") });

        var groups = CodexHomes.CollectDedupedCodexUsageFiles(sources);

        var flat = groups.SelectMany(g => g.Files).ToList();
        Assert.Equal(new[] { 0, 1, 2 }, flat.Select(f => f.Index));
        Assert.Equal(
            new[] { "codex/sessions/a/x.jsonl", "codex/sessions/b.jsonl", "codex/archived_sessions/c.jsonl" }.Select(fixture.PathOf),
            flat.Select(f => TempDir.Full(f.Path)));
        Assert.Equal(new[] { 0, 0, 1 }, flat.Select(f => f.Group));
        Assert.All(flat, f => Assert.Equal(sources[f.Group].Dir, f.SessionsDir));
    }

    [Fact]
    public void ConfiguredTierIsReadFromEachHomesConfigToml()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("codex/sessions");
        fixture.WriteFile("codex/config.toml", "service_tier = \"fast\"\n");

        var sources = CodexHomes.CodexUsageSourcesFromHomes(new[] { fixture.PathOf("codex") });

        Assert.Equal(CodexUsage.Model.CodexServiceTier.Fast, sources.Single().ConfiguredTier);
    }
}
