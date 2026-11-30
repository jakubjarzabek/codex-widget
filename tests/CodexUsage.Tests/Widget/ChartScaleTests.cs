using System.Globalization;
using CodexWidget;

namespace CodexUsage.Tests.Widget;

public class ChartScaleTests
{
    public static IEnumerable<object[]> Cases()
    {
        foreach (double v in new[] { 0.0034, 0.95, 1, 7.3, 123.4, 0.0001, 9999.99, 0.5, 2.5, 100 })
            yield return [v, UsageMeasure.Cost];
        foreach (double v in new[] { 1, 3, 999, 1500, 2_300_000, 1.2e9, 7, 12345, 4e12 })
            yield return [v, UsageMeasure.Tokens];
    }

    [Theory]
    [InlineData(0.0, UsageMeasure.Cost)]
    [InlineData(-5.0, UsageMeasure.Tokens)]
    [InlineData(double.NaN, UsageMeasure.Cost)]
    [InlineData(double.PositiveInfinity, UsageMeasure.Tokens)]
    public void NiceDegenerateInputs(double max, UsageMeasure measure)
    {
        Assert.Equal((1.0, 1.0), ChartScale.Nice(max, measure));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void NiceCoversMaxWithFewIntegralIntervals(double max, UsageMeasure measure)
    {
        var (m, step) = ChartScale.Nice(max, measure);
        Assert.True(m >= max, $"{m} < {max}");
        double n = m / step;
        Assert.InRange(n, 1, 6);
        Assert.Equal(Math.Round(n), n, 9);
        if (measure == UsageMeasure.Tokens)
        {
            Assert.True(step >= 1);
            Assert.Equal(Math.Floor(step), step);
        }
        // step is {1,2,2.5,5} x 10^k
        double mant = step / Math.Pow(10, Math.Floor(Math.Log10(step)));
        Assert.Contains(new[] { 1.0, 2.0, 2.5, 5.0 }, c => Math.Abs(c - mant) < 1e-6);
    }

    [Fact]
    public void NiceKnownValues()
    {
        Assert.Equal((0.004, 0.001), ChartScale.Nice(0.0034, UsageMeasure.Cost));
        Assert.Equal((1.0, 0.25), ChartScale.Nice(0.95, UsageMeasure.Cost));
        Assert.Equal((1.0, 0.25), ChartScale.Nice(1, UsageMeasure.Cost));
        Assert.Equal((8.0, 2.0), ChartScale.Nice(7.3, UsageMeasure.Cost));
        Assert.Equal((150.0, 50.0), ChartScale.Nice(123.4, UsageMeasure.Cost));
        Assert.Equal((3.0, 1.0), ChartScale.Nice(3, UsageMeasure.Tokens));
        Assert.Equal((1000.0, 250.0), ChartScale.Nice(999, UsageMeasure.Tokens));
        Assert.Equal((1500.0, 500.0), ChartScale.Nice(1500, UsageMeasure.Tokens));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void LabelsAreDistinctAcrossTicks(double max, UsageMeasure measure) => AssertDistinct(max, measure);

    [Fact]
    public void LabelsAreDistinctUnderPolishCulture()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("pl-PL");
            foreach (var args in Cases()) AssertDistinct((double)args[0], (UsageMeasure)args[1]);
            Assert.Equal("$2.50", ChartScale.AxisLabel(2.5, 2.5, UsageMeasure.Cost));
            Assert.Equal("2.5K", ChartScale.AxisLabel(2500, 500, UsageMeasure.Tokens));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    private static void AssertDistinct(double max, UsageMeasure measure)
    {
        var (m, step) = ChartScale.Nice(max, measure);
        int n = (int)Math.Round(m / step);
        var labels = Enumerable.Range(0, n + 1).Select(i => ChartScale.AxisLabel(i * step, step, measure)).ToList();
        Assert.Equal(labels.Count, labels.Distinct().Count());
        Assert.DoesNotContain(labels, l => l.Contains(','));
    }

    [Theory]
    [InlineData(0.0, 1.0, UsageMeasure.Cost, "$0")]
    [InlineData(2.0, 2.0, UsageMeasure.Cost, "$2")]
    [InlineData(2.5, 2.5, UsageMeasure.Cost, "$2.50")]
    [InlineData(0.5, 0.25, UsageMeasure.Cost, "$0.50")]
    [InlineData(0.002, 0.001, UsageMeasure.Cost, "$0.002")]
    [InlineData(0.0025, 0.0005, UsageMeasure.Cost, "$0.0025")]
    [InlineData(1500.0, 500.0, UsageMeasure.Cost, "$1500")]
    [InlineData(0.0, 1.0, UsageMeasure.Tokens, "0")]
    [InlineData(500.0, 500.0, UsageMeasure.Tokens, "500")]
    [InlineData(2500.0, 500.0, UsageMeasure.Tokens, "2.5K")]
    [InlineData(10000.0, 2500.0, UsageMeasure.Tokens, "10K")]
    [InlineData(2500000.0, 500000.0, UsageMeasure.Tokens, "2.5M")]
    [InlineData(1e9, 5e8, UsageMeasure.Tokens, "1B")]
    public void AxisLabelFormats(double value, double step, UsageMeasure measure, string expected)
    {
        Assert.Equal(expected, ChartScale.AxisLabel(value, step, measure));
    }
}
