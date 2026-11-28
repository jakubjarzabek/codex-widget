using CodexUsage.Common;

namespace CodexUsage.Config;

/// <summary>Port of ccusage-cli agents.rs: the agent registry as far as config parsing needs it.</summary>
internal static class ConfigAgents
{
    // agents.rs: BUILT_IN_AGENT_NAMES
    public static readonly string[] BuiltInAgentNames =
    [
        "claude", "codex", "opencode", "amp", "droid", "codebuff", "hermes", "pi", "goose", "openclaw", "kilo",
        "copilot", "gemini", "antigravity", "kimi", "qwen", "grok", "zcode", "cline", "dsh",
    ];

    // types.rs: AgentReportKind::from_name
    public static bool IsReportKind(string name) => name is "daily" or "weekly" or "monthly" or "session";

    public static bool IsBuiltIn(string name) => Array.IndexOf(BuiltInAgentNames, name) >= 0;

    // agents.rs: AgentSpec::accepts (extra commands: claude blocks/statusline, codex statusline)
    public static bool Accepts(string agent, string command) =>
        IsReportKind(command)
        || (agent == "claude" && command is "blocks" or "statusline")
        || (agent == "codex" && command == "statusline");

    // agents.rs: AgentId::from_colon_command
    public static (string Agent, string Report)? FromColonCommand(string command)
    {
        int colon = command.IndexOf(':');
        if (colon < 0)
        {
            return null;
        }
        string name = command[..colon];
        string report = command[(colon + 1)..];
        return IsBuiltIn(name) && Accepts(name, report) ? (name, report) : null;
    }
}

/// <summary>Port of layers.rs: Layer. The retained JSON object is the layer's options after discovered-mode pruning.</summary>
internal sealed class Layer
{
    public string? DateError { get; set; }
    public CfgValue Retained { get; set; } = CfgValue.NewObject();

    /// <summary>The value of an option key, or null when absent or JSON null (<c>Option::None</c>).</summary>
    public CfgValue? Get(string key) =>
        Retained.Fields.TryGetValue(key, out var value) && !value.IsNull ? value : null;

    public bool? GetBool(string key) => Get(key) is { Kind: CfgKind.Bool } value ? value.BoolValue : null;

    public string? GetString(string key) => Get(key) is { Kind: CfgKind.String } value ? value.StringValue : null;

    public IsoDate? GetDate(string key) =>
        GetString(key) is { } text ? ConfigSchema.ParseDateBound(text) : null;
}

/// <summary>Port of layers.rs: ConfigFile (without the pi store fields).</summary>
internal sealed class ConfigFile
{
    public string Path { get; set; } = "";
    public SortedDictionary<string, Layer> Layers { get; } = new(StringComparer.Ordinal);
    public List<string> Warnings { get; } = [];
}

internal sealed class ConfigParseException(string message) : Exception(message);

/// <summary>Port of layers.rs: ConfigFile::parse / parse_discovered and the decode helpers.</summary>
internal static class ConfigLayers
{
    // Port of layers.rs: ConfigFile::parse (explicit file: every problem is an error)
    public static ConfigFile Parse(CfgValue value) => ParseWith(value, true);

    // Port of layers.rs: ConfigFile::parse_discovered (invalid fields are dropped with a warning)
    public static ConfigFile ParseDiscovered(CfgValue value) => ParseWith(value, false);

    // Port of layers.rs: ConfigFile::parse_with. Throws ConfigParseException for the Err(..) results.
    private static ConfigFile ParseWith(CfgValue value, bool strict)
    {
        var root = Object(value, "$");
        var file = new ConfigFile();
        var warnings = file.Warnings;
        foreach (var (key, child) in root.Fields)
        {
            if (key == "$schema")
            {
                string? error = Decode(child, "$schema",
                    c => c.Kind == CfgKind.String ? null : ConfigSchema.InvalidType(c, "a string"));
                if (error is not null)
                {
                    if (strict)
                    {
                        throw new ConfigParseException(error);
                    }
                    warnings.Add("Invalid ccusage config field: " + error);
                }
            }
            else if (key == "defaults" && !child.IsNull)
            {
                file.Layers[key] = MakeLayer(child, key, strict, warnings);
            }
            else if (key == "commands" && !child.IsNull)
            {
                Commands(child, key, strict, file.Layers, warnings);
            }
            else if (ConfigAgents.IsBuiltIn(key) && !child.IsNull)
            {
                var fields = OptionObject(child, key, strict, warnings);
                if (fields is null)
                {
                    continue;
                }
                foreach (var (name, fieldValue) in fields.Fields)
                {
                    string path = key + "." + name;
                    if (name == "defaults" && !fieldValue.IsNull)
                    {
                        file.Layers[path] = MakeLayer(fieldValue, path, strict, warnings);
                    }
                    else if (name == "commands" && !fieldValue.IsNull)
                    {
                        Commands(fieldValue, path, strict, file.Layers, warnings);
                    }
                    else if (name == "stores" && key == "pi" && !fieldValue.IsNull)
                    {
                        if (strict)
                        {
                            string? error = Decode(fieldValue, path, ConfigSchema.CheckPiStores);
                            if (error is not null)
                            {
                                throw new ConfigParseException(error);
                            }
                        }
                        if (fieldValue.Kind == CfgKind.Array)
                        {
                            for (int index = 0; index < fieldValue.Items.Count; index++)
                            {
                                WarnUnknownFields(fieldValue.Items[index], ConfigSchema.PiStoreFields, $"{path}[{index}]", warnings);
                            }
                        }
                    }
                    else if (fieldValue.IsNull && name is "defaults" or "commands" or "stores")
                    {
                    }
                    else
                    {
                        warnings.Add("Unknown ccusage config key: " + path);
                    }
                }
            }
            else if (key is "defaults" or "commands")
            {
            }
            else if (child.IsNull && ConfigAgents.IsBuiltIn(key))
            {
            }
            else
            {
                warnings.Add("Unknown ccusage config key: " + key);
            }
        }
        return file;
    }

    private static CfgValue Object(CfgValue value, string path) =>
        value.IsObject ? value : throw new ConfigParseException(path + ": expected an object");

    // Port of layers.rs: commands
    private static void Commands(
        CfgValue value, string path, bool strict, SortedDictionary<string, Layer> layers, List<string> warnings)
    {
        var fields = OptionObject(value, path, strict, warnings);
        if (fields is null)
        {
            return;
        }
        foreach (var (name, child) in fields.Fields)
        {
            string childPath = path + "." + name;
            bool known = name is "daily" or "weekly" or "monthly" or "session" or "blocks" or "statusline";
            if (!known)
            {
                int split = name.IndexOfAny([' ', ':']);
                known = split >= 0
                    && ConfigAgents.IsBuiltIn(name[..split])
                    && ConfigAgents.Accepts(name[..split], name[(split + 1)..]);
            }
            if (!known)
            {
                warnings.Add("Unknown ccusage config key: " + childPath);
            }
            else if (!child.IsNull)
            {
                layers[childPath] = MakeLayer(child, childPath, strict, warnings);
            }
        }
    }

    // Port of layers.rs: layer
    private static Layer MakeLayer(CfgValue value, string path, bool strict, List<string> warnings)
    {
        var fields = OptionObject(value, path, strict, warnings);
        if (fields is null)
        {
            return new Layer();
        }
        var retained = value.Clone();
        string? dateError = null;
        if (!strict)
        {
            foreach (string field in new[] { "since", "until" })
            {
                if (retained.Fields.TryGetValue(field, out var dateValue))
                {
                    string? error = Decode(dateValue, $"{path}.{field}",
                        c => ConfigSchema.CheckValue(FieldType.DateBound, c));
                    if (error is not null)
                    {
                        dateError ??= error;
                        warnings.Add("Invalid ccusage config field: " + error);
                        retained.Fields.Remove(field);
                    }
                }
            }
        }
        if (retained.Fields.TryGetValue("all", out var all))
        {
            string? error = Decode(all, path + ".all", c => ConfigSchema.CheckValue(FieldType.Bool, c));
            if (error is not null)
            {
                if (strict)
                {
                    throw new ConfigParseException(error);
                }
                warnings.Add("Invalid ccusage config field: " + error);
            }
        }
        DecodeOptions(ConfigSchema.SharedOptions, "SharedOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.DailySpecificOptions, "DailySpecificOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.WeeklySpecificOptions, "WeeklySpecificOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.BlocksSpecificOptions, "BlocksSpecificOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.StatuslineSpecificOptions, "StatuslineSpecificOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.ClaudeOptions, "ClaudeOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.CodexOptions, "CodexOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.PiOptions, "PiOptions", retained, path, strict, warnings);
        DecodeOptions(ConfigSchema.OpenClawOptions, "OpenClawOptions", retained, path, strict, warnings);
        WarnUnknownLayerFields(fields, path, warnings);
        return new Layer { DateError = dateError, Retained = retained };
    }

    // Port of layers.rs: option_object
    private static CfgValue? OptionObject(CfgValue value, string path, bool strict, List<string> warnings)
    {
        if (value.IsObject)
        {
            return value;
        }
        string error = path + ": expected an object";
        if (strict)
        {
            throw new ConfigParseException(error);
        }
        warnings.Add("Invalid ccusage config field: " + error);
        return null;
    }

    // Port of layers.rs: decode_options
    private static void DecodeOptions(
        FieldSpec[] spec, string name, CfgValue retained, string path, bool strict, List<string> warnings)
    {
        while (true)
        {
            string? error = Decode(retained, path, c => ConfigSchema.CheckStruct(spec, c, name));
            if (error is null)
            {
                return;
            }
            if (strict)
            {
                throw new ConfigParseException(error);
            }
            if (!PruneInvalid(retained, c => ConfigSchema.CheckStruct(spec, c, name) is not null))
            {
                throw new ConfigParseException(error);
            }
            warnings.Add("Invalid ccusage config field: " + error);
        }
    }

    // Port of layers.rs: prune_invalid
    private static bool PruneInvalid(CfgValue value, Func<CfgValue, bool> rejects)
    {
        if (!value.IsObject)
        {
            return false;
        }
        string? invalid = null;
        foreach (var (key, child) in value.Fields)
        {
            if (rejects(SingleField(key, child)))
            {
                invalid = key;
                break;
            }
        }
        if (invalid is null)
        {
            return false;
        }
        string captured = invalid;
        if (PruneInvalid(value.Fields[captured], c => rejects(SingleField(captured, c))))
        {
            return true;
        }
        value.Fields.Remove(captured);
        return true;
    }

    // Port of layers.rs: decode (error text only; null = decodes fine)
    public static string? Decode(CfgValue value, string path, Func<CfgValue, string?> check)
    {
        string? error = check(value);
        if (error is null)
        {
            return null;
        }
        string failing = FailingPath(value, path, c => check(c) is not null);
        return failing + ": " + error;
    }

    private static CfgValue SingleField(string key, CfgValue value)
    {
        var obj = CfgValue.NewObject();
        obj.Fields[key] = value;
        return obj;
    }

    // Port of layers.rs: failing_path
    private static string FailingPath(CfgValue value, string path, Func<CfgValue, bool> rejects)
    {
        if (value.IsObject)
        {
            if (rejects(CfgValue.NewObject()))
            {
                return path;
            }
            foreach (var (key, child) in value.Fields)
            {
                string captured = key;
                if (rejects(SingleField(captured, child)))
                {
                    return FailingPath(child, path + "." + key, c => rejects(SingleField(captured, c)));
                }
            }
        }
        if (value.Kind == CfgKind.Array)
        {
            for (int index = 0; index < value.Items.Count; index++)
            {
                var child = value.Items[index];
                if (rejects(CfgValue.NewArray([child])))
                {
                    return FailingPath(child, $"{path}[{index}]", c => rejects(CfgValue.NewArray([c])));
                }
            }
        }
        return path;
    }

    // Port of layers.rs: warn_unknown_layer_fields
    private static void WarnUnknownLayerFields(CfgValue fields, string path, List<string> warnings)
    {
        var known = ConfigSchema.ConfigPricingOverride.Select(field => field.Name).ToArray();
        foreach (var (key, value) in fields.Fields)
        {
            if (key == "pricingOverrides")
            {
                if (value.IsObject)
                {
                    foreach (var (model, overrideFields) in value.Fields)
                    {
                        WarnUnknownFields(overrideFields, known, $"{path}.{key}.{model}", warnings);
                    }
                }
            }
            else if (!ConfigSchema.LayerFieldNames.Contains(key))
            {
                warnings.Add($"Unknown ccusage config key: {path}.{key}");
            }
        }
    }

    // Port of layers.rs: warn_unknown_fields
    private static void WarnUnknownFields(CfgValue value, string[] known, string path, List<string> warnings)
    {
        if (value.IsObject)
        {
            foreach (string key in value.Fields.Keys)
            {
                if (Array.IndexOf(known, key) < 0)
                {
                    warnings.Add($"Unknown ccusage config key: {path}.{key}");
                }
            }
        }
    }
}
