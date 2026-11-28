namespace CodexUsage.Common;

/// <summary>Rust <c>u64</c> saturating / checked arithmetic.</summary>
public static class Sat
{
    public static ulong Add(ulong a, ulong b)
    {
        ulong r = unchecked(a + b);
        return r < a ? ulong.MaxValue : r;
    }

    public static ulong Sub(ulong a, ulong b) => a > b ? a - b : 0;

    public static ulong Mul(ulong a, ulong b)
    {
        ulong high = Math.BigMul(a, b, out ulong low);
        return high != 0 ? ulong.MaxValue : low;
    }

    /// <summary><c>checked_add</c>: null on overflow.</summary>
    public static ulong? CheckedAdd(ulong a, ulong b)
    {
        ulong r = unchecked(a + b);
        return r < a ? null : r;
    }

    /// <summary><c>checked_sub</c>: null on underflow.</summary>
    public static ulong? CheckedSub(ulong a, ulong b) => a >= b ? a - b : null;
}
