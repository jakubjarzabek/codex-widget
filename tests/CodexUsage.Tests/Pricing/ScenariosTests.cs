using System.Globalization;
using CodexUsage.Pricing;
using PricingRate = CodexUsage.Pricing.Pricing;
using static CodexUsage.Tests.Pricing.PricingTestSupport;

namespace CodexUsage.Tests.Pricing;

// Port of pricing/tests/scenarios.rs: data-driven resolver scenarios from embedded-cases.tsv.
public class ScenariosTests
{
    private static readonly string CasesPath = Path.Combine(AppContext.BaseDirectory, "Data", "embedded-cases.tsv");

    [Fact]
    public void ResolverScenariosOnTheEmbeddedTables()
    {
        var (passed, skipped) = CheckCases(PricingMap.LoadEmbedded(), File.ReadAllText(CasesPath));
        // All 145 cases pass, including the 16 that configure user pricing overrides.
        Assert.Empty(skipped);
        Assert.Equal(145, passed);
    }

    internal static (int Passed, List<string> Skipped) CheckCases(PricingMap baseMap, string cases)
    {
        int passed = 0;
        var skipped = new List<string>();
        foreach (string line in cases.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            string[] fields = line.Split('|');
            if (fields.Length < 7 || fields.Length > 8)
            {
                throw new InvalidOperationException("invalid resolver case " + line);
            }
            string @case = fields[0], label = fields[1], candidatesText = fields[2], expectedText = fields[3], stepText = fields[4], key = fields[5], overrides = fields[6];
            BillingRoute? route = (fields.Length > 7 ? fields[7] : "") switch
            {
                "" => null,
                "direct" => BillingRoute.Direct("deepseek"),
                "foreign" => BillingRoute.Foreign,
                var other => throw new InvalidOperationException(line + ": unknown billing route " + other),
            };
            string name = @case + " " + label;
            var candidates = candidatesText.Split(',').Select(entry =>
            {
                int colon = entry.IndexOf(':');
                MatchKind kind = entry.Substring(0, colon) switch
                {
                    "S" => MatchKind.StrictExact,
                    "E" => MatchKind.Exact,
                    "F" => MatchKind.Fuzzy,
                    "B" => MatchKind.Fallback,
                    var other => throw new InvalidOperationException(name + ": unknown candidate kind " + other),
                };
                return (entry.Substring(colon + 1), kind);
            }).ToList();
            HitKind step = stepText switch
            {
                "S1" => HitKind.ReportedOverride,
                "S2" => HitKind.AuthoritativeIdentity,
                "S3" => HitKind.AuthoritativeSuffix,
                "S4" => HitKind.ModelsDevIdentity,
                "S5" => HitKind.AuthoritativeFuzzy,
                "S6" => HitKind.ModelsDevFuzzy,
                _ => throw new InvalidOperationException(name + ": unknown resolution step " + stepText),
            };
            PricingMap map = baseMap;
            var overrideItems = overrides.Split(',').Where(entry => entry.Length > 0).Select(entry =>
            {
                int colon = entry.IndexOf(':');
                string[] rates = entry.Substring(colon + 1).Split('/');
                double? Rate(string value) => value.Length > 0 ? double.Parse(value, CultureInfo.InvariantCulture) / 1e6 : null;
                return (entry.Substring(0, colon), new PricingOverride { InputCostPerToken = Rate(rates[0]), OutputCostPerToken = Rate(rates[1]) });
            }).ToArray();
            if (overrideItems.Length > 0)
            {
                map = baseMap.WithOverrides(overrideItems);
            }
            var found = map.Explain(label, candidates) ?? throw new Xunit.Sdk.XunitException(name + ": unpriced");
            Assert.Equal((step, key), (found.Step, found.RowKey));

            string expected = expectedText;
            ulong? limit = null;
            int plus = expected.IndexOf('+');
            if (plus >= 0)
            {
                limit = ulong.Parse(expected.Substring(plus + 1), CultureInfo.InvariantCulture);
                expected = expected.Substring(0, plus);
                Assert.Equal(limit, map.ResolveContextLimit(label, MatchKind.Fuzzy, () => null));
            }
            string[] instants = @case.StartsWith("087-", StringComparison.Ordinal) || @case.StartsWith("088-", StringComparison.Ordinal)
                ? ["2026-11-17T10:00:00Z", "2026-11-17T03:00:00Z"]
                : ["2026-11-17T10:00:00Z"];
            foreach (string instant in instants)
            {
                long timestamp = Timestamp(instant);
                (string Model, PricingRate Rates)? resolved = route is { } r
                    ? map.ResolveOnRouteAt(label, candidates, r, timestamp)
                    : map.ResolveAt(label, candidates, timestamp);
                int colon = expected.IndexOf(':');
                if (colon >= 0)
                {
                    string shape = expected.Substring(0, colon);
                    string cost = expected.Substring(colon + 1);
                    (ulong input, ulong output, ulong read, ulong create) = shape switch
                    {
                        "L" => (300_000UL, 1_000UL, 0UL, 0UL),
                        "a" => (1_000UL, 1_000UL, 1_000UL, 1_000UL),
                        "o" => (0UL, 1_000UL, 0UL, 0UL),
                        "w" => (0UL, 0UL, 0UL, 1_000UL),
                        _ => throw new InvalidOperationException(name + ": unknown token shape " + shape),
                    };
                    PricingRate rates = resolved!.Value.Rates;
                    AssertClose(RequestCost(rates, input, output, read, create), cost, name);
                }
                else
                {
                    PricingRate rates = resolved!.Value.Rates;
                    string[] parts = expected.Split('/');
                    AssertClose(rates.Input * 1e6, parts[0], name);
                    AssertClose(rates.Output * 1e6, parts[1], name);
                    if (parts.Length > 2)
                    {
                        AssertClose(rates.CacheRead!.Value * 1e6, parts[2], name);
                    }
                }
            }
            passed++;
        }
        return (passed, skipped);
    }

    private static void AssertClose(double actual, string expected, string name)
    {
        double want = double.Parse(expected, CultureInfo.InvariantCulture);
        Assert.True(Math.Abs(actual - want) < 1e-10, name + ": expected " + expected + ", got " + actual.ToString("R", CultureInfo.InvariantCulture));
    }
}
