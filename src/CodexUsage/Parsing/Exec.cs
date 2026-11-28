using CodexUsage.Common;
using CodexUsage.Model;

namespace CodexUsage.Parsing;

// Port of parser/exec.rs
internal static class Exec
{
    // Port of exec.rs: add_codex_exec_event (the `location` diagnostics argument is dropped)
    public static void AddCodexExecEvent(
        string sessionId,
        CodexLogEntry value,
        Func<long> fallbackTimestamp,
        ref string? currentModel,
        ref bool currentModelIsFallback,
        Action<CodexTokenUsageEvent> visit)
    {
        var headless = UsageNormalize.NormalizeHeadlessCodexUsage(value);
        if (headless.IsErr || headless.Usage is not { } rawUsage)
        {
            return;
        }
        var parsedModel = ModelResolve.CodexModelFromResult(value);
        VisitCodexExecUsageEvent(
            sessionId,
            rawUsage,
            parsedModel,
            CodexTimestamps.CodexTimestampFromResult(value) ?? fallbackTimestamp(),
            ref currentModel,
            ref currentModelIsFallback,
            visit);
    }

    // Port of exec.rs: visit_codex_exec_usage_event
    private static void VisitCodexExecUsageEvent(
        string sessionId,
        CodexRawUsage rawUsage,
        string? parsedModel,
        long timestamp,
        ref string? currentModel,
        ref bool currentModelIsFallback,
        Action<CodexTokenUsageEvent> visit)
    {
        rawUsage = UsageNormalize.NormalizeCodexRawUsage(rawUsage);
        var (model, isFallbackModel) = ModelResolve.ResolveCodexUsageModel(
            parsedModel,
            timestamp,
            ref currentModel,
            ref currentModelIsFallback);
        visit(new CodexTokenUsageEvent
        {
            SessionId = sessionId,
            ResponseId = null,
            RecordResponseId = null,
            Timestamp = timestamp,
            LastActivity = DateUtils.FormatRfc3339Millis(timestamp),
            Model = model,
            InputTokens = rawUsage.InputTokens,
            CachedInputTokens = rawUsage.CachedInputTokens,
            CacheCreationTokens = rawUsage.CacheCreationTokens,
            OutputTokens = rawUsage.OutputTokens,
            ReasoningOutputTokens = rawUsage.ReasoningOutputTokens,
            TotalTokens = rawUsage.TotalTokens,
            IsFallbackModel = isFallbackModel,
            ServiceTier = null,
        });
    }
}
