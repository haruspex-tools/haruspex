using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// What ScriptDom parsed, read as SQL Server reads the same text where the two differ: how binary operators are grouped
/// (<see cref="OperatorGrouping"/>), and what a literal continued on the next line holds (<see cref="LineContinuation"/>). Every parse whose
/// expressions are read passes through it.
/// </summary>
public static class ServerReading
{
    /// <summary>Puts <paramref name="fragment"/> right in place, and gives it back.</summary>
    /// <typeparam name="T">The kind of fragment.</typeparam>
    /// <param name="fragment">What a parser gave, or null.</param>
    public static T? AsServer<T>(T? fragment)
        where T : TSqlFragment
    {
        if (fragment is not null)
            LineContinuation.Join(fragment);
        return OperatorGrouping.AsServer(fragment);
    }
}
