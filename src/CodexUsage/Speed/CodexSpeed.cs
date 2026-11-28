using System.Text;
using CodexUsage.Model;
using Tomlyn;
using Tomlyn.Model;

namespace CodexUsage.Speed;

// Port of speed.rs: CodexSpeedPolicy
public readonly record struct CodexSpeedPolicy(CodexServiceTier? Forced)
{
    public static CodexSpeedPolicy Auto => new(null);
    public bool IsAuto => Forced is null;
}

// Port of speed.rs: speed resolution and config.toml service tier lookup.
internal static class CodexSpeed
{
    // Port of speed.rs: resolve_codex_speed
    public static CodexSpeedPolicy ResolveCodexSpeed(SpeedOption requested) => requested switch
    {
        SpeedOption.Auto => CodexSpeedPolicy.Auto,
        SpeedOption.Standard => new CodexSpeedPolicy(CodexServiceTier.Standard),
        SpeedOption.Fast => new CodexSpeedPolicy(CodexServiceTier.Fast),
        SpeedOption.Flex => new CodexSpeedPolicy(CodexServiceTier.Flex),
        _ => throw new ArgumentOutOfRangeException(nameof(requested)),
    };

    // Port of speed.rs: configured_tier
    public static CodexServiceTier? ConfiguredTier(string home)
    {
        string content;
        try
        {
            // Strict UTF-8, like Rust fs::read_to_string: invalid bytes are an error, not replaced.
            var bytes = File.ReadAllBytes(Path.Combine(home, "config.toml"));
            content = new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (Exception)
        {
            return null;
        }
        return CodexConfigServiceTier(content);
    }

    // Port of speed.rs: codex_config_service_tier
    internal static CodexServiceTier? CodexConfigServiceTier(string content)
    {
        TomlTable config;
        try
        {
            // Invalid TOML throws TomlException; Rust `content.parse::<toml::Table>().ok()?` maps that to None.
            config = TomlSerializer.Deserialize<TomlTable>(content) ?? throw new TomlException("empty");
        }
        catch (TomlException)
        {
            return null;
        }

        // Rust: config.get("profile").and_then(as_str).and_then(|name| profiles.get(name)?.get("service_tier"))
        // The `?` chain yields None (not an error) when profiles / profile entry / service_tier is absent,
        // so the top-level service_tier is used instead.
        object? profileTier = null;
        if (config.TryGetValue("profile", out var profileValue) && profileValue is string name)
        {
            if (config.TryGetValue("profiles", out var profilesValue)
                && profilesValue is TomlTable profiles
                && profiles.TryGetValue(name, out var profileEntry)
                && profileEntry is TomlTable profile
                && profile.TryGetValue("service_tier", out var serviceTier))
            {
                profileTier = serviceTier;
            }
        }

        // Rust: profile_tier.or_else(|| config.get("service_tier"))?.as_str()?
        object? chosen = profileTier ?? (config.TryGetValue("service_tier", out var topLevel) ? topLevel : null);
        if (chosen is not string tierName)
        {
            return null;
        }
        return CodexServiceTiers.FromCodexName(tierName);
    }
}
