using CodexUsage.Common;
using CodexUsage.Model;

namespace CodexUsage.Parsing;

// Port of parser.rs: CodexTokenCountUsage
internal readonly record struct CodexTokenCountUsage(
    CodexRawUsage? TotalUsage,
    bool CumulativeAdvanced,
    CodexRawUsage? Delta);

// Result<Option<CodexRawUsage>, ()> of normalize_headless_codex_usage
internal readonly record struct HeadlessUsageResult(bool IsErr, CodexRawUsage? Usage);

// Port of parser/usage.rs
internal static class UsageNormalize
{
    // Port of usage.rs: usage_from_result
    private static CodexUsageCandidate UsageFromResult(CodexLogEntry value) =>
        FirstDecodedUsage(
            value.Usage,
            value.Data?.Usage ?? CodexUsageCandidate.Missing,
            value.Result?.Usage ?? CodexUsageCandidate.Missing,
            value.Response?.Usage ?? CodexUsageCandidate.Missing);

    // Port of usage.rs: first_decoded_usage
    private static CodexUsageCandidate FirstDecodedUsage(params CodexUsageCandidate[] candidates)
    {
        bool malformed = false;
        foreach (var candidate in candidates)
        {
            switch (candidate.Kind)
            {
                case CodexUsageCandidateKind.Decoded:
                    return candidate;
                case CodexUsageCandidateKind.Malformed:
                    malformed = true;
                    break;
            }
        }
        return malformed ? CodexUsageCandidate.Malformed : CodexUsageCandidate.Missing;
    }

    // Port of usage.rs: normalize_headless_codex_usage
    public static HeadlessUsageResult NormalizeHeadlessCodexUsage(CodexLogEntry value) =>
        NormalizeHeadlessUsageCandidate(UsageFromResult(value));

    // Port of usage.rs: normalize_headless_usage_candidate
    private static HeadlessUsageResult NormalizeHeadlessUsageCandidate(CodexUsageCandidate candidate)
    {
        CodexRawUsage usage;
        switch (candidate.Kind)
        {
            case CodexUsageCandidateKind.Decoded:
                usage = NormalizeCodexRawUsage(candidate.Decoded()!.Value);
                break;
            case CodexUsageCandidateKind.Malformed:
                return new HeadlessUsageResult(true, null);
            default:
                return new HeadlessUsageResult(false, null);
        }
        if (usage.IsEmpty)
        {
            return new HeadlessUsageResult(false, null);
        }
        return new HeadlessUsageResult(false, usage);
    }

    // Port of usage.rs: malformed_token_count_field (the diagnostics text is dropped; only presence matters)
    public static bool MalformedTokenCountField(CodexInfo info) =>
        info.LastTokenUsage.Kind == CodexUsageCandidateKind.Malformed
        || info.TotalTokenUsage.Kind == CodexUsageCandidateKind.Malformed;

    // Port of usage.rs: subtract_codex_raw_usage
    internal static CodexRawUsage SubtractCodexRawUsage(CodexRawUsage current, CodexRawUsage? previous) =>
        NormalizeCodexRawUsage(new CodexRawUsage
        {
            InputTokens = Sat.Sub(current.InputTokens, previous?.InputTokens ?? 0),
            CachedInputTokens = Sat.Sub(current.CachedInputTokens, previous?.CachedInputTokens ?? 0),
            CacheCreationTokens = Sat.Sub(current.CacheCreationTokens, previous?.CacheCreationTokens ?? 0),
            OutputTokens = Sat.Sub(current.OutputTokens, previous?.OutputTokens ?? 0),
            ReasoningOutputTokens = Sat.Sub(current.ReasoningOutputTokens, previous?.ReasoningOutputTokens ?? 0),
            TotalTokens = Sat.Sub(current.TotalTokens, previous?.TotalTokens ?? 0),
        });

    // Port of usage.rs: codex_token_count_usage
    public static CodexTokenCountUsage CodexTokenCountUsage(CodexInfo? info, ref CodexRawUsage? previousTotals)
    {
        CodexRawUsage? totalUsage = info?.TotalTokenUsage.Decoded();
        // total_usage.is_none_or(|total| previous_totals != Some(total))
        bool cumulativeAdvanced = totalUsage is not { } total || previousTotals != total;
        CodexRawUsage? rawUsage;
        if (info?.LastTokenUsage.Decoded() is { } last && cumulativeAdvanced)
        {
            rawUsage = last;
        }
        else if (totalUsage is { } t)
        {
            rawUsage = SubtractCodexRawUsage(t, previousTotals);
        }
        else
        {
            rawUsage = null;
        }
        if (totalUsage is { } updated)
        {
            previousTotals = updated;
        }
        return new CodexTokenCountUsage(
            totalUsage,
            cumulativeAdvanced,
            rawUsage is { } r ? NormalizeCodexRawUsage(r) : null);
    }

    // Port of usage.rs: normalize_codex_raw_usage
    public static CodexRawUsage NormalizeCodexRawUsage(CodexRawUsage usage)
    {
        usage.CachedInputTokens = Math.Min(usage.CachedInputTokens, usage.InputTokens);
        usage.CacheCreationTokens = Math.Min(
            usage.CacheCreationTokens,
            Sat.Sub(usage.InputTokens, usage.CachedInputTokens));
        return usage;
    }
}
