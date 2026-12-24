using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Lookups the server may make by a scan with nothing in the source to say so: an outer join's optional side, an APPLY and a scalar subquery that
// each look a row up by a key, for each row of the query they are in. The server knows the row is one at most, so it doesn't check, and a scan
// that meets it twice gives the outer row twice. docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md; README.md in this folder, "A scan that nothing asks for".
internal sealed partial class Cardinality
{
    /// <summary>
    /// The first scalar subquery of <paramref name="query"/> that may repeat its rows, or null: one that looks up a row by a key it compares with a column from
    /// outside it (observed: A_scalar_subquery_by_a_key_compared_with_a_column_returns_the_outer_row_twice). Where the subquery is written doesn't matter, and neither
    /// does a GROUP BY, which the server drops over a key of the outer row (observed: A_group_by_of_a_key_gives_the_group_twice_for_a_subquery_in_its_where). An aggregate
    /// over the whole query is computed, so what WHERE and FROM read is one row after it.
    /// One read by <c>EXISTS</c> or <c>IN</c>, and one <c>FOR JSON</c> or <c>FOR XML</c>, repeats nothing.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    /// <param name="state">What the statement reads under.</param>
    /// <param name="least">The least that the lookup's key is compared with: in a function's body, a parameter may be the caller's column.</param>
    internal ScalarSubquery? RepeatedBySubquery(QuerySpecification query, QueryScope scope, FlowState state, KeyedBy least = KeyedBy.Column)
    {
        var finder = new SubqueryFinder();
        foreach (var element in query.SelectElements)
            element.Accept(finder);
        query.HavingClause?.Accept(finder);
        query.OrderByClause?.Accept(finder);
        if (query.GroupByClause is not null || !query.SelectElements.Any(HasAnyAggregate))
        {
            query.WhereClause?.Accept(finder);
            query.FromClause?.Accept(finder);
        }

        return finder.Found.Find(s => ForClauses.Of(s.QueryExpression) is null && binder.Bind(s.QueryExpression, scope, scope.Names) is { } bound
            && (LookedUp(bound, state) >= least || Specifications(bound).Any(b => RepeatedBySubquery(b.Query, b.Scope, state, least) is not null)));
    }

    /// <summary>
    /// Whether a query in a function's body may repeat the row of a caller that gives the function a column: it, or a query it reads, has a scalar subquery that looks up a row by a
    /// parameter (observed: An_inline_function_that_looks_a_row_up_by_its_argument_gives_the_callers_row_twice). It counts wherever the subquery is, since a caller may filter by what
    /// the function selects. Not where <c>TOP (1)</c> or an aggregate over the whole query comes after it.
    /// </summary>
    internal bool RepeatsItsCaller(QuerySpecification query, ReadScope scope) =>
        Limited(Limited(IrCardinality.Many, query.TopRowFilter), query.OffsetClause) == IrCardinality.Many
        && (RepeatedBySubquery(query, scope.Bound, scope.State, KeyedBy.Variable) is not null
            || ((query.GroupByClause is not null || !query.SelectElements.Any(HasAnyAggregate))
                && scope.Bound.Sources.Any(s => s.Target is RelationTarget && scope.Of(s) is { RepeatsItsCaller: true })));

    private static bool HasAnyAggregate(SelectElement element)
    {
        var aggregates = new AggregateFinder();
        element.Accept(aggregates);
        return aggregates.Found.Count > 0;
    }

    /// <summary>
    /// What from outside <paramref name="query"/> it looks up its rows by a whole key with. Asked to drop a claim, so it errs the other way from <see cref="Fixed"/>: a
    /// key's column is compared with anything, of any type; and a query over a derived table, a CTE, a view or a function is taken to be one if it reads anything from outside, since the
    /// server knows keys of those that aren't known here (observed: A_scalar_subquery_by_a_key_only_the_server_knows_returns_the_outer_row_twice). What it selects doesn't matter: the
    /// server drops an aggregate, a DISTINCT or a GROUP BY over one row. Nothing for a <c>TOP (1)</c> or <c>FETCH NEXT 1 ROW</c>, which stops
    /// at one, or where every table is held or the session's own.
    /// </summary>
    internal KeyedBy LookedUp(BoundQuery query, FlowState state) =>
        Specifications(query).Select(s => LookedUp(s, state)).DefaultIfEmpty(KeyedBy.Nothing).Max();

    private KeyedBy LookedUp(BoundSpecification bound, FlowState state)
    {
        var (query, scope) = (bound.Query, bound.Scope);
        if (Limited(Limited(IrCardinality.Many, query.TopRowFilter), query.OffsetClause) != IrCardinality.Many
            || scope.Sources.All(s => s.IsTheSessionsOwn || HoldsWhatItReads(s, state)))
        {
            return KeyedBy.Nothing;
        }

        var read = new OutsideReads(binder, scope);
        query.WhereClause?.Accept(read);
        query.FromClause?.Accept(read);
        var by = read.HasColumn ? KeyedBy.Column : read.HasVariable ? KeyedBy.Variable : KeyedBy.Nothing;
        if (by == KeyedBy.Nothing || scope.Sources.Any(s => s.Target is UnresolvedTarget or RelationTarget { Relation: CommonTable or DerivedTable or ViewRelation or TableFunctionCall or PseudoTable or PivotTable or UnpivotTable }))
            return by;

        var conditions = new List<BooleanExpression>();
        if (query.WhereClause?.SearchCondition is { } where)
            conditions.AddRange(Conjuncts(where));
        conditions.AddRange(read.Joins.SelectMany(j => Conjuncts(j.SearchCondition)));
        return scope.Sources.All(s => s.Target is not TableTarget { Table: var table }
            || SchemaRules.EnforcedKeys(table).Any(k => k.Columns.All(c => conditions.Exists(condition => Compares(condition, s, c)))))
            ? by
            : KeyedBy.Nothing;

        bool Compares(BooleanExpression condition, BoundSource source, string key)
        {
            bool IsKey(ScalarExpression? e) => e is not null && Typer.Strip(e) is ColumnReferenceExpression reference
                && binder.Resolve(reference, scope) is TableColumn column && ReferenceEquals(column.Source, source) && NameComparison.Folds(column.Column.Name, key);

            return condition switch
            {
                BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals } equals => IsKey(equals.FirstExpression) || IsKey(equals.SecondExpression),
                BooleanIsNullExpression { IsNot: false } isNull => IsKey(isNull.Expression),
                InPredicate { NotDefined: false, Subquery: null } among => IsKey(among.Expression),
                DistinctPredicate distinct => IsKey(distinct.FirstExpression) || IsKey(distinct.SecondExpression),
                _ => false,
            };
        }
    }

    /// <summary>
    /// Whether <paramref name="source"/>, a relation of one row at most for each row it is read for, may give that row twice: an <c>APPLY</c>'s right side that looks it up by a key it compares
    /// with that row's column, itself or as an inline function's argument (observed: An_apply_by_a_key_compared_with_a_column_returns_the_outer_row_twice). One of
    /// exactly one row is an aggregate the server drops, whichever the <c>APPLY</c>.
    /// </summary>
    private static bool IsRepeatedByApply(BoundSource source, LocalRelationValues values)
    {
        return source.Target switch
        {
            RelationTarget { Relation: DerivedTable } => OptionalOrOne() && values.LookedUp == KeyedBy.Column,
            RelationTarget { Relation: TableFunctionCall call } => (values.RepeatsItsCaller || (OptionalOrOne() && values.LookedUp != KeyedBy.Nothing)) && call.Syntax.Parameters.Any(ReadsColumn),
            _ => false,
        };

        bool OptionalOrOne() => source.Optional is not null || values.Rows == IrCardinality.One;
    }

    private static bool ReadsColumn(TSqlFragment fragment)
    {
        var read = new ColumnFinder();
        fragment.Accept(read);
        return read.Found.Count > 0;
    }

    private static IEnumerable<BoundSpecification> Specifications(BoundQuery query) => query switch
    {
        BoundSpecification specification => [specification],
        BoundParenthesis parenthesis => Specifications(parenthesis.Inner),
        BoundSetOperation operation => Specifications(operation.First).Concat(Specifications(operation.Second)),
    };

    /// <summary>
    /// What a query's clauses read from outside it, each name taken in the scope of the query it is written in, so that a nested query's name for a
    /// source or a column hides the outer one only there; and the joins of the query's own FROM.
    /// </summary>
    private sealed class OutsideReads(Binder binder, QueryScope query) : TSqlFragmentVisitor
    {
        private readonly HashSet<BoundSource> own = new(query.Sources, ReferenceEqualityComparer.Instance);
        private QueryScope scope = query;
        private int depth;

        public bool HasColumn { get; private set; }

        public bool HasVariable { get; private set; }

        public List<QualifiedJoin> Joins { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => HasColumn |= node.ColumnType != ColumnType.Wildcard && binder.Resolve(node, scope) switch
        {
            TableColumn table => !own.Contains(table.Source),
            RelationColumn relation => !own.Contains(relation.Source),
            UnlistedColumn unlisted => !own.Contains(unlisted.Source),
            _ => false,
        };

        public override void Visit(VariableReference node) => HasVariable = true;

        public override void Visit(QualifiedJoin node)
        {
            if (depth == 0)
                Joins.Add(node);
        }

        public override void ExplicitVisit(ScalarSubquery node) => Read(binder.Bind(node.QueryExpression, scope, scope.Names));

        public override void ExplicitVisit(QueryDerivedTable node)
        {
            // One that a PIVOT reads is a source of the operator's own scope, not of this one, so it is taken to read something from outside.
            if (scope.Sources.Select(s => s.Target).OfType<RelationTarget>().Select(t => t.Relation).OfType<DerivedTable>().FirstOrDefault(d => ReferenceEquals(d.Syntax, node)) is { } derived)
                Read(derived.Query);
            else
                HasColumn = true;
        }

        private void Read(BoundQuery nested)
        {
            var outer = scope;
            depth++;
            foreach (var specification in Specifications(nested))
            {
                scope = specification.Scope;
                own.UnionWith(scope.Sources);
                specification.Query.AcceptChildren(this);
            }

            scope = outer;
            depth--;
        }
    }

    /// <summary>
    /// The scalar subqueries a query computes for its own rows: none inside another, in a derived table, or read by <c>EXISTS</c>, <c>IN</c>, <c>ANY</c> or
    /// <c>ALL</c>; nor in an assignment, whose variable takes the last row's value however many there are.
    /// </summary>
    private sealed class SubqueryFinder : TSqlFragmentVisitor
    {
        public List<ScalarSubquery> Found { get; } = [];

        public override void ExplicitVisit(ScalarSubquery node) => Found.Add(node);

        public override void ExplicitVisit(QueryDerivedTable node)
        {
        }

        public override void ExplicitVisit(SelectSetVariable node)
        {
        }

        public override void ExplicitVisit(ExistsPredicate node)
        {
        }

        public override void ExplicitVisit(InPredicate node)
        {
            node.Expression.Accept(this);
            foreach (var value in node.Values)
                value.Accept(this);
        }

        public override void ExplicitVisit(SubqueryComparisonPredicate node) => node.Expression.Accept(this);
    }
}
