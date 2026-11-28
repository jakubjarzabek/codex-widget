using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// The other tests run against the full ccusage LiteLLM set (via CcusageLiteLlmSnapshot).
// These check the data the DLL really ships, bypassing that test seam.
public class ShippedDataTests
{
    private static JsonDocument Shipped() => JsonDocument.Parse(SpeedMultipliers.ReadResource("litellm-pricing.json"));

    private static JsonDocument Snapshot()
    {
        using var gzip = new GZipStream(
            File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "litellm-pricing-ccusage.json.gz")),
            CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, new UTF8Encoding(false));
        return JsonDocument.Parse(reader.ReadToEnd());
    }

    private static string Provider(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty("litellm_provider", out JsonElement p)
        && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";

    private static bool TrimRule(string key, string provider) => provider switch
    {
        "openai" or "text-completion-openai" =>
            key.StartsWith("gpt-", StringComparison.Ordinal) || key == "o3" || key.StartsWith("o3-", StringComparison.Ordinal)
            || key == "o4-mini" || key.StartsWith("o4-mini-", StringComparison.Ordinal),
        "anthropic" => key.StartsWith("claude-", StringComparison.Ordinal),
        "gemini" => key.StartsWith("gemini/gemini-", StringComparison.Ordinal),
        _ => false,
    };

    [Fact]
    public void ShippedLiteLlmContainsCoreModels()
    {
        using JsonDocument doc = Shipped();
        foreach (string key in new[] { "gpt-5", "gpt-5-codex", "gpt-5.5", "claude-sonnet-4-5", "claude-opus-4-6", "gemini/gemini-2.5-pro" })
        {
            Assert.True(doc.RootElement.TryGetProperty(key, out _), key);
        }
    }

    [Fact]
    public void ShippedLiteLlmExcludesOtherProviders()
    {
        using JsonDocument doc = Shipped();
        string[] prefixes = ["azure/", "xai/", "zai/", "openrouter/", "bedrock/", "anthropic.", "us.anthropic."];
        string[] providers = ["bedrock", "bedrock_converse", "deepseek", "xai", "zai", "azure"];
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
        {
            foreach (string prefix in prefixes)
            {
                Assert.False(p.Name.StartsWith(prefix, StringComparison.Ordinal), p.Name);
            }
            Assert.DoesNotContain("deepseek", p.Name, StringComparison.Ordinal);
            Assert.DoesNotContain(Provider(p.Value), providers);
        }
    }

    [Fact]
    public void ShippedRowsMatchCcusageSnapshot()
    {
        using JsonDocument shipped = Shipped();
        using JsonDocument snapshot = Snapshot();
        foreach (JsonProperty p in shipped.RootElement.EnumerateObject())
        {
            Assert.True(snapshot.RootElement.TryGetProperty(p.Name, out JsonElement row), p.Name);
            Assert.Equal(row.GetRawText(), p.Value.GetRawText());
        }
    }

    [Fact]
    public void ShippedKeySetIsTheTrimRuleSubset()
    {
        using JsonDocument shipped = Shipped();
        using JsonDocument snapshot = Snapshot();
        List<string> expected = snapshot.RootElement.EnumerateObject()
            .Where(p => TrimRule(p.Name, Provider(p.Value))).Select(p => p.Name).ToList();
        List<string> actual = shipped.RootElement.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(expected, actual);
        Assert.Equal(212, actual.Count);
        Assert.Equal(929, snapshot.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public void EmbeddedDataResourcesAreGzipped()
    {
        const string prefix = "CodexUsage.Pricing.Data.";
        string[] names = typeof(SpeedMultipliers).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        string[] expected =
        [
            "fast-multiplier-overrides", "flex-multiplier-overrides", "litellm-pricing", "litellm-sources",
            "models-dev-catalog-rules", "models-dev-pricing", "ultrafast-multiplier-overrides",
        ];
        Assert.Equal(expected.Select(n => prefix + n + ".json.gz").OrderBy(n => n, StringComparer.Ordinal), names);
    }

    [Fact]
    public void ShippedSourcesCarryPaidHosts()
    {
        LiteLlmSources? sources = EmbeddedSources.Parse(SpeedMultipliers.ReadResource("litellm-sources.json"));
        Assert.NotNull(sources);
        Assert.NotEmpty(sources!.PaidHostProviders);
        Assert.Equal(267, sources.PaidHostProviders.Count);
    }
}
