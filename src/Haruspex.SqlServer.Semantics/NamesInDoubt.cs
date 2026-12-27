namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Names SQL Server may not take where they stand without brackets, though the parser haruspex reads scripts with does (observed: <c>RefusedQueryObservationTests</c>,
/// <c>RefusedTableObservationTests</c>). Whether an object's name had brackets isn't kept, so one of these is a doubt either way.
/// </summary>
public static class NamesInDoubt
{
    /// <summary>A keyword at level 170, where it can be no other name (156).</summary>
    private const string Keyword = "regexp_like";

    /// <summary>Whether <paramref name="name"/> is one: <c>regexp_like</c>, or one with a character past U+FFFF (102).</summary>
    /// <param name="name">The name of an object, column, constraint, alias or variable.</param>
    public static bool Holds(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Any(char.IsSurrogate) || name.Equals(Keyword, StringComparison.OrdinalIgnoreCase);
    }
}
