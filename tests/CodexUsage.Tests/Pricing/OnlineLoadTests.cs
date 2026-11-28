using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// PricingMap.Load(Online): refresh_litellm, the models.dev once-per-process rule and the widget throttle,
// all with mocked fetchers (no network). These tests share static state, so they run sequentially.
[Collection("OnlinePricing")]
public class OnlineLoadTests
{
    private const string FetchedBody = "{\"gpt-fetched\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}";

    [Fact]
    public void AcceptsAFetchedLiteLlmBodyOnlyWhenItPricesAModel()
    {
        string modelsDev = "{\"openai\":{\"models\":{\"gpt-test\":{\"cost\":{\"input\":1.0,\"output\":2.0}}}}}";
        foreach ((string body, bool expected) in new[] { (FetchedBody, true), (modelsDev, false), ("{}", false) })
        {
            var pricing = new PricingMap();
            bool? accepted = null;
            pricing.RefreshLiteLlm(load => accepted = load(body));
            Assert.Equal(expected, accepted);
            Assert.Equal(expected, pricing.ResolveAt(null, [("gpt-fetched", MatchKind.Exact)], null).HasValue);
        }
    }

    [Fact]
    public void RefreshKeepsEmbeddedPricingWhenTheFetchFails()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        PricingRows before = pricing.Rows;
        Assert.False(pricing.RefreshLiteLlm(_ => throw new IOException("offline")));
        Assert.Same(before, pricing.Rows);
        Assert.False(pricing.RefreshLiteLlm(load => load("not json")));
        Assert.Same(before, pricing.Rows);
    }

    [Fact]
    public void AcceptsAFetchedModelsDevBodyOnlyWhenItPricesAModel()
    {
        string modelsDev = "{\"openai\":{\"models\":{\"gpt-test\":{\"cost\":{\"input\":1.0,\"output\":2.0}}}}}";
        string litellm = "{\"gpt-test\":{\"input_cost_per_token\":0.000001,\"output_cost_per_token\":0.000002}}";
        string free = "{\"openai\":{\"models\":{\"free\":{\"cost\":{\"input\":0.0,\"output\":0.0}}}}}";
        string assetPriced = "{\"openai\":{\"models\":{\"unpriced\":{\"modalities\":{\"input\":[],\"output\":[\"text\"]},\"cost\":{\"input\":1.0,\"output\":2.0}}}}}";
        foreach ((string body, bool expected) in new[] { (modelsDev, true), (litellm, false), ("{}", false), (free, false), (assetPriced, false) })
        {
            bool? accepted = null;
            PricingMap? pricing = ModelsDevPricing.Load(load => accepted = load(body));
            Assert.Equal(expected, accepted);
            Assert.Equal(expected, pricing != null);
        }
    }

    [Fact]
    public void TriesModelsDevPricingOncePerProcess()
    {
        var cell = new OnceCell<PricingMap>();
        int attempts = 0;
        Action<Func<string, bool>> fetch = _ =>
        {
            attempts++;
            throw new IOException("offline");
        };
        Assert.Null(ModelsDevPricing.LoadOnce(cell, fetch));
        Assert.Null(ModelsDevPricing.LoadOnce(cell, fetch));
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void KeepsTheModelsDevPricingItsOneAttemptLoaded()
    {
        var cell = new OnceCell<PricingMap>();
        int attempts = 0;
        Action<Func<string, bool>> fetch = load =>
        {
            attempts++;
            Assert.True(load("{\"openai\":{\"models\":{\"gpt-test\":{\"cost\":{\"input\":1.0,\"output\":2.0}}}}}"));
        };
        PricingMap? first = ModelsDevPricing.LoadOnce(cell, fetch);
        PricingMap? second = ModelsDevPricing.LoadOnce(cell, fetch);
        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void KeepsModelsDevFallbackDisabledForEmbeddedAndOfflinePricing()
    {
        Assert.False(PricingMap.LoadEmbedded().EnableModelsDevFallback);
        Assert.False(PricingMap.Load(CodexUsage.PricingMode.Offline).EnableModelsDevFallback);
    }

    [Fact]
    public void LoadOnlineFetchesOnceThenThrottlesForSixHours()
    {
        PricingMap.ResetOnlineCacheForTests();
        DateTime now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        Func<DateTime> previousClock = PricingMap.UtcNow;
        PricingMap.UtcNow = () => now;
        int requests = 0;
        try
        {
            using var fetcher = PricingFetch.OverrideJsonFetcherForTests((url, load) =>
            {
                if (url != PricingFetch.LiteLlmPricingUrl)
                {
                    throw new IOException("models.dev unavailable");
                }
                requests++;
                Assert.True(load(FetchedBody));
            });
            PricingMap first = PricingMap.Load(CodexUsage.PricingMode.Online);
            Assert.Equal(1, requests);
            Assert.True(first.EnableModelsDevFallback);
            Assert.Equal(1e-6, first.ResolveAt(null, [("gpt-fetched", MatchKind.Exact)], null)!.Value.Rates.Input);

            now += TimeSpan.FromSeconds(60);
            Assert.Same(first, PricingMap.Load(CodexUsage.PricingMode.Online));
            now += TimeSpan.FromHours(5);
            Assert.Same(first, PricingMap.Load(CodexUsage.PricingMode.Online));
            Assert.Equal(1, requests);

            now += TimeSpan.FromHours(1);
            PricingMap second = PricingMap.Load(CodexUsage.PricingMode.Online);
            Assert.Equal(2, requests);
            Assert.NotNull(second.Find("gpt-fetched"));
        }
        finally
        {
            PricingMap.UtcNow = previousClock;
            PricingMap.ResetOnlineCacheForTests();
        }
    }

    [Fact]
    public void LoadOnlineFallsBackToEmbeddedPricingAndRetriesLater()
    {
        PricingMap.ResetOnlineCacheForTests();
        DateTime now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
        Func<DateTime> previousClock = PricingMap.UtcNow;
        PricingMap.UtcNow = () => now;
        int requests = 0;
        bool fail = true;
        try
        {
            using var fetcher = PricingFetch.OverrideJsonFetcherForTests((url, load) =>
            {
                if (url != PricingFetch.LiteLlmPricingUrl)
                {
                    throw new IOException("models.dev unavailable");
                }
                requests++;
                if (fail)
                {
                    throw new IOException("offline");
                }
                Assert.True(load(FetchedBody));
            });
            PricingMap failed = PricingMap.Load(CodexUsage.PricingMode.Online);
            Assert.Equal(1, requests);
            Assert.True(failed.EnableModelsDevFallback);
            Assert.Null(failed.Find("gpt-fetched"));
            Assert.NotNull(failed.Find("gpt-5"));

            now += TimeSpan.FromMinutes(5);
            Assert.Same(failed, PricingMap.Load(CodexUsage.PricingMode.Online));
            Assert.Equal(1, requests);

            fail = false;
            now += TimeSpan.FromMinutes(11);
            PricingMap recovered = PricingMap.Load(CodexUsage.PricingMode.Online);
            Assert.Equal(2, requests);
            Assert.NotNull(recovered.Find("gpt-fetched"));

            // A later failed revalidation keeps the last good map.
            fail = true;
            now += TimeSpan.FromHours(7);
            Assert.Same(recovered, PricingMap.Load(CodexUsage.PricingMode.Online));
            Assert.Equal(3, requests);
        }
        finally
        {
            PricingMap.UtcNow = previousClock;
            PricingMap.ResetOnlineCacheForTests();
        }
    }

    // Manual smoke test of the real network path. Set CODEXWIDGET_ONLINE_SMOKE=1 to run it; otherwise it returns at once.
    [Fact]
    public void OnlineSmokeRunFetchesWritesTheEtagCacheAndThrottles()
    {
        if (Environment.GetEnvironmentVariable("CODEXWIDGET_ONLINE_SMOKE") != "1")
        {
            return;
        }
        PricingMap.ResetOnlineCacheForTests();
        using var fetcher = PricingFetch.OverrideJsonFetcherForTests(HttpJsonFetcher.Fetch);
        int before = HttpJsonFetcher.RequestCount;
        PricingMap first = PricingMap.Load(CodexUsage.PricingMode.Online);
        int afterFirst = HttpJsonFetcher.RequestCount;
        PricingMap second = PricingMap.Load(CodexUsage.PricingMode.Online);
        int afterSecond = HttpJsonFetcher.RequestCount;
        string cacheDir = HttpJsonFetcher.DefaultCacheDir()!;
        string cacheFile = HttpJsonFetcher.CacheEntry.ForUrl(cacheDir, PricingFetch.LiteLlmPricingUrl).Path;
        var cached = HttpJsonFetcher.CacheEntry.ForUrl(cacheDir, PricingFetch.LiteLlmPricingUrl).Read();
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "codexwidget-smoke.txt"),
            $"requests first load: {afterFirst - before}\nrequests second load: {afterSecond - afterFirst}\nsame instance: {ReferenceEquals(first, second)}\n"
            + $"rows: {first.Rows.Count}\ncache file: {cacheFile}\ncache etag: {cached?.Etag}\ncache bytes: {cached?.Body.Length}\n"
            + $"fallback: {first.EnableModelsDevFallback}\ngpt-5: {first.Find("gpt-5")?.Input}\n");
        Assert.Equal(0, afterSecond - afterFirst);
        Assert.True(first.EnableModelsDevFallback);
    }
}
