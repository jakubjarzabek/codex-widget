using CodexUsage.Paths;

namespace CodexUsage.Tests.Paths;

// Ports of roots.rs tests (List roots only) and paths.rs env tests.
public class RootsTests
{
    private static Func<string, string?> Env(params (string, string?)[] vars)
    {
        var map = vars.ToDictionary(v => v.Item1, v => v.Item2);
        return name => map.TryGetValue(name, out var value) ? value : null;
    }

    [Fact]
    public void ConfiguredCodexRootsShareListNormalization()
    {
        using var fixture = new TempDir();
        var first = fixture.CreateDirAll("first");
        var second = fixture.CreateDirAll("second");
        var env = Env(("HOME", fixture.Root), ("CODEX_HOME", " ~/first, ~/second, ~/first/., , "));

        var homes = CodexHomes.CodexHomePathsIn(env);

        Assert.Equal(new[] { first, second }, homes.Select(TempDir.Full));
    }

    [Fact]
    public void ListRootsTrimExpandAndDeduplicateWithoutReordering()
    {
        using var fixture = new TempDir();
        var first = fixture.CreateDirAll("first");
        var second = fixture.CreateDirAll("second");
        var env = Env(("HOME", fixture.Root), ("CODEX_HOME", " ~/first, ~/second, ~/first/., , ~/missing "));

        Assert.Equal(new[] { first, second }, CodexHomes.CodexHomePathsIn(env).Select(TempDir.Full));
    }

    [Fact]
    public void BlankCodexListUsesTheDefaultHome()
    {
        using var fixture = new TempDir();
        var root = fixture.CreateDirAll(".codex");
        var env = Env(("HOME", fixture.Root), ("CODEX_HOME", " , , "));

        Assert.Equal(new[] { root }, CodexHomes.CodexHomePathsIn(env).Select(TempDir.Full));
    }

    [Fact]
    public void BlankListsUseDefaultsButMissingConfiguredRootsDoNot()
    {
        using var fixture = new TempDir();
        var fallback = fixture.CreateDirAll(".codex");
        foreach (var value in new[] { "", " ", " , , " })
        {
            var env = Env(("HOME", fixture.Root), ("CODEX_HOME", value));
            Assert.Equal(new[] { fallback }, CodexHomes.CodexHomePathsIn(env).Select(TempDir.Full));
        }
        var missing = Env(("HOME", fixture.Root), ("CODEX_HOME", fixture.PathOf("missing")));
        Assert.Empty(CodexHomes.CodexHomePathsIn(missing));
    }

    [Fact]
    public void InvalidRootsAreDroppedWithoutDroppingHealthyRoots()
    {
        using var fixture = new TempDir();
        var healthy = fixture.CreateDirAll("healthy");
        var missing = fixture.PathOf("missing");
        var file = fixture.WriteFile("file", "");

        Assert.Equal(new[] { healthy }, CodexHomes.Directories(new[] { missing, file, healthy }));
    }

    [Fact]
    public void TildeWithoutAHomeDoesNotUseALiteralDirectoryOrDefaults()
    {
        using var fixture = new TempDir();
        fixture.CreateDirAll("fallback");
        var env = Env(("HOME", null), ("USERPROFILE", null), ("HOMEDRIVE", null), ("HOMEPATH", null), ("CODEX_HOME", "~/store"));

        Assert.Empty(CodexHomes.CodexHomePathsIn(env));
    }

    [Fact]
    public void NormalizeHomesTreatsExplicitEntriesLikeCodexHomeEntries()
    {
        using var fixture = new TempDir();
        var first = fixture.CreateDirAll("first");
        var env = Env(("HOME", fixture.Root));

        var homes = CodexHomes.NormalizeHomesIn(new[] { " " + first + " ", "", first, fixture.PathOf("missing") }, env);

        Assert.Equal(new[] { first }, homes.Select(TempDir.Full));
    }

    [Fact]
    public void NormalizeHomesWithNothingLeftUsesDefault()
    {
        using var fixture = new TempDir();
        var root = fixture.CreateDirAll(".codex");
        var env = Env(("HOME", fixture.Root));

        Assert.Equal(new[] { root }, CodexHomes.NormalizeHomesIn(new[] { " ", "" }, env).Select(TempDir.Full));
    }

    [Fact]
    public void HomeDirFallsBackToUserProfileThenDriveAndPath()
    {
        Assert.Equal("/home/user", CodexHomes.HomeDirIn(Env(("HOME", "/home/user"), ("USERPROFILE", "C:\\Users\\runner"))));
        Assert.Equal("C:\\Users\\runner", CodexHomes.HomeDirIn(Env(("USERPROFILE", "C:\\Users\\runner"))));
        Assert.Equal("C:\\Users\\runner", CodexHomes.HomeDirIn(Env(("HOMEDRIVE", "C:"), ("HOMEPATH", "\\Users\\runner"))));
        Assert.Null(CodexHomes.HomeDirIn(Env()));
    }
}
