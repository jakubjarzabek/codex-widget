using System.Globalization;

namespace CodexWidget;

public enum UsageMeasure { Cost, Tokens }

/// <summary>Axis scaling and labels for the usage chart. No WPF types; invariant culture only.</summary>
public static class ChartScale
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly double[] Mantissas = [1, 2, 2.5, 5];

    /// <summary>A "nice" axis maximum and step: step is {1,2,2.5,5} x 10^n, about <paramref name="targetTicks"/> intervals cover max.</summary>
    public static (double Max, double Step) Nice(double max, UsageMeasure measure, int targetTicks = 4)
    {
        if (!(max > 0) || double.IsNaN(max) || double.IsInfinity(max)) return (1, 1);
        if (targetTicks < 1) targetTicks = 1;
        double raw = max / targetTicks;
        int exp = (int)Math.Floor(Math.Log10(raw));
        double best = double.NaN;
        for (int e = exp - 1; e <= exp + 2 && double.IsNaN(best); e++)
        {
            foreach (double m in Mantissas)
            {
                double step = e >= 0 ? m * Math.Pow(10, e) : m / Math.Pow(10, -e);
                if (measure == UsageMeasure.Tokens && (step < 1 || step != Math.Floor(step))) continue;
                if (step >= raw * (1 - 1e-9)) { best = step; break; }
            }
        }
        if (double.IsNaN(best))
            best = measure == UsageMeasure.Tokens ? Math.Max(1, Math.Ceiling(raw)) : raw;
        double n = Math.Ceiling(max / best - 1e-9);
        if (n < 1) n = 1;
        return (n * best, best);
    }

    public static string AxisLabel(double value, double step, UsageMeasure measure)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
        if (measure == UsageMeasure.Cost)
        {
            if (value == 0) return "$0";
            int d = Decimals(step, 2, 8);
            return "$" + value.ToString("F" + d, Inv);
        }
        if (value == 0) return "0";
        double div = Math.Abs(value) >= 1e9 ? 1e9 : Math.Abs(value) >= 1e6 ? 1e6 : Math.Abs(value) >= 1e3 ? 1e3 : 1;
        string suffix = div == 1e9 ? "B" : div == 1e6 ? "M" : div == 1e3 ? "K" : "";
        int dec = Decimals(step / div, 0, 3);
        string s = (value / div).ToString("F" + dec, Inv);
        if (s.Contains('.')) s = s.TrimEnd('0').TrimEnd('.');
        return s + suffix;
    }

    // Number of decimals so that step is representable: 0 when integral, else at least minWhenFractional.
    private static int Decimals(double step, int minWhenFractional, int cap)
    {
        if (!(step > 0) || double.IsInfinity(step)) return 0;
        for (int d = 0; d <= cap; d++)
        {
            double scaled = step * Math.Pow(10, d);
            if (Math.Abs(scaled - Math.Round(scaled)) <= 1e-7 * Math.Max(1, Math.Abs(scaled)))
                return d == 0 ? 0 : Math.Max(d, minWhenFractional);
        }
        return cap;
    }
}
