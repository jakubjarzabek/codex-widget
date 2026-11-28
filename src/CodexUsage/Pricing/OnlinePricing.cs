using System.Net;
using System.Text;

namespace CodexUsage.Pricing;

// Port of fetch.rs: JsonFetcher = fn(&str, &mut dyn FnMut(&str) -> bool) -> io::Result<()>
// `load` receives the body and returns whether it was accepted; a failed fetch throws (Rust: Err(io::Error)).
internal delegate void JsonFetcher(string url, Func<string, bool> load);

// Port of fetch.rs (URLs, fetcher injection) and of the fetch half of ccusage/src/http.rs.
internal static class PricingFetch
{
    internal const string LiteLlmPricingUrl =
        "https://raw.githubusercontent.com/BerriAI/litellm/main/model_prices_and_context_window.json";
    internal const string ModelsDevApiUrl = "https://models.dev/api.json";

    private static readonly object Gate = new();
    private static JsonFetcher _fetcher = HttpJsonFetcher.Fetch;

    // Port of fetch.rs: set_json_fetcher. Unlike the Rust OnceLock, a later call replaces the fetcher.
    internal static void SetJsonFetcher(JsonFetcher fetcher)
    {
        lock (Gate)
        {
            _fetcher = fetcher;
        }
    }

    private static readonly SemaphoreSlim TestLock = new(1, 1);

    // Test hook: installs a fetcher for the lifetime of the returned guard (serialised across tests).
    internal static IDisposable OverrideJsonFetcherForTests(JsonFetcher fetcher)
    {
        TestLock.Wait();
        JsonFetcher previous;
        lock (Gate)
        {
            previous = _fetcher;
            _fetcher = fetcher;
        }
        return new Restore(previous);
    }

    private sealed class Restore(JsonFetcher previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            lock (Gate)
            {
                _fetcher = previous;
            }
            TestLock.Release();
        }
    }

    // Port of fetch.rs: fetch_json_url
    private static void FetchJsonUrl(string url, Func<string, bool> load)
    {
        JsonFetcher fetcher;
        lock (Gate)
        {
            fetcher = _fetcher;
        }
        fetcher(url, load);
    }

    // Port of fetch.rs: fetch_pricing_json
    internal static void FetchPricingJson(Func<string, bool> load) => FetchJsonUrl(LiteLlmPricingUrl, load);

    // Port of fetch.rs: fetch_models_dev_json
    internal static void FetchModelsDevJson(Func<string, bool> load) => FetchJsonUrl(ModelsDevApiUrl, load);
}

// Port of ccusage/src/http.rs: fetch_json_with_cache_dir and the ETag disk cache.
internal static class HttpJsonFetcher
{
    private const int PricingFetchTimeoutSeconds = 10;
    private const long PricingFetchMaxBytes = 64L * 1024 * 1024;
    private const long CacheEtagMaxBytes = 4096;
    private const long CacheFileMaxBytes = PricingFetchMaxBytes + CacheEtagMaxBytes + 1;

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    // Number of HTTP requests sent so far (smoke tests assert that the in-process throttle avoids requests).
    internal static int RequestCount;

    // Test/diagnostic override of the cache directory; null = %LOCALAPPDATA%\CodexWidget\http-cache.
    internal static string? CacheDirOverride;

    // Port of http.rs: default_cache_dir (CodexWidget variant: %LOCALAPPDATA%\CodexWidget\http-cache)
    internal static string? DefaultCacheDir()
    {
        if (CacheDirOverride != null)
        {
            return CacheDirOverride;
        }
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "CodexWidget", "http-cache");
    }

    // Port of http.rs: fetch_json
    internal static void Fetch(string url, Func<string, bool> load) => FetchWithCacheDir(url, DefaultCacheDir(), load);

    // Port of http.rs: fetch_json_with_cache_dir
    internal static void FetchWithCacheDir(string url, string? cacheDir, Func<string, bool> load)
    {
        CacheEntry? cache = cacheDir != null ? CacheEntry.ForUrl(cacheDir, url) : null;
        CachedResponse? cached = cache?.Read();

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(PricingFetchTimeoutSeconds));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", "CodexWidget");
        if (cached != null)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", cached.Etag);
        }
        HttpResponseMessage response;
        try
        {
            Interlocked.Increment(ref RequestCount);
            response = Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            throw new IOException(error.Message, error);
        }
        using (response)
        {
            int status = (int)response.StatusCode;
            if (status == 304)
            {
                if (cached == null)
                {
                    throw new IOException("HTTP 304 without a cached body");
                }
                if (!load(cached.Body))
                {
                    cache?.Invalidate();
                }
                return;
            }
            if (status != 200)
            {
                throw new IOException("HTTP " + status);
            }
            if (response.Content.Headers.ContentLength is { } length && length > PricingFetchMaxBytes)
            {
                throw new IOException("response body over " + PricingFetchMaxBytes + " bytes");
            }
            string body;
            try
            {
                using Stream stream = response.Content.ReadAsStreamAsync(cancellation.Token).GetAwaiter().GetResult();
                body = ReadBoundedBody(stream, PricingFetchMaxBytes);
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException)
            {
                throw new IOException(error.Message, error);
            }
            string? etag = response.Headers.TryGetValues("ETag", out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
            if (load(body) && etag != null && cache != null)
            {
                cache.Write(etag, body);
            }
        }
    }

    // Port of http.rs: read_bounded_body
    internal static string ReadBoundedBody(Stream reader, long maxBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        while (true)
        {
            int read = reader.Read(chunk, 0, chunk.Length);
            if (read == 0)
            {
                break;
            }
            buffer.Write(chunk, 0, read);
            if (buffer.Length > maxBytes)
            {
                throw new IOException("response body over " + maxBytes + " bytes");
            }
        }
        try
        {
            return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (DecoderFallbackException error)
        {
            throw new IOException(error.Message, error);
        }
    }

    internal sealed record CachedResponse(string Etag, string Body);

    // Port of http.rs: CacheEntry
    internal sealed class CacheEntry
    {
        private static long _tmpSeq;

        public string Path { get; }

        private CacheEntry(string path) => Path = path;

        public static CacheEntry ForUrl(string dir, string url) =>
            new(System.IO.Path.Combine(dir, CacheFileStem(url) + ".cache"));

        public CachedResponse? Read()
        {
            try
            {
                var info = new FileInfo(Path);
                if (!info.Exists || info.Length > CacheFileMaxBytes)
                {
                    return null;
                }
                string raw = File.ReadAllText(Path, new UTF8Encoding(false, true));
                int newline = raw.IndexOf('\n');
                if (newline < 0)
                {
                    return null;
                }
                string etag = raw.Substring(0, newline);
                string body = raw.Substring(newline + 1);
                if (Encoding.UTF8.GetByteCount(body) > PricingFetchMaxBytes)
                {
                    return null;
                }
                etag = etag.Trim();
                return ValidEtag(etag) ? new CachedResponse(etag, body) : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
            {
                return null;
            }
        }

        public void Write(string etag, string body)
        {
            if (!ValidEtag(etag))
            {
                return;
            }
            string? parent = System.IO.Path.GetDirectoryName(Path);
            string tmp = Path + ".tmp." + Environment.ProcessId + "." + Interlocked.Increment(ref _tmpSeq);
            try
            {
                if (parent != null)
                {
                    Directory.CreateDirectory(parent);
                }
                File.WriteAllText(tmp, etag + "\n" + body, new UTF8Encoding(false));
                File.Move(tmp, Path, true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
                {
                }
            }
        }

        public void Invalidate()
        {
            try
            {
                File.Delete(Path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // Port of http.rs: valid_etag
    internal static bool ValidEtag(string etag)
    {
        if (etag.Length == 0 || etag.Length > CacheEtagMaxBytes)
        {
            return false;
        }
        foreach (char c in etag)
        {
            if (c >= 0x80 || c < 0x20 || c == 0x7f)
            {
                return false;
            }
        }
        return true;
    }

    // Port of http.rs: cache_file_stem
    internal static string CacheFileStem(string url)
    {
        ulong hash = 0xcbf2_9ce4_8422_2325UL;
        foreach (byte b in Encoding.UTF8.GetBytes(url))
        {
            hash ^= b;
            hash *= 0x0100_0000_01b3UL;
        }
        string trimmed = url;
        while (trimmed.StartsWith("https://", StringComparison.Ordinal))
        {
            trimmed = trimmed.Substring("https://".Length);
        }
        while (trimmed.StartsWith("http://", StringComparison.Ordinal))
        {
            trimmed = trimmed.Substring("http://".Length);
        }
        var name = new StringBuilder();
        foreach (char c in trimmed)
        {
            if (name.Length >= 80)
            {
                break;
            }
            bool keep = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c == '.' || c == '-' || c == '_';
            name.Append(keep ? c : '-');
        }
        return name + "-" + hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }
}

// Port of fetch.rs: models_dev_pricing / load_models_dev_pricing_once / load_models_dev_pricing
internal static class ModelsDevPricing
{
    private static readonly OnceCell<PricingMap> Cell = new();

    // Port of fetch.rs: models_dev_pricing (the live catalogue is fetched at most once per process)
    internal static PricingMap? Live() => LoadOnce(Cell, PricingFetch.FetchModelsDevJson);

    // Port of fetch.rs: load_models_dev_pricing_once
    internal static PricingMap? LoadOnce(OnceCell<PricingMap> cell, Action<Func<string, bool>> fetchJson) =>
        cell.GetOrInit(() => Load(fetchJson));

    // Port of fetch.rs: load_models_dev_pricing
    internal static PricingMap? Load(Action<Func<string, bool>> fetchJson)
    {
        var map = new PricingMap();
        bool loaded = false;
        try
        {
            fetchJson(json =>
            {
                loaded = map.LoadModelsDevJsonMissing(json) is > 0;
                return loaded;
            });
        }
        catch (Exception)
        {
            // Err(error): the models.dev catalogue stays unavailable and LiteLLM pricing is used.
            return null;
        }
        return loaded ? map : null;
    }
}

// Port of pricing.rs: load_base / load_with_overrides + fetch.rs: refresh_litellm
internal sealed partial class PricingMap
{
    // Widget throttle (not in the Rust): the online map is built once and revalidated at most every 6 hours;
    // after a failed refresh the next attempt waits 15 minutes.
    internal static readonly TimeSpan OnlineRevalidateInterval = TimeSpan.FromHours(6);
    internal static readonly TimeSpan OnlineRetryInterval = TimeSpan.FromMinutes(15);
    internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;

    private static readonly Lazy<PricingMap> OfflineShared = new(LoadEmbeddedCore, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly object OnlineGate = new();
    private static PricingMap? _online;
    private static bool _onlineRefreshed;
    private static DateTime _onlineNextAttempt;

    // Test hook: forget the cached online map.
    internal static void ResetOnlineCacheForTests()
    {
        lock (OnlineGate)
        {
            _online = null;
            _onlineRefreshed = false;
            _onlineNextAttempt = default;
        }
    }

    // Port of pricing.rs: PricingMap::load_with_overrides (empty override set)
    internal static PricingMap LoadCore(CodexUsage.PricingMode mode)
    {
        if (mode == CodexUsage.PricingMode.Offline)
        {
            // One shared instance, so derived maps (WithUserOverrides) and the resolver memo survive across refreshes.
            return OfflineShared.Value;
        }
        lock (OnlineGate)
        {
            DateTime now = UtcNow();
            if (_online != null && now < _onlineNextAttempt)
            {
                return _online;
            }
            (PricingMap map, bool refreshed) = LoadBase(false);
            if (refreshed || _online == null)
            {
                _online = map;
                _onlineRefreshed = refreshed;
            }
            // else: keep the previous (refreshed) map after a failed revalidation
            _onlineNextAttempt = now + (refreshed ? OnlineRevalidateInterval : OnlineRetryInterval);
            return _online;
        }
    }

    // Port of pricing.rs: PricingMap::load_base
    // NOTE: the Rust loads the live document in hash-map order; this port loads it in document order.
    internal static (PricingMap Map, bool Refreshed) LoadBase(bool offline)
    {
        PricingMap map = LoadEmbeddedCore();
        bool refreshed = false;
        if (!offline)
        {
            refreshed = map.RefreshLiteLlm(PricingFetch.FetchPricingJson);
        }
        map.EnableModelsDevFallback = !offline;
        return (map, refreshed);
    }

    // Port of fetch.rs: PricingMap::refresh_litellm. Returns whether a fetched body priced at least one model.
    internal bool RefreshLiteLlm(Action<Func<string, bool>> fetchJson)
    {
        bool accepted = false;
        try
        {
            fetchJson(json =>
            {
                var refreshed = new PricingMap();
                int loadedCount = refreshed.LoadJson(json);
                if (loadedCount > 0)
                {
                    refreshed.CompleteLayers(EmbeddedModelsDevPricing());
                    // `*self = refreshed`
                    Rows = refreshed.Rows;
                    Overrides = refreshed.Overrides;
                    ModelsDev = refreshed.ModelsDev;
                    LiveModelsDev = refreshed.LiveModelsDev;
                    EnableModelsDevFallback = refreshed.EnableModelsDevFallback;
                    _requests.Clear();
                    accepted = true;
                }
                return loadedCount > 0;
            });
        }
        catch (Exception)
        {
            // fetch or parse failure: keep the embedded pricing
        }
        return accepted;
    }
}
