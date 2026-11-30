using System.Globalization;
using System.Text;
using CodexUsage.Aggregate;
using CodexUsage.Cache;
using CodexUsage.Config;
using CodexUsage.Paths;
using CodexUsage.Pricing;
using CodexUsage.Report;
using CodexUsage.Speed;
using CodexUsage.Tests.Golden;
using CodexUsage.Tests.Paths;
using CodexUsage.Tests.TestSupport;
using ZstdSharp;

namespace CodexUsage.Tests.Cache;

// Tests for the per-file parse cache (not a port of ccusage).
public class RolloutCacheTests
{
    private const string ParentId = "01a0bb8c-c7c0-7630-9d82-860b875930f0";
    private const string ChildId = "01a0cc9d-d8d1-8741-ae93-971c986041a1";

    private sealed record Loaded(string Json, ulong Tokens, string Dates);

    private static Loaded Load(IReadOnlyList<CodexUsageSource> sources, RolloutCache? cache)
    {
        var pricing = PricingMap.LoadEmbedded();
        var settled = Aggregator.LoadSettled(sources, pricing, cache);
        var groups = Aggregator.Fold(settled, ReportWindow.Unbounded(TimeZoneInfo.Utc), ReportKind.Daily);
        var json = JsonOutput.ToPrettyOutput(
            CodexJson.ReportFromGroups(groups, ReportKind.Daily, pricing, CodexSpeedPolicy.Auto));
        return new Loaded(json, groups.Values.Aggregate(0UL, (sum, g) => sum + g.TotalTokens), string.Join(",", groups.Keys));
    }

    private static IReadOnlyList<CodexUsageSource> Sources(string dir) => [CodexFixtures.DirectorySource(dir)];

    // Loads through the cache and checks the result against a fresh uncached load (which does not touch the cache).
    private static Loaded LoadAndCompare(IReadOnlyList<CodexUsageSource> sources, RolloutCache cache)
    {
        var cached = Load(sources, cache);
        Assert.Equal(Load(sources, null), cached);
        return cached;
    }

    private static string Usage(string timestamp, int input = 100) =>
        "{\"timestamp\":\"" + timestamp + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"model\":\"gpt-5\",\"last_token_usage\":{\"input_tokens\":"
        + input.ToString(CultureInfo.InvariantCulture) + ",\"output_tokens\":50,\"total_tokens\":" + (input + 50).ToString(CultureInfo.InvariantCulture) + "}}}}";

    private static string Lines(params string[] lines) => string.Join("\n", lines) + "\n";

    private static void Append(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        stream.Write(Encoding.UTF8.GetBytes(text));
    }

    private static byte[] Compress(string text) => new Compressor(3).Wrap(Encoding.UTF8.GetBytes(text)).ToArray();

    private static TempDir ThreeFiles() => CodexFixtures.FsFixture(
        ("a.jsonl", Lines(Usage("2026-03-01T10:00:00Z", 100))),
        ("b.jsonl", Lines(Usage("2026-03-01T11:00:00Z", 200))),
        ("c.jsonl", Lines(Usage("2026-03-02T10:00:00Z", 300))));

    [Fact]
    public void GoldenTreeLoadedTwiceReadsOnlyTheUnreadableFileAgain()
    {
        using var dir = new TempDir();
        var sources = CodexHomes.CodexUsageSourcesFromHomes(GoldenSeed.Seed(dir.Root));
        var cache = new RolloutCache();
        var first = Load(sources, cache);
        int firstReads = cache.Reads;
        Assert.True(firstReads > 1);
        var second = LoadAndCompare(sources, cache);
        Assert.Equal(first, second);
        // The tree has exactly one rollout whose read is incomplete: rollout-2025-12-31T00-00-00-corrupt.jsonl.zst
        // ("not a zstd frame" is an Err). It is returned as parsed but never cached, so the second load reads it again
        // (1 read, in the first pass; it is neither a fork nor a parent). Every other file is served from the cache.
        Assert.Equal(1, cache.Reads - firstReads);
    }

    [Fact]
    public void AnUnchangedFileHeldOpenWithoutSharingIsNotOpenedAgain()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = Load(sources, cache);
        Assert.Equal(3, cache.Reads);
        using (new FileStream(dir.PathOf("b.jsonl"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var second = Load(sources, cache);
            Assert.Equal(first, second);
        }
        Assert.Equal(3, cache.Reads);
    }

    [Fact]
    public void AppendingToOneFileReadsOnlyThatFile()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        Assert.Equal(3, cache.Reads);
        Append(dir.PathOf("b.jsonl"), Lines(Usage("2026-03-01T12:00:00Z", 400)));
        var second = LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(first.Tokens + 450UL, second.Tokens);
    }

    [Fact]
    public void AppendsThroughAStillOpenWriterHandleAreSeen()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        Assert.Equal(3, cache.Reads);
        using var writer = new FileStream(
            dir.PathOf("b.jsonl"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1);
        writer.Write(Encoding.UTF8.GetBytes(Lines(Usage("2026-03-01T12:00:00Z", 400))));
        writer.Flush(flushToDisk: false);
        var second = LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(first.Tokens + 450UL, second.Tokens);
        writer.Write(Encoding.UTF8.GetBytes(Lines(Usage("2026-03-01T13:00:00Z", 500))));
        writer.Flush(flushToDisk: false);
        var third = LoadAndCompare(sources, cache);
        Assert.Equal(5, cache.Reads);
        Assert.Equal(second.Tokens + 550UL, third.Tokens);
    }

    [Fact]
    public void ANewFileIsReadAndADeletedFileDisappears()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        Assert.Equal(3, cache.Reads);
        Assert.Equal(3, cache.Count);
        dir.WriteFile("d.jsonl", Lines(Usage("2026-03-03T10:00:00Z", 1000)));
        var added = LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(4, cache.Count);
        Assert.Equal(first.Tokens + 1050UL, added.Tokens);
        File.Delete(dir.PathOf("a.jsonl"));
        var removed = LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(3, cache.Count);
        Assert.Equal(added.Tokens - 150UL, removed.Tokens);
    }

    [Fact]
    public void AJsonlReplacedByTheSameContentCompressedStaysEqualToAFreshLoad()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        File.Delete(dir.PathOf("a.jsonl"));
        dir.WriteFile("a.jsonl.zst", Compress(Lines(Usage("2026-03-01T10:00:00Z", 100))));
        var second = LoadAndCompare(sources, cache);
        Assert.Equal(first.Tokens, second.Tokens);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(3, cache.Count);
    }

    private static TempDir ForkTree() => CodexFixtures.FsFixture(
        ("parent.jsonl", Lines(
            "{\"timestamp\":\"2026-09-19T12:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + ParentId + "\"}}",
            Usage("2026-09-19T12:00:01Z"))),
        ("child.jsonl", Lines(
            "{\"timestamp\":\"2026-09-19T12:01:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + ChildId + "\",\"forked_from_id\":\"" + ParentId + "\"}}",
            Usage("2026-09-19T12:00:01Z"),
            Usage("2026-09-19T12:02:00Z"))));

    // First load: Head of parent + Head of child (the fork stops at its first line) = 2 reads,
    // then ReadParent(parent) + ReadFork(child) = 2 reads.
    private static (TempDir Dir, IReadOnlyList<CodexUsageSource> Sources, RolloutCache Cache, Loaded First) PrimedForks()
    {
        var dir = ForkTree();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        Assert.Equal(2, cache.Count);
        LoadAndCompare(sources, cache);
        Assert.Equal(4, cache.Reads);
        return (dir, sources, cache, first);
    }

    [Fact]
    public void ANewParentEventAfterTheForkRereadsOnlyTheParent()
    {
        var (dir, sources, cache, first) = PrimedForks();
        using (dir)
        {
            Append(dir.PathOf("parent.jsonl"), Lines(Usage("2026-09-19T12:03:00Z", 700)));
            var second = LoadAndCompare(sources, cache);
            // parent: Head + Parent slots; the inherited prefix of the child is unchanged, so it is not re-read.
            Assert.Equal(6, cache.Reads);
            Assert.Equal(first.Tokens + 750UL, second.Tokens);
        }
    }

    [Fact]
    public void AChangedInheritedPrefixRereadsTheChild()
    {
        var (dir, sources, cache, _) = PrimedForks();
        using (dir)
        {
            File.WriteAllText(dir.PathOf("parent.jsonl"), Lines(
                "{\"timestamp\":\"2026-09-19T12:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + ParentId + "\"}}",
                Usage("2026-09-19T12:00:01Z", 200)));
            LoadAndCompare(sources, cache);
            // parent: Head + Parent, child: Fork.
            Assert.Equal(7, cache.Reads);
        }
    }

    [Fact]
    public void ADeletedParentRereadsTheChild()
    {
        var (dir, sources, cache, _) = PrimedForks();
        using (dir)
        {
            File.Delete(dir.PathOf("parent.jsonl"));
            LoadAndCompare(sources, cache);
            // Only the Fork slot of the child: its replay now names a missing parent.
            Assert.Equal(5, cache.Reads);
            Assert.Equal(1, cache.Count);
        }
    }

    [Fact]
    public void AFileLockedDuringTheFirstLoadIsNotCached()
    {
        using var dir = ThreeFiles();
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        Loaded withoutLocked;
        using (new FileStream(dir.PathOf("b.jsonl"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            withoutLocked = Load(sources, cache);
            Assert.Equal(3, cache.Reads);
        }
        var all = LoadAndCompare(sources, cache);
        // Only the previously locked file is parsed again; its stamp did not change.
        Assert.Equal(4, cache.Reads);
        Assert.Equal(withoutLocked.Tokens + 250UL, all.Tokens);
    }

    [Fact]
    public void ATornCompressedRolloutIsReadOnEveryLoad()
    {
        using var dir = new TempDir();
        var usageLine = Encoding.UTF8.GetBytes(
            """{"timestamp":"2026-09-01T00:00:01Z","type":"event_msg","payload":{"type":"token_count","info":{"total_token_usage":{"input_tokens":100,"output_tokens":20}}}}""" + "\n");
        var content = new List<byte>(new Compressor(3).Wrap(usageLine).ToArray());
        var torn = new Compressor(3).Wrap(usageLine).ToArray();
        content.AddRange(torn.Take(torn.Length / 2));
        dir.WriteFile("session.jsonl.zst", content.ToArray());
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        var first = LoadAndCompare(sources, cache);
        Assert.Equal(120UL, first.Tokens);
        Assert.Equal(1, cache.Reads);
        LoadAndCompare(sources, cache);
        Assert.Equal(2, cache.Reads);
        LoadAndCompare(sources, cache);
        Assert.Equal(3, cache.Reads);
    }

    [Fact]
    public void ChangingOnlyTheModifiedTimeRereadsAHeadlessRollout()
    {
        using var dir = CodexFixtures.FsFixture(
            ("headless.jsonl", Lines("""{"model":"gpt-5","usage":{"input_tokens":100,"output_tokens":20}}""")));
        string path = dir.PathOf("headless.jsonl");
        var sources = Sources(dir.Root);
        var cache = new RolloutCache();
        CodexFixtures.SetFileModified(path, DateTimeOffset.Parse("2026-03-05T10:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        var first = LoadAndCompare(sources, cache);
        Assert.Equal("2026-03-05", first.Dates);
        Assert.Equal(1, cache.Reads);
        CodexFixtures.SetFileModified(path, DateTimeOffset.Parse("2026-03-09T10:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds());
        var second = LoadAndCompare(sources, cache);
        Assert.Equal("2026-03-09", second.Dates);
        Assert.Equal(2, cache.Reads);
    }

    [Fact]
    public void UsageServiceReadsEachFileOnceAndNotAgainOnTheNextLoad()
    {
        using var dir = new TempDir();
        foreach (var (day, model) in new[] { ("2026-01-15", "gpt-5"), ("2026-01-15", "Pro"), ("2026-01-05", "gpt-5"), ("2026-01-05", "Pro") })
        {
            string timestamp = $"{day}T10:00:00.000Z";
            dir.WriteFile(
                $"home/sessions/{day.Replace('-', '/')}/rollout-{day}T10-00-00-{model}.jsonl",
                $"{{\"timestamp\":\"{timestamp}\",\"type\":\"turn_context\",\"payload\":{{\"model\":\"{model}\"}}}}\n"
                + $"{{\"timestamp\":\"{timestamp}\",\"type\":\"event_msg\",\"payload\":{{\"type\":\"token_count\",\"info\":{{\"last_token_usage\":{{\"input_tokens\":100000,\"cached_input_tokens\":20000,\"output_tokens\":5000,\"reasoning_output_tokens\":0,\"total_tokens\":105000}}}}}}}}\n");
        }
        string config = dir.WriteFile(
            "ccusage.json",
            "{\"defaults\":{\"offline\":true,\"pricingOverrides\":{\"Pro\":{\"inputCostPerToken\":1e-7,\"outputCostPerToken\":2e-6}}},\"commands\":{\"monthly\":{\"mode\":\"display\"}}}");
        var service = new UsageService([dir.PathOf("home")], ConfigSource.Explicit(config));
        var now = DateTimeOffset.Parse("2026-01-15T12:00:00Z", CultureInfo.InvariantCulture);
        var first = service.Load(now, TimeZoneInfo.Utc, null, null);
        Assert.Equal(4, service.Rollouts.Reads);
        var second = service.Load(now, TimeZoneInfo.Utc, null, null);
        Assert.Equal(4, service.Rollouts.Reads);
        Assert.Equal(0.0, first.MonthToDate.CostUsd);
        Assert.True(first.Today.CostUsd > 0);
        AssertSame(first.Today, second.Today);
        AssertSame(first.MonthToDate, second.MonthToDate);
        Assert.Equal(first.UnpricedModels, second.UnpricedModels);
        Assert.Equal(first.ConfigPath, second.ConfigPath);
        Assert.Equal(first.ConfigError, second.ConfigError);
        Assert.Equal(first.EffectivePricing, second.EffectivePricing);
    }

    private static void AssertSame(UsageSection expected, UsageSection actual)
    {
        Assert.Equal(expected.From, actual.From);
        Assert.Equal(expected.To, actual.To);
        Assert.Equal(expected.TotalTokens, actual.TotalTokens);
        Assert.Equal(expected.CostUsd, actual.CostUsd);
        Assert.Equal(expected.Models, actual.Models);
    }
}
