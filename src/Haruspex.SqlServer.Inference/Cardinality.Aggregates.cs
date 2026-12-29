using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Whether a query may be one aggregate, for the warning HAR2111 alone (docs/decisions/0275-json-is-warned-of-as-several-objects-whatever-it-holds.md).</summary>
internal sealed partial class Cardinality
{
    /// <summary>
    /// Whether an aggregate written anywhere in a query without a <c>GROUP BY</c>, in a subquery or a derived table too, reads or may read a column of the query's own.
    /// SQL Server takes an aggregate for the innermost query that has a column in it, or for the one it stands in where it has none. One of the query's own makes it one row, and one that
    /// reads its columns from anywhere it can't be the query's own is refused (observed: An_aggregate_is_one_object_whatever_it_reads, An_aggregate_of_an_outer_query_s_column_is_refused_elsewhere).
    /// A claim takes only one that surely is (<see cref="HasAggregate"/>); a warning that rows may be several is untrue in both cases, so here one that may be is enough.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    private bool MayBeOneAggregate(QuerySpecification query, QueryScope scope) => MayAggregate(query, scope, scope);

    /// <summary>Whether an aggregate in a query, at any depth, reads or may read a column of the query itself or of one around it.</summary>
    /// <param name="query">The query.</param>
    /// <param name="stands">Its scope.</param>
    /// <param name="over">The scope of the query whose columns are asked about: <paramref name="stands"/>, or one around it.</param>
    private bool MayAggregate(QuerySpecification query, QueryScope stands, QueryScope over)
    {
        var here = new WrittenHere();
        query.Accept(here);
        return here.Aggregates.Any(call => MayBeOver(call, stands, over))
            || here.Subqueries.Where(HasAnyAggregate).Select(s => binder.Bind(s.QueryExpression, stands, stands.Names))
                .Concat(Derived(stands).Where(d => HasAnyAggregate(d.Syntax)).Select(d => d.Query))
                .SelectMany(Specifications)
                .Any(s => MayAggregate(s.Query, s.Scope, over));
    }

    /// <summary>The derived tables in a query's <c>FROM</c>, those that a <c>PIVOT</c> or an <c>UNPIVOT</c> reads among them.</summary>
    private static IEnumerable<DerivedTable> Derived(QueryScope scope) => Sources(scope).Select(s => s.Target).OfType<RelationTarget>().Select(t => t.Relation).OfType<DerivedTable>();

    /// <summary>The sources of a query's <c>FROM</c>, those that a <c>PIVOT</c> or an <c>UNPIVOT</c> reads among them: its scope has the operator alone.</summary>
    private static IEnumerable<BoundSource> Sources(QueryScope scope) => scope.Sources.Concat(scope.Sources.Select(s => s.Target).OfType<RelationTarget>().SelectMany(t => t.Relation switch
    {
        PivotTable { Input: var input } => Sources(input),
        UnpivotTable { Input: var input } => Sources(input),
        _ => [],
    }));

    private bool MayBeOver(FunctionCall call, QueryScope stands, QueryScope over)
    {
        var columns = new ColumnFinder();
        foreach (var value in Typer.ValuesOf(call))
            value.Accept(columns);
        var sources = columns.Found.Where(c => c.ColumnType == ColumnType.Regular).Select(Read).ToList();
        return sources.Count == 0 ? ReferenceEquals(stands, over) : sources.Exists(s => s is null || Has(Sources(over), s));

        // The source a column is read from, or null where it may be one of the query asked about for all that is known.
        BoundSource? Read(ColumnReferenceExpression column) => binder.Resolve(column, stands) switch
        {
            TableColumn { Source: var source } => source,
            RelationColumn { Source: var source } => source,
            GraphColumn { Source: var source } => source,
            UnlistedColumn { Source: var source } => Unless(source, column),
            UnboundSource { Source: var source } => Unless(source, column),
            _ => null,
        };

        // A name alone that a source nobody knows the columns of may have, may be a column of another such source further out.
        BoundSource? Unless(BoundSource source, ColumnReferenceExpression column) =>
            Binder.IsNameAlone(column) && !Has(Sources(over), source) && Sources(over).Any(s => s.Target is UnresolvedTarget or RelationTarget { Relation.Columns: null } && IsSeen(s)) ? null : source;

        // A derived table sees the sources around its query, and those an APPLY puts before it, but not the others beside it.
        bool IsSeen(BoundSource source)
        {
            for (var scope = stands; scope is not null; scope = scope.Parent)
            {
                if (Has(scope.Sources, source))
                    return true;
            }

            return false;
        }

        static bool Has(IEnumerable<BoundSource> sources, BoundSource source) => sources.Contains(source, ReferenceEqualityComparer.Instance);
    }

    private static bool HasAnyAggregate(TSqlFragment fragment)
    {
        var any = new AnyAggregate();
        fragment.Accept(any);
        return any.Found;
    }

    /// <summary>The aggregates and the subqueries that stand in a query itself: none inside another subquery or a derived table.</summary>
    private sealed class WrittenHere : TSqlFragmentVisitor
    {
        public List<FunctionCall> Aggregates { get; } = [];

        public List<ScalarSubquery> Subqueries { get; } = [];

        public override void ExplicitVisit(ScalarSubquery node) => Subqueries.Add(node);

        public override void ExplicitVisit(QueryDerivedTable node)
        {
        }

        public override void Visit(FunctionCall node)
        {
            if (Typer.IsAggregate(node))
                Aggregates.Add(node);
        }
    }

    /// <summary>Whether a fragment has an aggregate at any depth.</summary>
    private sealed class AnyAggregate : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(FunctionCall node) => Found |= Typer.IsAggregate(node);
    }
}
