using CodexUsage.Model;
using CodexUsage.Pricing;
using CodexUsage.Report;
using CodexUsage.Speed;

namespace CodexUsage.Tests.Report;

// Port of adapters/codex/src/report/tests.rs. These need PricingMap.FindHandle and will throw
// NotImplementedException until the pricing agent lands it.
public class CodexReportTests
{
    private static CodexModelUsage Usage(ulong input, ulong output, ulong total)
    {
        var usage = CodexModelUsage.FromBuckets(
            new CodexUsageBucket { InputTokens = input, OutputTokens = output }, default);
        usage.TotalTokens = total;
        return usage;
    }

    private static SortedDictionary<string, CodexGroup> Groups(string model, CodexModelUsage usage)
    {
        var group = new CodexGroup { InputTokens = 100, OutputTokens = 5, TotalTokens = 105 };
        group.Models[model] = usage;
        return new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal) { ["2026-08-20"] = group };
    }

    private static CodexSpeedPolicy Standard => new(CodexServiceTier.Standard);

    [Fact]
    public void ReportTotalsListUnpricedCodexModelsOnlyWhenPresent()
    {
        var groups = Groups("gpt-unknown-preview", Usage(100, 5, 105));
        JsonValue report = CodexJson.ReportFromGroups(groups, ReportKind.Daily, new PricingMap(), Standard, CostMode.Calculate);
        Assert.Equal("gpt-unknown-preview", report["totals"]["unpricedModels"][0].AsStr());
        Assert.True(((JsonBool)report["daily"][0]["models"]["gpt-unknown-preview"]["missingPricing"]).Value);
    }

    [Fact]
    public void DisplayModeIgnoresEvenSuppliedPricingAndOmitsPriceMetadata()
    {
        var groups = Groups("gpt-unknown-preview", Usage(100, 0, 100));
        JsonValue report = CodexJson.ReportFromGroups(groups, ReportKind.Daily, new PricingMap(), Standard, CostMode.Display);
        Assert.IsType<JsonNull>(report["totals"]["unpricedModels"]);
        Assert.Equal(0.0, report["totals"]["costUSD"].AsF64());
        Assert.Equal(0.0, report["daily"][0]["costUSD"].AsF64());
        Assert.IsType<JsonNull>(report["daily"][0]["models"]["gpt-unknown-preview"]["missingPricing"]);
    }

    [Fact]
    public void FocusedReportMarksAFreeVendorModelBilledThroughAPaidHostAsEstimated()
    {
        PricingMap pricing = PricingMap.LoadEmbedded();
        var group = new CodexGroup { InputTokens = 200, OutputTokens = 10, TotalTokens = 210 };
        group.Models["kyma/glm-4.7-flash"] = Usage(100, 5, 105);
        group.Models["gpt-5.5"] = Usage(100, 5, 105);
        var groups = new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal) { ["2026-08-20"] = group };

        JsonValue report = CodexJson.ReportFromGroups(groups, ReportKind.Daily, pricing, Standard, CostMode.Calculate);
        JsonValue models = report["daily"][0]["models"];
        Assert.True(((JsonBool)models["kyma/glm-4.7-flash"]["estimatedPricing"]).Value);
        Assert.IsType<JsonNull>(models["gpt-5.5"]["estimatedPricing"]);
        Assert.Equal("kyma/glm-4.7-flash", report["totals"]["estimatedModels"][0].AsStr());

        JsonValue display = CodexJson.ReportFromGroups(groups, ReportKind.Daily, pricing, Standard, CostMode.Display);
        Assert.IsType<JsonNull>(display["totals"]["estimatedModels"]);
        Assert.IsType<JsonNull>(display["daily"][0]["models"]["kyma/glm-4.7-flash"]["estimatedPricing"]);
    }

    [Fact]
    public void EmptyGroupsRenderEmptyRowsAndZeroTotals()
    {
        string text = CodexJson.RenderReport(new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal),
            ReportKind.Monthly, null, CodexSpeedPolicy.Auto);
        Assert.Equal("{\n  \"monthly\": [],\n  \"totals\": {\n    \"cacheCreationTokens\": 0,\n    \"cacheReadTokens\": 0,\n"
            + "    \"costUSD\": 0,\n    \"inputTokens\": 0,\n    \"outputTokens\": 0,\n    \"reasoningOutputTokens\": 0,\n"
            + "    \"totalTokens\": 0\n  }\n}\n", text);
    }

    [Fact]
    public void StatuslineTodayAddsScope()
    {
        string text = StatuslineToday.Render(new SortedDictionary<string, CodexGroup>(StringComparer.Ordinal), null, CodexSpeedPolicy.Auto);
        Assert.Contains("\"scope\": \"today\"", text);
        Assert.DoesNotContain("daily", text);
    }
}
