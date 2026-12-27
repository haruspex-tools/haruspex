using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The window an <c>OVER</c> clause reads, its names resolved through its query's <c>WINDOW</c> clause (SQL Server 2022):
/// <c>SUM(qty) OVER w … WINDOW w AS (ORDER BY id)</c>, a window defined on another (<c>w2 AS (w1 ROWS …)</c>, in any order),
/// and <c>OVER (w ROWS …)</c>, which adds to the window it names. Each element (partition, order, frame) comes from the one place
/// along the chain that gives it: the server refuses one given twice (4123), a name not defined (5362) and a cycle (5365), all
/// when the procedure is created. A name is the definition's that the catalog's collation surely takes it for: <c>OVER W</c> reads <c>W</c>, not a
/// <c>w</c> before it, where names are compared by case. Where it surely is none's but only one's may be it, it is that one's, since the server
/// refuses the query otherwise; where more than one's may be, the window isn't known. Observed:
/// <c>A_window_named_in_a_window_clause_brings_its_frame_to_every_function_over_it</c>,
/// <c>A_window_defined_on_another_named_window_takes_the_elements_of_both</c>.
/// </summary>
public static class NamedWindows
{
    /// <summary>The window <paramref name="over"/> reads, or why it isn't known, the server refusing it for one (<see cref="ResolvedWindow.Unresolved"/>).</summary>
    /// <param name="query">The query whose select list holds the call, whose <c>WINDOW</c> clause defines the names; null when not known.</param>
    /// <param name="over">The call's <c>OVER</c> clause.</param>
    /// <param name="names">How the database compares names (<see cref="DatabaseModel.Names"/>).</param>
    public static ResolvedWindow Resolve(QuerySpecification? query, OverClause over, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(over);
        var partitions = over.Partitions is { Count: > 0 } own ? own : null;
        var order = over.OrderByClause;
        var frame = over.WindowFrameClause;
        var definitions = query?.WindowClause?.WindowDefinition ?? [];
        var seen = new HashSet<WindowDefinition>(ReferenceEqualityComparer.Instance);

        for (var name = over.WindowName; name is not null;)
        {
            var mayBe = definitions.Where(d => names.May(d.WindowName.Value, name.Value)).ToList();
            if ((mayBe.Find(d => names.Is(d.WindowName.Value, name.Value)) ?? (mayBe.Count == 1 ? mayBe[0] : null)) is not { } definition)
            {
                return ResolvedWindow.NotKnown(mayBe.Count > 0
                    ? $"The window '{name.Value}' may be {string.Join(" or ", mayBe.Select(d => $"'{d.WindowName.Value}'"))}: which depends on how {names.Describe} compares names, which haruspex doesn't model."
                    : $"SQL Server refuses the window '{name.Value}', which its query's WINDOW clause doesn't define (5362).");
            }

            if (!seen.Add(definition))
                return ResolvedWindow.NotKnown("SQL Server refuses a window defined on itself (5365).");
            var givenTwice = (partitions is not null && definition.Partitions is { Count: > 0 }) || (order is not null && definition.OrderByClause is not null)
                || (frame is not null && definition.WindowFrameClause is not null);
            if (givenTwice)
                return ResolvedWindow.NotKnown($"SQL Server refuses a partition, order or frame given again where '{name.Value}' gives it (4123).");

            partitions ??= definition.Partitions is { Count: > 0 } theirs ? theirs : null;
            order ??= definition.OrderByClause;
            frame ??= definition.WindowFrameClause;
            name = definition.RefWindowName;
        }

        return new ResolvedWindow(partitions is null ? [] : [.. partitions], order, frame);
    }
}
