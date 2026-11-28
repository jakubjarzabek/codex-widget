using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using CodexUsage.Pricing;

namespace CodexUsage.Tests.Pricing;

// The ported and golden tests expect the full ccusage LiteLLM set (929 rows), but the DLL ships a trimmed one
// (OpenAI/Claude/Gemini). Load the full set into the embedded-sources seam before anything reads it.
internal static class CcusageLiteLlmSnapshot
{
    [ModuleInitializer]
    internal static void Install()
    {
        using var gzip = new GZipStream(
            File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Data", "litellm-pricing-ccusage.json.gz")),
            CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, new UTF8Encoding(false));
        EmbeddedSources.UseLiteLlmPricingForTests(reader.ReadToEnd());
    }
}
