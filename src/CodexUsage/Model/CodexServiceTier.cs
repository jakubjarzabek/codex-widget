namespace CodexUsage.Model;

// Port of types.rs: CodexServiceTier
public enum CodexServiceTier
{
    Standard,
    Fast,
    Flex,
    Ultrafast,
}

public static class CodexServiceTiers
{
    // Port of types.rs: CodexServiceTier::from_codex_name
    // Codex Desktop writes "standard" and the CLI writes "default" for the same tier.
    public static CodexServiceTier? FromCodexName(string name) => name switch
    {
        "default" or "standard" => CodexServiceTier.Standard,
        "fast" or "priority" => CodexServiceTier.Fast,
        "flex" => CodexServiceTier.Flex,
        "ultrafast" => CodexServiceTier.Ultrafast,
        _ => null,
    };

    // Port of types.rs: merge_codex_service_tiers
    public static CodexServiceTier? Merge(CodexServiceTier? current, CodexServiceTier? incoming)
    {
        if (current == CodexServiceTier.Standard || incoming == CodexServiceTier.Standard) return CodexServiceTier.Standard;
        if (current == CodexServiceTier.Ultrafast || incoming == CodexServiceTier.Ultrafast) return CodexServiceTier.Ultrafast;
        if (current == CodexServiceTier.Fast || incoming == CodexServiceTier.Fast) return CodexServiceTier.Fast;
        if (current == CodexServiceTier.Flex || incoming == CodexServiceTier.Flex) return CodexServiceTier.Flex;
        return null;
    }

    // Port of types/bucket.rs: CodexServiceTier::index
    public static int Index(CodexServiceTier tier) => tier switch
    {
        CodexServiceTier.Standard => 0,
        CodexServiceTier.Fast => 1,
        CodexServiceTier.Flex => 2,
        CodexServiceTier.Ultrafast => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(tier)),
    };
}
