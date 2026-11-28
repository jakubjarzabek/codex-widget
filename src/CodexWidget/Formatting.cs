using System.Globalization;

namespace CodexWidget;

/// <summary>Invariant-culture number formatting (the machine runs pl-PL). No WPF types here.</summary>
public static class Formatting
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Tokens(long tokens)
    {
        if (tokens < 1000) return tokens.ToString(Inv);
        double v = tokens;
        string[] suffix = ["K", "M", "B"];
        double div = 1e3;
        for (int i = 0; i < suffix.Length; i++, div *= 1e3)
        {
            // Promote when rounding would show 1000.00 of the smaller unit.
            if (i == suffix.Length - 1 || Math.Round(v / div, 2) < 1000)
                return (v / div).ToString("F2", Inv) + suffix[i];
        }
        return tokens.ToString(Inv);
    }

    public static string Cost(double cost)
    {
        if (!(cost > 0)) return "$0.00";
        if (cost < 0.01)
        {
            var s = cost.ToString("F4", Inv);
            if (s == "0.0000") return "<$0.0001";
            s = s.TrimEnd('0');
            if (s.EndsWith('.')) s += "00";
            return "$" + s;
        }
        return "$" + cost.ToString("F2", Inv);
    }

    public static string MainLine(long tokens, double cost) => $"{Tokens(tokens)} tokens · {Cost(cost)}";
}
