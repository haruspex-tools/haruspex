using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Two names given where each must be named once (a <c>VALUES</c> list's columns, <c>OPENJSON</c>'s, a <c>PIVOT</c>'s), which SQL Server
/// takes for one, or may. It refuses the first kind; the second it refuses under some collations only, and which one the database has
/// isn't known.
/// </summary>
/// <param name="First">The name given first.</param>
/// <param name="Second">The one given after it.</param>
/// <param name="IsOne">Whether they surely are one name; otherwise they may be.</param>
public readonly record struct NamePair(string First, string Second, bool IsOne)
{
    /// <summary>A name given twice in a list, or two that may be one; null when every name is surely distinct. A pair surely one is given first.</summary>
    /// <param name="names">The names, in order.</param>
    /// <param name="compared">How the database compares names.</param>
    public static NamePair? In(IReadOnlyList<string> names, NameComparison compared) =>
        Of(names.SelectMany((second, i) => names.Take(i).Select(first => (first, second))), compared);

    /// <summary>The first two that SQL Server surely takes for one, else the first two that it may; null when it takes none so.</summary>
    /// <param name="pairs">The pairs to compare.</param>
    /// <param name="compared">How the database compares names.</param>
    public static NamePair? Of(IEnumerable<(string First, string Second)> pairs, NameComparison compared)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(compared);
        NamePair? mayBe = null;
        foreach (var (first, second) in pairs)
        {
            switch (compared.Compare(first, second))
            {
                case NameMatch.Same:
                    return new NamePair(first, second, IsOne: true);
                case NameMatch.Unsure:
                    mayBe ??= new NamePair(first, second, IsOne: false);
                    break;
            }
        }

        return mayBe;
    }
}
