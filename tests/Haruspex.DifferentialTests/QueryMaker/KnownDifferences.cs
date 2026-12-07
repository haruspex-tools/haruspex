using System.Globalization;

namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// Type differences of a cause already known and recorded as a bug of its own, which a batch counts apart instead of reporting
/// as findings, so that a new finding stands out. The check still runs: a difference is set aside only when its shape is the
/// known cause's, and every other difference is reported.
/// </summary>
internal static class KnownDifferences
{
    /// <summary>
    /// QM1-a, recorded as a bug of its own: SQL Server folds a <c>CASE</c> or <c>IIF</c> whose condition is a constant, and a
    /// <c>COALESCE</c> whose first argument is one, to the branch that survives, and describes that branch's type alone, where
    /// the IR gives the type of every branch combined. Folding keeps the precedence type, so it changes only the length and
    /// digits, never wider than the IR's, and the spelling of numeric as decimal.
    /// </summary>
    public const string Folding = "QM1-a: the server folds a constant CASE, IIF or COALESCE and describes a narrower type";

    /// <summary>The known cause of the difference between the IR's <paramref name="ours"/> and the server's <paramref name="theirs"/>, or null.</summary>
    public static string? Of(string ours, string theirs)
    {
        var (ourName, ourSizes) = Parse(ours);
        var (theirName, theirSizes) = Parse(theirs);
        if (!(ourName == theirName || (IsDecimal(ourName) && IsDecimal(theirName))) || ourSizes.Length != theirSizes.Length)
            return null;
        if (ourSizes.Zip(theirSizes).Any(p => p.Second > p.First))
            return null;

        // A decimal's whole digits too: decimal(10,0) is not narrower than decimal(10,4), whose whole part is six digits.
        if (IsDecimal(ourName) && ourSizes.Length == 2 && theirSizes[0] - theirSizes[1] > ourSizes[0] - ourSizes[1])
            return null;
        return Folding;
    }

    private static bool IsDecimal(string name) => name is "DECIMAL" or "NUMERIC";

    /// <summary>A type's name and the numbers in its parentheses, with <c>max</c> as the largest.</summary>
    private static (string Name, long[] Sizes) Parse(string type)
    {
        var open = type.IndexOf('(', StringComparison.Ordinal);
        if (open < 0)
            return (type.Trim().ToUpperInvariant(), []);
        var name = type[..open].Trim().ToUpperInvariant();
        var sizes = type[(open + 1)..].TrimEnd(')').Split(',')
            .Select(s => s.Trim() is var t && t.Equals("max", StringComparison.OrdinalIgnoreCase) ? long.MaxValue : long.Parse(t, CultureInfo.InvariantCulture))
            .ToArray();
        return (name, sizes);
    }
}
