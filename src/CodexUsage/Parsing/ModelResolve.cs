using CodexUsage.Common;

namespace CodexUsage.Parsing;

// Port of parser/model.rs
internal static class ModelResolve
{
    internal const string CODEX_AUTO_REVIEW_MODEL = "codex-auto-review";
    internal const string CODEX_AUTO_REVIEW_DEFAULT_MODEL = "gpt-5";

    // Port of model.rs: CodexAutoReviewFallback
    internal readonly record struct CodexAutoReviewFallback((int Year, uint Month, uint Day) ReleasedOn, string Model);

    // NOTE(2026-09-17, #1753): The server can reroute `codex-auto-review` without a public model release. The rollout omits the resolved model, so a new timeline entry needs routing evidence.
    internal static readonly CodexAutoReviewFallback[] CODEX_AUTO_REVIEW_FALLBACKS =
    {
        new((2026, 7, 30), "gpt-5.6-luna"),
        new((2026, 3, 5), "gpt-5.4"),
        new((2026, 2, 5), "gpt-5.3-codex"),
        new((2025, 12, 11), "gpt-5.2-codex"),
        new((2025, 11, 13), "gpt-5.1-codex"),
        new((2025, 9, 15), "gpt-5-codex"),
        new((2025, 8, 7), CODEX_AUTO_REVIEW_DEFAULT_MODEL),
    };

    // Port of model.rs: resolve_codex_usage_model
    public static (string Model, bool IsFallback) ResolveCodexUsageModel(
        string? parsedModel,
        long timestamp,
        ref string? currentModel,
        ref bool currentModelIsFallback)
    {
        if (parsedModel is not null)
        {
            currentModel = parsedModel;
            currentModelIsFallback = false;
        }
        if (currentModel is null)
        {
            // get_or_insert_with
            currentModelIsFallback = true;
            currentModel = "gpt-5";
        }
        var fallback = CodexLogModelFallback(currentModel, timestamp);
        return fallback is not null
            ? (fallback, true)
            : (currentModel, currentModelIsFallback);
    }

    // Port of model.rs: codex_log_model_fallback
    internal static string? CodexLogModelFallback(string model, long timestamp)
    {
        if (model != CODEX_AUTO_REVIEW_MODEL)
        {
            return null;
        }
        var parts = DateUtils.UtcPartsOf(timestamp);
        var date = (parts.Year, parts.Month, parts.Day);
        CodexAutoReviewFallback? routed = null;
        foreach (var fallback in CODEX_AUTO_REVIEW_FALLBACKS)
        {
            // filter(released_on <= date).max_by_key(released_on); max_by_key returns the last maximum
            if (Compare(fallback.ReleasedOn, date) <= 0
                && (routed is null || Compare(fallback.ReleasedOn, routed.Value.ReleasedOn) >= 0))
            {
                routed = fallback;
            }
        }
        return routed?.Model ?? CODEX_AUTO_REVIEW_DEFAULT_MODEL;
    }

    private static int Compare((int Year, uint Month, uint Day) a, (int Year, uint Month, uint Day) b)
    {
        int c = a.Year.CompareTo(b.Year);
        if (c != 0) return c;
        c = a.Month.CompareTo(b.Month);
        return c != 0 ? c : a.Day.CompareTo(b.Day);
    }

    // Port of model.rs: codex_model_from_payload
    public static string? CodexModelFromPayload(CodexPayload value) =>
        CodexModelFromParts(value.Model, value.ModelName, value.Metadata);

    // Port of model.rs: codex_model_from_info
    public static string? CodexModelFromInfo(CodexInfo value) =>
        CodexModelFromParts(value.Model, value.ModelName, value.Metadata);

    // Port of model.rs: codex_model_from_result
    public static string? CodexModelFromResult(CodexLogEntry value) =>
        CodexModelFromEntry(value)
        ?? (value.Data is { } data ? CodexModelFromResultFields(data) : null)
        ?? (value.Result is { } result ? CodexModelFromResultFields(result) : null)
        ?? (value.Response is { } response ? CodexModelFromResultFields(response) : null);

    // Port of model.rs: codex_model_from_result_fields
    private static string? CodexModelFromResultFields(CodexResultFields value) =>
        CodexModelFromParts(value.Model, value.ModelName, value.Metadata);

    // Port of model.rs: codex_model_from_entry
    private static string? CodexModelFromEntry(CodexLogEntry value) =>
        CodexModelFromParts(value.Model, value.ModelName, value.Metadata);

    // Port of model.rs: codex_model_from_parts
    private static string? CodexModelFromParts(string? model, string? modelName, CodexModelMetadata? metadata) =>
        NonEmptyCowString(model)
        ?? NonEmptyCowString(modelName)
        ?? (metadata is not null ? NonEmptyCowString(metadata.Model) : null);

    // Port of model.rs: non_empty_cow_string
    private static string? NonEmptyCowString(string? value)
    {
        if (value is null)
        {
            return null;
        }
        var text = Wire.RustTrim(value);
        return text.Length > 0 ? text : null;
    }
}
