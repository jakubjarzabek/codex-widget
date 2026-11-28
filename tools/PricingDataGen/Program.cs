using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CodexUsage.Pricing;

// One-off generator: turns the raw LiteLLM snapshot into the trimmed, gzipped data embedded in CodexUsage.dll.
// Usage: dotnet run --project tools/PricingDataGen -- <raw-litellm.json>
if (args.Length != 1)
{
    Console.Error.WriteLine("usage: PricingDataGen <raw-litellm.json>");
    return 2;
}

var utf8 = new UTF8Encoding(false);
string raw = utf8.GetString(File.ReadAllBytes(args[0]));

string? root = Directory.GetCurrentDirectory();
while (root != null && !File.Exists(Path.Combine(root, "CodexWidget.slnx")))
{
    root = Path.GetDirectoryName(root);
}
if (root == null)
{
    Console.Error.WriteLine("CodexWidget.slnx not found above the current directory");
    return 1;
}
string dataDir = Path.Combine(root, "src", "CodexUsage", "Pricing", "Data");
string testDataDir = Path.Combine(root, "tests", "CodexUsage.Tests", "Data");
Directory.CreateDirectory(testDataDir);

string Input(string name)
{
    string plain = Path.Combine(dataDir, name + ".json");
    if (File.Exists(plain))
    {
        return utf8.GetString(File.ReadAllBytes(plain));
    }
    using var gz = new GZipStream(File.OpenRead(plain + ".gz"), CompressionMode.Decompress);
    using var reader = new StreamReader(gz, utf8);
    return reader.ReadToEnd();
}

byte[] Gzip(byte[] bytes)
{
    var ms = new MemoryStream();
    using (var gz = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
    {
        gz.Write(bytes);
    }
    return ms.ToArray();
}

var outputs = new List<(string Path, byte[] Data)>();
void Out(string path, string text) => outputs.Add((path, Gzip(utf8.GetBytes(text))));

string modelsDev = Input("models-dev-pricing");
string sourcesJson = Input("litellm-sources");

List<string> paidHosts = LiteLlmFilter.PaidHostProviders(raw, modelsDev) ?? throw new InvalidOperationException("paid hosts");
LiteLlmSources sources = EmbeddedSources.Parse(sourcesJson) ?? throw new InvalidOperationException("sources");
sources.PaidHostProviders = paidHosts;
string full = LiteLlmFilter.FilterPricingJson(raw, sources) ?? throw new InvalidOperationException("filter");

// Trim to the OpenAI / Claude / Gemini rows the widget needs.
string trimmed;
int kept = 0;
{
    using JsonDocument doc = JsonDocument.Parse(full);
    using var ms = new MemoryStream();
    using (var w = new Utf8JsonWriter(ms))
    {
        w.WriteStartObject();
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
        {
            string key = p.Name;
            string provider = p.Value.ValueKind == JsonValueKind.Object
                && p.Value.TryGetProperty("litellm_provider", out JsonElement lp) && lp.ValueKind == JsonValueKind.String
                ? lp.GetString()! : "";
            bool keep = provider switch
            {
                "openai" or "text-completion-openai" =>
                    key.StartsWith("gpt-", StringComparison.Ordinal) || key == "o3" || key.StartsWith("o3-", StringComparison.Ordinal)
                    || key == "o4-mini" || key.StartsWith("o4-mini-", StringComparison.Ordinal),
                "anthropic" => key.StartsWith("claude-", StringComparison.Ordinal),
                "gemini" => key.StartsWith("gemini/gemini-", StringComparison.Ordinal),
                _ => false,
            };
            if (keep)
            {
                w.WritePropertyName(p.Name);
                p.Value.WriteTo(w);
                kept++;
            }
        }
        w.WriteEndObject();
    }
    trimmed = utf8.GetString(ms.ToArray());
}
Console.WriteLine($"rows: full={CountRows(full)} trimmed={kept}");

static int CountRows(string json)
{
    using JsonDocument d = JsonDocument.Parse(json);
    return d.RootElement.EnumerateObject().Count();
}

// litellm-sources.json with paidHostProviders baked in.
string newSources;
{
    using JsonDocument doc = JsonDocument.Parse(sourcesJson);
    using var ms = new MemoryStream();
    using (var w = new Utf8JsonWriter(ms))
    {
        void WritePaid()
        {
            w.WriteStartArray("paidHostProviders");
            foreach (string h in paidHosts)
            {
                w.WriteStringValue(h);
            }
            w.WriteEndArray();
        }
        bool wrote = false;
        w.WriteStartObject();
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
        {
            if (p.Name == "paidHostProviders")
            {
                WritePaid();
                wrote = true;
                continue;
            }
            w.WritePropertyName(p.Name);
            p.Value.WriteTo(w);
        }
        if (!wrote)
        {
            WritePaid();
        }
        w.WriteEndObject();
    }
    newSources = utf8.GetString(ms.ToArray());
}

string minModelsDev;
{
    using JsonDocument doc = JsonDocument.Parse(modelsDev);
    using var ms = new MemoryStream();
    using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Indented = false }))
    {
        doc.RootElement.WriteTo(w);
    }
    minModelsDev = utf8.GetString(ms.ToArray());
}

Out(Path.Combine(dataDir, "litellm-pricing.json.gz"), trimmed);
Out(Path.Combine(dataDir, "litellm-sources.json.gz"), newSources);
Out(Path.Combine(dataDir, "models-dev-pricing.json.gz"), minModelsDev);
Out(Path.Combine(testDataDir, "litellm-pricing-ccusage.json.gz"), full);

var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "litellm-pricing.json", "litellm-sources.json", "models-dev-pricing.json" };
foreach (string file in Directory.GetFiles(dataDir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
{
    if (handled.Contains(Path.GetFileName(file))
        || string.Equals(Path.GetFullPath(file), Path.GetFullPath(args[0]), StringComparison.OrdinalIgnoreCase))
    {
        continue;
    }
    outputs.Add((file + ".gz", Gzip(File.ReadAllBytes(file))));
}

foreach ((string path, byte[] data) in outputs)
{
    File.WriteAllBytes(path, data);
    Console.WriteLine($"{path}  {data.Length} bytes");
}
foreach (string file in Directory.GetFiles(dataDir, "*.json"))
{
    File.Delete(file);
}
return 0;
