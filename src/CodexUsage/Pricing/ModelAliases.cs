using System.Text.Json;

namespace CodexUsage.Pricing;

// Port of model_aliases.rs
internal static class ModelAliases
{
    private const string ModelAliasesEnv = "CCUSAGE_MODEL_ALIASES";

    private static readonly object Gate = new();
    private static Dictionary<string, string>? _aliases;
    private static readonly SemaphoreSlim TestLock = new(1, 1);

    // Port of model_aliases.rs: resolve_model_name
    public static string ResolveModelName(string model)
    {
        Dictionary<string, string> aliases = Current();
        lock (Gate)
        {
            if (aliases.TryGetValue(model, out string? alias) && alias.Length != 0)
            {
                return alias;
            }
            if (model.EndsWith("-fast", StringComparison.Ordinal))
            {
                string baseModel = model.Substring(0, model.Length - "-fast".Length);
                if (aliases.TryGetValue(baseModel, out string? baseAlias) && baseAlias.Length != 0)
                {
                    return baseAlias + "-fast";
                }
            }
        }
        return model;
    }

    private static Dictionary<string, string> Current()
    {
        lock (Gate)
        {
            return _aliases ??= LoadModelAliasesFromEnv();
        }
    }

    // Port of model_aliases.rs: load_model_aliases_from_env
    private static Dictionary<string, string> LoadModelAliasesFromEnv()
    {
        string? raw = Environment.GetEnvironmentVariable(ModelAliasesEnv);
        return raw == null ? new Dictionary<string, string>(StringComparer.Ordinal) : ParseModelAliases(raw);
    }

    // Port of model_aliases.rs: parse_model_aliases
    internal static Dictionary<string, string> ParseModelAliases(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('{') && TryParseJsonMap(trimmed) is { } parsed)
        {
            return parsed;
        }

        string stripped = trimmed;
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            stripped = trimmed.Substring(1, trimmed.Length - 2);
        }

        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in stripped.Split([',', ';', '\n']))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0)
            {
                continue;
            }
            string from = pair.Substring(0, eq).Trim();
            string to = pair.Substring(eq + 1).Trim();
            if (from.Length != 0 && to.Length != 0)
            {
                aliases[from] = to;
            }
        }
        return aliases;
    }

    // serde_json::from_str::<BTreeMap<String, String>>
    private static Dictionary<string, string>? TryParseJsonMap(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    return null;
                }
                map[property.Name] = property.Value.GetString()!;
            }
            return map;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // Port of model_aliases.rs: set_model_aliases_for_tests (the returned guard restores the previous map)
    internal static IDisposable SetModelAliasesForTests(params (string From, string To)[] aliases)
    {
        TestLock.Wait();
        Dictionary<string, string> previous;
        lock (Gate)
        {
            _aliases ??= LoadModelAliasesFromEnv();
            previous = _aliases;
            var next = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string from, string to) in aliases)
            {
                next[from] = to;
            }
            _aliases = next;
        }
        return new Guard(previous);
    }

    private sealed class Guard(Dictionary<string, string> previous) : IDisposable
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
                _aliases = previous;
            }
            TestLock.Release();
        }
    }
}
