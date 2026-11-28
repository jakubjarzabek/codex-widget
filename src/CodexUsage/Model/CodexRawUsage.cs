namespace CodexUsage.Model;

// Port of types.rs: CodexRawUsage
internal record struct CodexRawUsage
{
    public ulong InputTokens;
    public ulong CachedInputTokens;
    public ulong CacheCreationTokens;
    public ulong OutputTokens;
    public ulong ReasoningOutputTokens;
    public ulong TotalTokens;

    // Port of types.rs: CodexRawUsage::is_empty
    public readonly bool IsEmpty =>
        InputTokens == 0 && CachedInputTokens == 0 && CacheCreationTokens == 0
        && OutputTokens == 0 && ReasoningOutputTokens == 0;
}

internal enum CodexUsageCandidateKind { Missing, Malformed, Decoded }

// Port of types.rs: CodexUsageCandidate (default == Missing)
internal readonly record struct CodexUsageCandidate
{
    private readonly CodexUsageCandidateKind _kind;
    private readonly CodexRawUsage _usage;

    private CodexUsageCandidate(CodexUsageCandidateKind kind, CodexRawUsage usage)
    {
        _kind = kind;
        _usage = usage;
    }

    public static CodexUsageCandidate Missing => default;
    public static CodexUsageCandidate Malformed => new(CodexUsageCandidateKind.Malformed, default);
    public static CodexUsageCandidate FromDecoded(CodexRawUsage usage) => new(CodexUsageCandidateKind.Decoded, usage);

    public CodexUsageCandidateKind Kind => _kind;

    // Port of types.rs: CodexUsageCandidate::decoded
    public CodexRawUsage? Decoded() => _kind == CodexUsageCandidateKind.Decoded ? _usage : null;
}
