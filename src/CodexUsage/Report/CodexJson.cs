using CodexUsage.Common;
using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Speed;

namespace CodexUsage.Report;

// Port of report.rs (report_from_groups) and report/json.rs
internal static class CodexJson
{
    // Port of report.rs: report_from_groups + print_json_or_jq (jq = None, no_cost = false):
    // the complete stdout text including the trailing newline.
    public static string RenderReport(
        SortedDictionary<string, CodexGroup> groups,
        ReportKind kind,
        PricingMap? pricing,
        CodexSpeedPolicy speed,
        CostMode mode = CostMode.Auto) =>
        JsonOutput.ToPrettyOutput(ReportFromGroups(groups, kind, pricing, speed, mode));

    // Port of report.rs: report_from_groups
    public static JsonValue ReportFromGroups(
        SortedDictionary<string, CodexGroup> groups,
        ReportKind kind,
        PricingMap? pricing,
        CodexSpeedPolicy speed,
        CostMode mode = CostMode.Auto)
    {
        PricingMap? effective = mode != CostMode.Display ? pricing : null;
        var rows = new JsonArray(groups.Select(entry =>
            GroupJson(entry.Key, entry.Value, kind, effective, speed, mode)));
        JsonValue totals = TotalsJson(groups.Values, effective, speed);
        if (mode != CostMode.Display)
        {
            JsonOutput.AttachUnpricedModels(totals, CodexCost.CodexMissingPricingModels(groups, effective));
            JsonOutput.AttachEstimatedModels(totals, CodexCost.CodexEstimatedModels(groups, effective));
        }
        var report = new JsonObject();
        report[RowsKey(kind)] = rows;
        report["totals"] = totals;
        return report;
    }

    // Port of json.rs: rows_key (Weekly/Session are out of scope)
    public static string RowsKey(ReportKind kind) => kind switch
    {
        ReportKind.Daily or ReportKind.Today => "daily",
        ReportKind.Monthly => "monthly",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // Port of json.rs: period_key
    public static string PeriodKey(ReportKind kind) => kind switch
    {
        ReportKind.Daily or ReportKind.Today => "date",
        ReportKind.Monthly => "month",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // Port of json.rs: group_json
    public static JsonValue GroupJson(
        string period,
        CodexGroup group,
        ReportKind kind,
        PricingMap? pricing,
        CodexSpeedPolicy speed,
        CostMode mode)
    {
        PricingMap? effective = mode != CostMode.Display ? pricing : null;
        double cost = CodexCost.CalculateGroupCost(group, effective, speed);
        ulong inputTokens = CodexCost.NonCachedInputTokens(
            group.InputTokens, group.CachedInputTokens, group.CacheCreationTokens);
        var models = new JsonObject();
        foreach (var (model, usage) in group.Models)
        {
            JsonValue value = ModelUsageJson(usage);
            if (mode != CostMode.Display && CodexCost.CodexModelMissingPricing(model, usage, effective))
            {
                value["missingPricing"] = JsonValue.Of(true);
            }
            if (mode != CostMode.Display && CodexCost.CodexModelEstimated(model, effective))
            {
                value["estimatedPricing"] = JsonValue.Of(true);
            }
            models[model] = value;
        }
        var row = new JsonObject();
        row[PeriodKey(kind)] = JsonValue.Of(period);
        row["inputTokens"] = JsonValue.Of(inputTokens);
        row["cacheCreationTokens"] = JsonValue.Of(group.CacheCreationTokens);
        row["cacheReadTokens"] = JsonValue.Of(group.CachedInputTokens);
        row["outputTokens"] = JsonValue.Of(group.OutputTokens);
        row["reasoningOutputTokens"] = JsonValue.Of(group.ReasoningOutputTokens);
        row["totalTokens"] = JsonValue.Of(group.TotalTokens);
        row["costUSD"] = JsonOutput.JsonFloat(cost);
        row["models"] = models;
        return row;
    }

    // Port of json.rs: model_usage_json
    public static JsonValue ModelUsageJson(CodexModelUsage usage)
    {
        var value = new JsonObject();
        value["inputTokens"] = JsonValue.Of(CodexCost.NonCachedInputTokens(
            usage.Usage.InputTokens, usage.Usage.CachedInputTokens, usage.Usage.CacheCreationTokens));
        value["cacheCreationTokens"] = JsonValue.Of(usage.Usage.CacheCreationTokens);
        value["cacheReadTokens"] = JsonValue.Of(usage.Usage.CachedInputTokens);
        value["outputTokens"] = JsonValue.Of(usage.Usage.OutputTokens);
        value["reasoningOutputTokens"] = JsonValue.Of(usage.ReasoningOutputTokens);
        value["totalTokens"] = JsonValue.Of(usage.TotalTokens);
        value["isFallback"] = JsonValue.Of(usage.IsFallback);
        return value;
    }

    // Port of json.rs: totals_json
    public static JsonValue TotalsJson(IEnumerable<CodexGroup> groups, PricingMap? pricing, CodexSpeedPolicy speed)
    {
        ulong input = 0, cached = 0, creation = 0, output = 0, reasoning = 0, total = 0;
        double cost = 0.0;
        foreach (CodexGroup group in groups)
        {
            input = Sat.Add(input, CodexCost.NonCachedInputTokens(
                group.InputTokens, group.CachedInputTokens, group.CacheCreationTokens));
            cached = Sat.Add(cached, group.CachedInputTokens);
            creation = Sat.Add(creation, group.CacheCreationTokens);
            output = Sat.Add(output, group.OutputTokens);
            reasoning = Sat.Add(reasoning, group.ReasoningOutputTokens);
            total = Sat.Add(total, group.TotalTokens);
            cost += CodexCost.CalculateGroupCost(group, pricing, speed);
        }
        var value = new JsonObject();
        value["inputTokens"] = JsonValue.Of(input);
        value["cacheCreationTokens"] = JsonValue.Of(creation);
        value["cacheReadTokens"] = JsonValue.Of(cached);
        value["outputTokens"] = JsonValue.Of(output);
        value["reasoningOutputTokens"] = JsonValue.Of(reasoning);
        value["totalTokens"] = JsonValue.Of(total);
        value["costUSD"] = JsonOutput.JsonFloat(cost);
        return value;
    }
}
