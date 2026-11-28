using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Speed;

namespace CodexUsage.Report;

// Port of statusline.rs: summarize (post-load part) + print_json_or_jq
internal static class StatuslineToday
{
    // Port of statusline.rs: summarize. `groups` are the already-loaded daily groups
    // (since = until = today for scope "today"). `scope` is "today" (default), "range" or "session".
    public static JsonValue Summarize(
        SortedDictionary<string, CodexGroup> groups,
        PricingMap? pricing,
        CodexSpeedPolicy speed,
        string scope = "today",
        string? sessionId = null,
        CostMode mode = CostMode.Auto)
    {
        JsonValue output = CodexJson.ReportFromGroups(groups, ReportKind.Daily, pricing, speed, mode)["totals"];
        output["scope"] = JsonValue.Of(scope);
        if (sessionId is not null)
        {
            output["sessionId"] = JsonValue.Of(sessionId);
        }
        return output;
    }

    // Port of statusline.rs: run_statusline JSON path -> stdout text including the trailing newline.
    public static string Render(
        SortedDictionary<string, CodexGroup> groups,
        PricingMap? pricing,
        CodexSpeedPolicy speed,
        string scope = "today",
        string? sessionId = null,
        CostMode mode = CostMode.Auto) =>
        JsonOutput.ToPrettyOutput(Summarize(groups, pricing, speed, scope, sessionId, mode));
}
