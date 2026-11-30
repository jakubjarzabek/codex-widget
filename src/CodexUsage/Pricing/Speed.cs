using System.Reflection;
using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of speed.rs: PublishedSpeed
internal readonly record struct PublishedSpeed
{
    public double? Fast { get; init; }
    public double? Ultrafast { get; init; }
    public double? Flex { get; init; }

    // Port of speed.rs: PublishedSpeed::or
    internal PublishedSpeed Or(PublishedSpeed other) => new()
    {
        Fast = Fast ?? other.Fast,
        Ultrafast = Ultrafast ?? other.Ultrafast,
        Flex = Flex ?? other.Flex,
    };

    // Port of speed.rs: PublishedSpeed::applied_to
    internal Pricing AppliedTo(Pricing pricing) => pricing with
    {
        FastMultiplier = Fast ?? 1.0,
        UltrafastMultiplier = Ultrafast ?? 1.0,
        FlexMultiplier = Flex ?? 1.0,
    };
}

// Port of speed.rs: SpeedMultipliers
internal sealed class SpeedMultipliers
{
    private const string ResourcePrefix = "CodexUsage.Pricing.Data.";

    private static readonly Lazy<SpeedMultipliers> Tables = new(() => new SpeedMultipliers(
        SpeedMultiplierOverrides.Load(ReadResource("fast-multiplier-overrides.json")),
        SpeedMultiplierOverrides.Load(ReadResource("ultrafast-multiplier-overrides.json")),
        SpeedMultiplierOverrides.Load(ReadResource("flex-multiplier-overrides.json"))));

    private readonly SpeedMultiplierOverrides _fast;
    private readonly SpeedMultiplierOverrides _ultrafast;
    private readonly SpeedMultiplierOverrides _flex;

    private SpeedMultipliers(SpeedMultiplierOverrides fast, SpeedMultiplierOverrides ultrafast, SpeedMultiplierOverrides flex)
    {
        _fast = fast;
        _ultrafast = ultrafast;
        _flex = flex;
    }

    // Port of speed.rs: SpeedMultipliers::get
    internal static SpeedMultipliers Get() => Tables.Value;

    // Port of speed.rs: SpeedMultipliers::for_model
    internal PublishedSpeed ForModel(string model) => new()
    {
        Fast = _fast.MultiplierFor(model),
        Ultrafast = _ultrafast.MultiplierFor(model),
        Flex = _flex.MultiplierFor(model),
    };

    internal static string ReadResource(string fileName)
    {
        using Stream stream = typeof(SpeedMultipliers).Assembly.GetManifestResourceStream(ResourcePrefix + fileName + ".gz")
            ?? throw new InvalidOperationException("missing embedded resource " + fileName);
        using var gzip = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, new System.Text.UTF8Encoding(false));
        return reader.ReadToEnd();
    }
}

// Port of speed.rs: SpeedMultiplierOverrides
internal sealed class SpeedMultiplierOverrides
{
    private readonly Dictionary<string, double> _exact = new Dictionary<string, double>(StringComparer.Ordinal);

    // Iteration order of the Rust FxHashMap is unobservable here: at most one prefix can match one part.
    private readonly List<KeyValuePair<string, double>> _normalizedPrefix = [];

    // Port of speed.rs: SpeedMultiplierOverrides::load
    internal static SpeedMultiplierOverrides Load(string json)
    {
        var result = new SpeedMultiplierOverrides();
        using JsonDocument document = JsonDocument.Parse(json);
        foreach (JsonProperty property in document.RootElement.GetProperty("exact").EnumerateObject())
        {
            result._exact[property.Name] = property.Value.GetDouble();
        }
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (JsonProperty property in document.RootElement.GetProperty("normalized_prefix").EnumerateObject())
        {
            double value = property.Value.GetDouble();
            if (seen.TryGetValue(property.Name, out int existing))
            {
                result._normalizedPrefix[existing] = new KeyValuePair<string, double>(property.Name, value);
            }
            else
            {
                seen[property.Name] = result._normalizedPrefix.Count;
                result._normalizedPrefix.Add(new KeyValuePair<string, double>(property.Name, value));
            }
        }
        return result;
    }

    internal static SpeedMultiplierOverrides FromMaps(
        IEnumerable<KeyValuePair<string, double>> exact,
        IEnumerable<KeyValuePair<string, double>> normalizedPrefix)
    {
        var result = new SpeedMultiplierOverrides();
        foreach (var pair in exact)
        {
            result._exact[pair.Key] = pair.Value;
        }
        result._normalizedPrefix.AddRange(normalizedPrefix);
        return result;
    }

    // Port of speed.rs: SpeedMultiplierOverrides::multiplier_for
    internal double? MultiplierFor(string model)
    {
        if (_exact.TryGetValue(model, out double direct))
            return direct;
        
        string? modelAlias = PricingKeys.PricingAlias(model);
        if (modelAlias != null && _exact.TryGetValue(modelAlias, out double viaAlias))
        {
            return viaAlias;
        }
        foreach (string rawPart in model.Split(['/', ':']))
        {
            // part, then the suffix after each '.'
            var candidates = new List<string> { rawPart };
            for (int i = 0; i < rawPart.Length; i++)
            {
                if (rawPart[i] == '.')
                {
                    candidates.Add(rawPart.Substring(i + 1));
                }
            }
            foreach (string part in candidates)
            {
                string baseName = PricingKeys.ModelWithoutDateSuffix(part);
                if (_exact.TryGetValue(part, out double exactPart))
                {
                    return exactPart;
                }
                if (_exact.TryGetValue(baseName, out double exactBase))
                {
                    return exactBase;
                }
                string? alias = PricingKeys.PricingAlias(baseName);
                if (alias != null && _exact.TryGetValue(alias, out double aliasValue))
                {
                    return aliasValue;
                }
                string normalized = PricingKeys.NormalizedPricingKey(part);
                foreach (KeyValuePair<string, double> pair in _normalizedPrefix)
                {
                    if (PricingKeys.MatchesModelSuffix(normalized, pair.Key))
                    {
                        return pair.Value;
                    }
                }
            }
        }
        return null;
    }
}
