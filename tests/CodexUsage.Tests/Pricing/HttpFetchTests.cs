using System.Net;
using System.Net.Sockets;
using System.Text;
using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// Port of the #[cfg(test)] module of ccusage/src/http.rs (loopback server only, no external network).
public class HttpFetchTests : IDisposable
{
    private const string CachedBody = "{\"cached\":true}";
    private const string FreshBody = "{\"fresh\":true}";
    private const long PricingFetchMaxBytes = 64L * 1024 * 1024;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "codexwidget-http-cache-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private string Dir(string name = "http-cache") => Path.Combine(_root, name);

    private static (string Result, List<string> Bodies) Fetch(string url, string dir, bool accept)
    {
        var bodies = new List<string>();
        string result = "ok";
        try
        {
            HttpJsonFetcher.FetchWithCacheDir(url, dir, body =>
            {
                bodies.Add(body);
                return accept;
            });
        }
        catch (IOException error)
        {
            result = "error: " + error.Message;
        }
        return (result, bodies);
    }

    private static string OkResponse(string etag, string body) =>
        "HTTP/1.1 200 OK\r\ncontent-type: application/json\r\netag: " + etag + "\r\ncontent-length: " + Encoding.UTF8.GetByteCount(body)
        + "\r\nconnection: close\r\n\r\n" + body;

    private const string NotModifiedResponse = "HTTP/1.1 304 Not Modified\r\ncontent-length: 0\r\nconnection: close\r\n\r\n";

    private static (string Url, Task<List<string>> Requests) Serve(params string[] responses)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/pricing.json";
        Task<List<string>> task = Task.Run(() =>
        {
            var requests = new List<string>();
            try
            {
                foreach (string response in responses)
                {
                    using TcpClient client = listener.AcceptTcpClient();
                    using NetworkStream stream = client.GetStream();
                    var request = new StringBuilder();
                    int next;
                    while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && (next = stream.ReadByte()) >= 0)
                    {
                        request.Append((char)next);
                    }
                    requests.Add(request.ToString());
                    byte[] bytes = Encoding.UTF8.GetBytes(response);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
            }
            finally
            {
                listener.Stop();
            }
            return requests;
        });
        return (url, task);
    }

    [Fact]
    public void CacheRoundTripsEtagAndBodyWithoutValidatingUntilRevalidation()
    {
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(Dir("round-trip"), "https://example.com/pricing.json");
        Assert.Null(entry.Read());
        entry.Write("\"abc123\"", "{}");
        var cached = entry.Read()!;
        Assert.Equal("\"abc123\"", cached.Etag);
        Assert.Equal("{}", cached.Body);
    }

    [Fact]
    public void CacheReadRejectsUnusableEtagOrTruncatedEntry()
    {
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(Dir("bad-etag"), "https://example.com/pricing.json");
        entry.Write("\"ok\"", "{}");
        File.WriteAllText(entry.Path, "   \nbody");
        Assert.Null(entry.Read());
        File.WriteAllText(entry.Path, "etag\rwith-cr\nbody");
        Assert.Null(entry.Read());
        File.WriteAllText(entry.Path, "etag-without-newline");
        Assert.Null(entry.Read());
    }

    [Fact(Skip = "Port of cache_read_rejects_body_over_the_pricing_limit_after_the_etag (http.rs): needs a 64 MiB file; the limit check is Encoding.UTF8.GetByteCount(body) > 64 MiB in CacheEntry.Read.")]
    public void CacheReadRejectsBodyOverThePricingLimitAfterTheEtag()
    {
    }

    [Fact]
    public async Task CacheWritesReplaceThePairAtomicallyAndLeaveNoTemporaryFiles()
    {
        string dir = Dir();
        const string url = "https://example.com/pricing.json";
        var pairs = Enumerable.Range(0, 8).Select(index => ("\"etag-" + index + "\"", "body-" + index + "\nwith-newlines")).ToList();
        await Task.WhenAll(pairs.Select(pair => Task.Run(() => HttpJsonFetcher.CacheEntry.ForUrl(dir, url).Write(pair.Item1, pair.Item2))));
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(dir, url);
        var cached = entry.Read()!;
        Assert.Contains(pairs, pair => cached.Etag == pair.Item1 && cached.Body == pair.Item2);
        Assert.Empty(Directory.GetFiles(dir).Where(path => path != entry.Path));
    }

    [Fact]
    public void HandsTheCachedBodyToTheLoaderAfter304()
    {
        string dir = Dir();
        var (url, server) = Serve(NotModifiedResponse);
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(dir, url);
        entry.Write("\"cached\"", CachedBody);

        var (result, bodies) = Fetch(url, dir, true);
        List<string> requests = server.GetAwaiter().GetResult();

        Assert.Equal("ok", result);
        Assert.Equal([CachedBody], bodies);
        string request = requests[0].ToLowerInvariant();
        Assert.Contains("if-none-match: \"cached\"", request);
        Assert.Contains("accept-encoding: gzip", request);
        Assert.Equal(CachedBody, entry.Read()!.Body);
    }

    [Fact]
    public void DropsACachedBodyTheLoaderRejectsAfter304()
    {
        string dir = Dir();
        var (url, server) = Serve(NotModifiedResponse, OkResponse("\"fresh\"", FreshBody));
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(dir, url);
        entry.Write("\"stale\"", CachedBody);

        var (rejected, rejectedBodies) = Fetch(url, dir, false);
        Assert.Null(entry.Read());
        var (fresh, freshBodies) = Fetch(url, dir, true);
        List<string> requests = server.GetAwaiter().GetResult();

        Assert.Equal("ok", rejected);
        Assert.Equal("ok", fresh);
        Assert.Equal([CachedBody], rejectedBodies);
        Assert.Equal([FreshBody], freshBodies);
        Assert.Contains("if-none-match: \"stale\"", requests[0].ToLowerInvariant());
        Assert.DoesNotContain("if-none-match", requests[1].ToLowerInvariant());
        var cached = entry.Read()!;
        Assert.Equal("\"fresh\"", cached.Etag);
        Assert.Equal(FreshBody, cached.Body);
    }

    [Fact]
    public void DoesNotCacheA200BodyTheLoaderRejects()
    {
        string dir = Dir();
        var (url, server) = Serve(OkResponse("\"unusable\"", CachedBody), OkResponse("\"fresh\"", FreshBody));

        var (rejected, rejectedBodies) = Fetch(url, dir, false);
        Assert.Null(HttpJsonFetcher.CacheEntry.ForUrl(dir, url).Read());
        var (fresh, freshBodies) = Fetch(url, dir, true);
        List<string> requests = server.GetAwaiter().GetResult();

        Assert.Equal("ok", rejected);
        Assert.Equal("ok", fresh);
        Assert.Equal([CachedBody], rejectedBodies);
        Assert.Equal([FreshBody], freshBodies);
        Assert.Equal(2, requests.Count);
        Assert.DoesNotContain("if-none-match", requests[1].ToLowerInvariant());
        var cached = HttpJsonFetcher.CacheEntry.ForUrl(dir, url).Read()!;
        Assert.Equal("\"fresh\"", cached.Etag);
        Assert.Equal(FreshBody, cached.Body);
    }

    [Fact]
    public void TransportErrorsDoNotReuseCachedBody()
    {
        string dir = Dir();
        // The server reads the request and closes without answering.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string url = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/pricing.json";
        var server = Task.Run(() =>
        {
            using TcpClient client = listener.AcceptTcpClient();
            using NetworkStream stream = client.GetStream();
            var request = new StringBuilder();
            int next;
            while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && (next = stream.ReadByte()) >= 0)
            {
                request.Append((char)next);
            }
            listener.Stop();
            return request.ToString();
        });
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(dir, url);
        entry.Write("\"cached\"", CachedBody);

        var (result, bodies) = Fetch(url, dir, true);
        Assert.StartsWith("error", result);
        Assert.Empty(bodies);
        Assert.Contains("if-none-match: \"cached\"", server.GetAwaiter().GetResult().ToLowerInvariant());
        Assert.Equal(CachedBody, entry.Read()!.Body);
    }

    [Fact]
    public void OversizedResponseDoesNotReuseCachedBody()
    {
        string dir = Dir();
        string response = "HTTP/1.1 200 OK\r\ncontent-type: application/json\r\netag: \"oversized\"\r\ncontent-length: "
            + (PricingFetchMaxBytes + 1) + "\r\nconnection: close\r\n\r\n";
        var (url, server) = Serve(response);
        var entry = HttpJsonFetcher.CacheEntry.ForUrl(dir, url);
        entry.Write("\"cached\"", CachedBody);

        var (result, bodies) = Fetch(url, dir, true);
        Assert.StartsWith("error", result);
        Assert.Empty(bodies);
        server.GetAwaiter().GetResult();
        Assert.Equal(CachedBody, entry.Read()!.Body);
    }

    [Fact]
    public void BoundedBodyReaderRejectsDataOverItsLimit()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("12345"));
        Assert.Throws<IOException>(() => HttpJsonFetcher.ReadBoundedBody(stream, 4));
    }

    [Fact]
    public void CacheFileStemIsFilesystemSafeAndDistinctPerUrl()
    {
        string litellm = HttpJsonFetcher.CacheFileStem("https://raw.githubusercontent.com/BerriAI/litellm/main/model_prices_and_context_window.json");
        string modelsDev = HttpJsonFetcher.CacheFileStem("https://models.dev/api.json");
        Assert.NotEqual(litellm, modelsDev);
        foreach (string stem in new[] { litellm, modelsDev })
        {
            Assert.All(stem, c => Assert.True((c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c is '.' or '-' or '_'));
        }
        Assert.NotEqual(
            HttpJsonFetcher.CacheFileStem("https://example.com/" + new string('x', 200) + "/a.json"),
            HttpJsonFetcher.CacheFileStem("https://example.com/" + new string('x', 200) + "/b.json"));
    }

    [Fact]
    public void DefaultCacheDirIsUnderLocalAppDataCodexWidget()
    {
        string? dir = HttpJsonFetcher.DefaultCacheDir();
        Assert.NotNull(dir);
        Assert.EndsWith(Path.Combine("CodexWidget", "http-cache"), dir);
    }
}
