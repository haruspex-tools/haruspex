using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The columns a module's expressions read, each with what it binds to where it stands, as <see cref="ExpressionsAtCreate"/> comes to them:
/// a refusal of a whole clause rests on which columns it reads, in its subqueries too.
/// </summary>
/// <param name="types">The types of expressions, for which function a call calls.</param>
/// <param name="binder">The binder of the module.</param>
internal sealed class ColumnReads(OperandTypes types, Binder binder) : ICreateCheck
{
    /// <summary>In the order they are written, which is not quite the order they are come to.</summary>
    private readonly List<(ColumnReferenceExpression Column, Resolution To)> read = [];

    private readonly List<(FunctionCall Call, QueryScope Scope)> aggregates = [];

    /// <summary>The calls whose columns aren't read row by row, or may not be: an aggregate's, a <c>GROUPING</c>'s, and a call's that isn't known to be of a scalar function.</summary>
    private readonly List<FunctionCall> taking = [];

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (node is ColumnReferenceExpression { ColumnType: ColumnType.Regular } column)
            read.Insert(From(column.StartOffset), (column, binder.Resolve(column, scope.Bound)));
        if (node is not FunctionCall call)
            return;

        // A CLR value's method reads the column it is called on, which isn't written as one, in each row. An aggregate of one is left to be one that may take its columns.
        var clr = scope.IsClrMethod(call) && !ClrMethodReads.IsAggregate(call);
        if (clr && ClrMethodReads.Column(call) is { } instance)
            read.Insert(From(instance.StartOffset), (instance, binder.Resolve(instance, scope.Bound)));
        var aggregate = Typer.IsAggregate(call);
        if (aggregate)
        {
            aggregates.Add((call, scope.Bound));
            Nested(call, found);
        }

        if (aggregate || Typer.IsGraphPathAggregate(call) || (!clr && call.CallTarget is MultiPartIdentifierCallTarget && types.Called(call) is null) || ClrMethodReads.IsAggregate(call))
            taking.Add(call);
    }

    /// <summary>
    /// Notes where an aggregate is refused for a subquery or an aggregate in it (130), which goes unsaid: before what the subquery holds, and after what the inner aggregate does (observed:
    /// <c>RefusedClauseObservationTests.What_stands_after_a_subquery_or_an_aggregate_in_an_aggregate_is_not_surely_refused_first</c>).
    /// </summary>
    private static void Nested(FunctionCall aggregate, List<PlacedRefusal> found)
    {
        var parts = Parts.Of(aggregate);
        found.AddRange(parts.Subqueries.Select(s => PlacedRefusal.MayBe(s, s.StartOffset)));
        found.AddRange(parts.Aggregates.Where(a => !ReferenceEquals(a, aggregate)).Select(a => PlacedRefusal.MayBe(a, a.StartOffset + a.FragmentLength)));
    }

    /// <summary>The columns read inside <paramref name="fragment"/>, in the order they are written, and what each binds to.</summary>
    /// <param name="fragment">A clause or an expression that has been gone through.</param>
    public IReadOnlyList<(ColumnReferenceExpression Column, Resolution To)> In(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        return read[From(fragment.StartOffset)..From(fragment.StartOffset + fragment.FragmentLength)];
    }

    /// <summary>Whether every column inside <paramref name="fragment"/> is surely one of a source where it stands.</summary>
    /// <param name="fragment">A clause or an expression that has been gone through.</param>
    public bool AllBound(TSqlFragment fragment) => In(fragment).All(r => SourceOf(r.To) is not null) && !Parts.Of(fragment).OtherColumns;

    /// <summary>Whether a column is inside an aggregate, or a call that may be one.</summary>
    /// <param name="column">A column that is read.</param>
    public bool IsTaken(ColumnReferenceExpression column) => taking.Any(c => Holds(c, column));

    /// <summary>Whether a call is inside an aggregate, or another call that may be one.</summary>
    /// <param name="call">A call that has been gone through.</param>
    public bool IsTaken(FunctionCall call) => taking.Any(c => !ReferenceEquals(c, call) && Holds(c, call));

    /// <summary>
    /// The aggregates inside <paramref name="part"/> that are over the rows of <paramref name="query"/>, in its subqueries too: an aggregate is of the innermost query that has a column
    /// in it, or of the one it stands in where it has none (observed: <c>RefusedClauseObservationTests</c>).
    /// </summary>
    /// <param name="part">A part of the query that has been gone through.</param>
    /// <param name="query">The query's scope.</param>
    public IEnumerable<FunctionCall> AggregatesIn(TSqlFragment part, QueryScope query) => aggregates.Where(a => Holds(part, a.Call) && ReferenceEquals(Over(a.Call, a.Scope), query)).Select(a => a.Call);

    /// <summary>
    /// Whether an aggregate inside <paramref name="part"/> is refused for itself, or may be: one over a subquery (130), over columns of two queries (8124), or of a query around
    /// this one, which not every clause may hold (147).
    /// </summary>
    /// <param name="part">A part of the query that has been gone through.</param>
    /// <param name="query">The query's scope.</param>
    public bool HasOddAggregate(TSqlFragment part, QueryScope query)
    {
        var around = new HashSet<QueryScope>(ReferenceEqualityComparer.Instance);
        for (var scope = query.Parent; scope is not null; scope = scope.Parent)
            around.Add(scope);
        return aggregates.Any(a => Holds(part, a.Call)
            && (Over(a.Call, a.Scope) is not { } of || around.Contains(of) || Parts.Of(a.Call).Subqueries.Count > 0 || !In(a.Call).All(r => SourceOf(r.To) is { } source && of.Sources.Contains(source))));
    }

    /// <summary>The aggregates that stand in <paramref name="query"/> and surely read columns of it and of a query around it, or of two around it, which the server refuses (8124).</summary>
    /// <param name="query">The query's scope, once it has been gone through.</param>
    public IEnumerable<FunctionCall> OverTwoQueries(QueryScope query) =>
        aggregates.Where(a => ReferenceEquals(a.Scope, query) && Over(a.Call, a.Scope) is { } of && In(a.Call).Any(r => SourceOf(r.To) is { } source && !of.Sources.Contains(source) && Around(of).Contains(source))).Select(a => a.Call);

    /// <summary>The sources of the queries around a query.</summary>
    private static IEnumerable<BoundSource> Around(QueryScope query)
    {
        for (var scope = query.Parent; scope is not null; scope = scope.Parent)
        {
            foreach (var source in scope.Sources)
                yield return source;
        }
    }

    private QueryScope? Over(FunctionCall call, QueryScope stands)
    {
        var sources = In(call).Select(r => SourceOf(r.To)).ToList();
        if (sources.Count == 0)
            return stands;
        for (var scope = stands; scope is not null && !sources.Contains(null); scope = scope.Parent)
        {
            if (scope.Sources.Any(sources.Contains))
                return scope;
        }

        return null;
    }

    private static bool Holds(TSqlFragment outer, TSqlFragment inner) => inner.StartOffset >= outer.StartOffset && inner.StartOffset < outer.StartOffset + outer.FragmentLength;

    /// <summary>Whether two names are of one column of one source.</summary>
    /// <param name="one">What one binds to.</param>
    /// <param name="other">What the other does.</param>
    public static bool Same(Resolution one, Resolution other) => (one, other) switch
    {
        (TableColumn a, TableColumn b) => ReferenceEquals(a.Source, b.Source) && ReferenceEquals(a.Column, b.Column),
        (RelationColumn a, RelationColumn b) => ReferenceEquals(a.Source, b.Source) && a.Ordinal == b.Ordinal,
        _ => false,
    };

    /// <summary>
    /// Whether the server may read a column as the expression that gives it, so that it is one with that expression written out: a computed column is, and so is one of an <c>APPLY</c>'s query or of a
    /// <c>VALUES</c> list of one row, which may read only what is outside it. One of a view, a CTE, a function or a derived table that isn't applied isn't (observed: <c>GroupedExpressionObservationTests</c>).
    /// </summary>
    /// <remarks>Said of more than the server does it for, such as an <c>OUTER APPLY</c> and a <c>UNION</c>, which only claims less.</remarks>
    /// <param name="column">What the column binds to.</param>
    public static bool IsReadThrough(Resolution column) => column switch
    {
        TableColumn { Column.IsComputed: true } => true,
        RelationColumn { Relation: TableVariable { Declaration.Columns: var columns }, Ordinal: >= 0 and var ordinal } => columns[ordinal].IsComputed,
        RelationColumn { Relation: DerivedTable { Query: var query } } => MayBeApplied(query),
        RelationColumn { Relation: ValuesTable { Syntax.RowValues.Count: 1 } or PseudoTable } => true,
        _ => false,
    };

    /// <summary>Whether a derived table's query may read what is outside it: a scope around it has sources, or it has no <c>FROM</c>.</summary>
    private static bool MayBeApplied(BoundQuery query) => query switch
    {
        BoundSpecification specification => specification.Query.FromClause is null || HasSourcesAround(specification.Scope),
        BoundParenthesis { Inner: var inner } => MayBeApplied(inner),
        BoundSetOperation { First: var first, Second: var second } => MayBeApplied(first) || MayBeApplied(second),
    };

    private static bool HasSourcesAround(QueryScope scope)
    {
        for (var around = scope.Parent; around is not null; around = around.Parent)
        {
            if (around.Sources.Count > 0)
                return true;
        }

        return false;
    }

    /// <summary>The index of the first column read at <paramref name="offset"/> or after it.</summary>
    private int From(int offset)
    {
        var (low, high) = (0, read.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (read[middle].Column.StartOffset < offset)
                low = middle + 1;
            else
                high = middle;
        }

        return low;
    }

    /// <summary>The source of a query a column is read from, or null where that isn't sure.</summary>
    /// <param name="column">What the column binds to.</param>
    public static BoundSource? SourceOf(Resolution column) => column switch
    {
        TableColumn { Source: var source } => source,
        RelationColumn { Source: var source, Ordinal: >= 0 } => source,
        _ => null,
    };
}
