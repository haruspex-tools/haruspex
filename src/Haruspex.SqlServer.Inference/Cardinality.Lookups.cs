using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Lookups the server may make by a scan with nothing in the source to say so: a join, an APPLY and a subquery that
// each look a row up by a key, for each row of the query they are in. The server knows the row is one at most, so it doesn't check, and a scan
// that meets it twice gives the outer row twice. docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md; README.md in this folder, "A scan that nothing asks for".
internal sealed partial class Cardinality
{
    /// <summary>
    /// The first subquery or scalar function call of <paramref name="query"/> that may repeat its rows, or null: one that looks up a row by a key it compares with a column from
    /// outside it (<see cref="LookedUp(BoundQuery, ReadScope, bool, bool, bool)"/>). Where it is written doesn't matter, and neither does a GROUP BY, which the server drops over a key of the outer row
    /// (observed: A_group_by_of_a_key_gives_the_group_twice_for_a_subquery_in_its_where). An aggregate over the whole query is computed, so what WHERE and FROM read is one row after
    /// it; that holds for the rows of this query alone, and not for a query that reads it for each of its own rows (observed: An_aggregate_that_runs_for_an_outer_row_gives_that_row_twice).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    /// <param name="isForEachRow">Whether a query reads it for each of its own rows, so that no aggregate stands for what its WHERE and FROM look up.</param>
    /// <param name="isStatement">Whether it is a statement's own query, which no other reads.</param>
    internal TSqlFragment? RepeatedBySubquery(QuerySpecification query, ReadScope scope, bool isForEachRow = false, bool isStatement = false)
    {
        var whole = !isForEachRow && query.GroupByClause is null && query.SelectElements.Any(HasAnyAggregate);
        var finder = new SubqueryFinder(whole);
        foreach (var element in query.SelectElements)
            element.Accept(finder);
        query.HavingClause?.Accept(finder);
        query.OrderByClause?.Accept(finder);
        if (!whole)
        {
            query.WhereClause?.Accept(finder);
            query.FromClause?.Accept(finder);
        }

        return finder.Found.Find(f => f.Node switch
        {
            ScalarSubquery subquery => ForClauses.Of(subquery.QueryExpression) is null && !(isStatement && query.FromClause is null && IsOneAggregate(subquery, query)) && LookedUp(binder.Bind(subquery.QueryExpression, scope.Bound, scope.Names), scope, f.IsTest) == KeyedBy.Column,
            FunctionCall call => IsByColumn(LookedUpBy(call, scope, scope.Bound), call.Parameters),
            _ => false,
        }).Node;
    }

    /// <summary>
    /// Whether <paramref name="subquery"/> of <paramref name="query"/>, a statement's own with no FROM, is one aggregate that the server has to compute, so that a row it reads twice is still one value (observed:
    /// An_aggregate_in_a_query_with_no_from_gives_one_row_though_its_scan_meets_the_row_twice). The server drops an aggregate over one row for each key of an outer row, and here there is none.
    /// It also drops a <c>COUNT</c> that is compared, for a test of whether there is any row (A_count_that_is_compared_is_read_as_a_test), so that one counts only as a whole column of the
    /// result; and one over no groups gives no row, so a <c>GROUP BY</c> or a <c>HAVING</c> leaves nothing to compute. An <c>ORDER BY</c>
    /// is computed after the aggregate, for its one row, and a lookup in one gives that row twice. One row needs no order and no limit, so a subquery with an <c>ORDER BY</c>, a <c>TOP</c> or an <c>OFFSET</c> isn't one of these.
    /// </summary>
    internal static bool IsOneAggregate(ScalarSubquery subquery, QuerySpecification query)
    {
        if (subquery.QueryExpression is not QuerySpecification
            {
                GroupByClause: null, HavingClause: null, OrderByClause: null, TopRowFilter: null, OffsetClause: null, WindowClause: null,
                SelectElements: [SelectScalarExpression { Expression: var value } element],
            }
            || !HasAnyAggregate(element))
        {
            return false;
        }

        // What stands beside the aggregate is read for its one row.
        var beside = new SubqueryFinder(isWhole: true);
        element.Accept(beside);
        if (beside.Found.Exists(f => f.Node is not FunctionCall { CallTarget: null }))
            return false;

        var aggregates = new AggregateFinder();
        element.Accept(aggregates);
        return !aggregates.Found.Exists(IsCount)
            || (Typer.Strip(value) is FunctionCall && query.SelectElements.OfType<SelectScalarExpression>().Any(e => ReferenceEquals(Typer.Strip(e.Expression), subquery)));

        static bool IsCount(FunctionCall call) =>
            BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is var function && (function == AggregateFunctions.Count || function == AggregateFunctions.CountBig);
    }

    /// <summary>Whether a function that looks a row up by <paramref name="by"/> does so by a column, given <paramref name="arguments"/>.</summary>
    private static bool IsByColumn(KeyedBy by, IEnumerable<ScalarExpression> arguments) => by == KeyedBy.Column || (by == KeyedBy.Variable && arguments.Any(ReadsColumn));

    /// <summary>Whether a statement read in <paramref name="scope"/> may read what isn't committed.</summary>
    private bool ReadsUncommitted(ReadScope scope) => read.MayRepeat || scope.State.ReadUncommitted;

    private static bool HasAnyAggregate(SelectElement element)
    {
        var aggregates = new AggregateFinder();
        element.Accept(aggregates);
        return aggregates.Found.Count > 0;
    }

    /// <summary>
    /// What from outside <paramref name="query"/>, which is read for each row of another, it looks up a row by a whole key with, so that a scan may repeat the outer row; the most that varies.
    /// Any table in it counts, at any depth, since the server reads the whole as one query and moves a join out of an aggregate, a DISTINCT or a filter
    /// (observed: An_aggregate_that_runs_for_an_outer_row_gives_that_row_twice). So this lists what is safe and not what isn't (<see cref="OutsideLookups"/>).
    /// </summary>
    /// <param name="query">The query, bound.</param>
    /// <param name="scope">What the statement reads under, and what its CTEs hold.</param>
    /// <param name="isTest">Whether <c>EXISTS</c>, <c>IN</c>, <c>ANY</c> or <c>ALL</c> reads it.</param>
    /// <param name="isRelation">Whether it is read by a name, so that a condition elsewhere may fix a row of any table in it.</param>
    /// <param name="isPlain">Whether it is a plain lookup and a statement's own, or is read by a name in one that is (<see cref="CountedAs.Plain"/>).</param>
    internal KeyedBy LookedUp(BoundQuery query, ReadScope scope, bool isTest = false, bool isRelation = false, bool isPlain = false) =>
        new OutsideLookups(this, scope, isPlain).Of(query, isTest, isRelation);

    /// <summary>
    /// What a scalar function's body looks a row up with: the server inlines the body into the query, where it is as a subquery in its place (observed:
    /// A_scalar_function_whose_value_is_a_lookup_gives_the_callers_row_twice). <see cref="KeyedBy.Variable"/> where that is its parameters alone, so by what a call gives it, and
    /// <see cref="KeyedBy.Column"/> where it is so whatever it is given (observed: A_scalar_function_with_a_lookup_of_its_own_gives_the_callers_row_twice_whatever_it_is_given), or can't be told.
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">What the statement reads under.</param>
    /// <param name="bound">Where the call is written, which may be a query nested in the statement's.</param>
    private KeyedBy LookedUpBy(FunctionCall call, ReadScope scope, QueryScope bound)
    {
        if (!MayCallFunction(call, scope, bound))
            return KeyedBy.Nothing;

        // Called with its database's name, it is inlined alike, and which database that is isn't known (observed: A_scalar_function_called_with_a_databases_name_gives_the_callers_row_twice).
        if (FunctionSummaries.Callee(call) is not { } callee)
            return KeyedBy.Column;
        var uncommitted = ReadsUncommitted(scope);

        // Its body is a part of the query, and so are its scans, which are assumed to repeat nothing where they read what is committed now.
        if (summaries.Assumed.ScansFindEachKeyOnce && !uncommitted && model.FindFunction(callee) is ScalarFunction called && !summaries.UncommittedReaders.May(called))
            return KeyedBy.Nothing;
        return summaries.LookedUpBy(callee, uncommitted, () => model.FindFunction(callee) switch
        {
            ScalarFunction { Redefinition: null, Body: ClrBody } => KeyedBy.Nothing,
            ScalarFunction { Redefinition: null, Body: SqlBody { Statements: var statements } } function =>
                new Typer(model, function.Span, SchemaSearch.Within(function), summaries, read: new RowsRead(Uncommitted: uncommitted), ansiNullsOff: function.AnsiNullsOff).BodyLookedUp(function, statements),
            _ => KeyedBy.Column,
        });
    }

    /// <summary>
    /// Whether a call written <c>schema.name(…)</c> or <c>database.schema.name(…)</c> may be a function's, as it is unless the name before it is surely a column's whose type has the method
    /// (observed: A_method_hides_a_function_only_by_its_exact_name_and_arguments).
    /// </summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">What the statement's sources hold.</param>
    /// <param name="bound">Where the call is written; null where that isn't bound, and it may then be a function's whatever its name.</param>
    internal bool MayCallFunction(FunctionCall call, ReadScope? scope, QueryScope? bound)
    {
        if (call.CallTarget is not MultiPartIdentifierCallTarget { MultiPartIdentifier: { Count: 1 or 2 } parts } || Typer.AsColumn(parts) is not { } column)
            return false;
        if (bound is null)
            return true;
        var named = binder.Resolve(column, bound);
        return named is Unresolved || !DefinitionReads.IsSurely(named, column, model) || !Has(named switch
        {
            TableColumn { Column.Type: { } type } => TypeMethods.Of(type),
            RelationColumn { Relation: XmlNodesCall } => TypeMethods.Xml,
            RelationColumn { Ordinal: >= 0 and var at, Source: var source } when scope is not null && scope.Sources.TryGetValue(source, out var held) && held.Values is { } values && at < values.Count => Typer.TypeWithMethods(values[at]),
            _ => summaries.OperandTypes.Of(named, binder)?.Type?.Type == BuiltInType.Xml ? TypeMethods.Xml : null,
        });

        bool Has(string? type) => TypeMethods.Has(type, call.FunctionName.Value, call.Parameters.Count);
    }

    /// <summary>The same for a body's statements, whose queries and calls are each asked; a FOR JSON or FOR XML query among them looks up nothing for the caller's row.</summary>
    internal KeyedBy BodyLookedUp(ScalarFunction function, TSqlFragment statements)
    {
        var names = NameEnvironment.Empty.WithDeclarations(binder.Declarations(function.Parameters));
        var scope = ReadScope.Statement(names, FlowState.Start([]));
        var body = new BodyReads();
        statements.Accept(body);
        if (body.HasOther)
            return KeyedBy.Column;

        // A parameter the body assigns is as a variable of its own from there: the server puts what it was given in the caller's query with the rest
        // (observed: A_scalar_function_with_a_lookup_of_its_own_gives_the_callers_row_twice_whatever_it_is_given).
        var assigned = function.Parameters.Select(p => new LocalName(p.Name)).Where(IsAssigned).ToHashSet();

        // A query that reads a table may be dropped into the caller's whatever it looks up, so it counts as one by the parameters.
        var level = body.HasQuery ? KeyedBy.Variable : KeyedBy.Nothing;
        foreach (var (query, isTest) in body.Queries)
        {
            if (ReadsOwnVariable(query))
                return KeyedBy.Column;
            level = Greater(level, LookedUp(binder.Bind(query, null, names), scope, isTest));
        }

        foreach (var call in body.Calls)
        {
            // Outside the queries: a variable of the body's own may hold what a query found.
            var by = LookedUpBy(call, scope, scope.Bound);
            level = Greater(level, by == KeyedBy.Variable && body.HasQuery && call.Parameters.Any(ReadsOwnVariable) ? KeyedBy.Column : by);
        }

        return level;

        static KeyedBy Greater(KeyedBy a, KeyedBy b) => a > b ? a : b;

        bool ReadsOwnVariable(TSqlFragment read)
        {
            var variables = new ReadVariables();
            read.Accept(variables);
            return variables.Found.Any(v => Binder.Resolve(v, names) is not ParameterVariable parameter || assigned.Contains(parameter.Name));
        }

        bool IsAssigned(LocalName parameter)
        {
            var assignments = new ParameterAssignments(parameter, v => Binder.Resolve(v, names));
            statements.Accept(assignments);
            return assignments.Found;
        }
    }

    /// <summary>The variables a query reads, and not those it assigns.</summary>
    private sealed class ReadVariables : TSqlFragmentVisitor
    {
        public List<VariableReference> Found { get; } = [];

        public override void Visit(VariableReference node) => Found.Add(node);

        public override void ExplicitVisit(SelectSetVariable node) => node.Expression?.Accept(this);
    }

    /// <summary>The queries of a scalar function's body and the calls outside them.</summary>
    private sealed class BodyReads : TSqlFragmentVisitor
    {
        /// <summary>Whether a query of it reads a table or another relation.</summary>
        public bool HasQuery { get; private set; }

        /// <summary>Whether it reads one in a way not modelled here: with a CTE, or outside a query.</summary>
        public bool HasOther { get; private set; }

        public List<(QueryExpression Query, bool IsTest)> Queries { get; } = [];

        public List<FunctionCall> Calls { get; } = [];

        private void Add(QueryExpression query, bool isTest)
        {
            if (ForClauses.Of(query) is not null)
                return;
            var from = new FromFinder();
            query.Accept(from);
            HasQuery |= from.Found;
            Queries.Add((query, isTest));
        }

        public override void ExplicitVisit(ScalarSubquery node) => Add(node.QueryExpression, false);

        public override void ExplicitVisit(ExistsPredicate node) => Add(node.Subquery.QueryExpression, true);

        public override void ExplicitVisit(SelectStatement node)
        {
            HasOther |= node.WithCtesAndXmlNamespaces is not null;
            Add(node.QueryExpression, false);
        }

        public override void Visit(FromClause node) => HasOther = true;

        public override void Visit(FunctionCall node) => Calls.Add(node);
    }

    private sealed class FromFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(FromClause node) => Found = true;
    }

    /// <summary>
    /// Whether <paramref name="source"/>, read for each row of another, may give that row twice: an <c>APPLY</c>'s right side that looks a row up by a key it compares
    /// with that row's column, itself or as an inline function's argument (observed: An_apply_by_a_key_compared_with_a_column_returns_the_outer_row_twice, and for a
    /// <c>CROSS APPLY</c>, which was seen to with a third table, An_inner_join_of_three_tables_can_return_a_row_twice). It is then one row for none, and no key of it is one.
    /// </summary>
    private static bool IsRepeatedByApply(BoundSource source, LocalRelationValues values) =>
        source.Target switch
        {
            RelationTarget { Relation: DerivedTable } => values.LookedUp == KeyedBy.Column,
            RelationTarget { Relation: TableFunctionCall call } => IsByColumn(values.LookedUp, call.Syntax.Parameters),
            _ => false,
        };

    private static bool ReadsColumn(TSqlFragment fragment)
    {
        var read = new ColumnFinder();
        fragment.Accept(read);
        return read.Found.Count > 0;
    }

    internal static IEnumerable<BoundSpecification> Specifications(BoundQuery query) => query switch
    {
        BoundSpecification specification => [specification],
        BoundParenthesis parenthesis => Specifications(parenthesis.Inner),
        BoundSetOperation operation => Specifications(operation.First).Concat(Specifications(operation.Second)),
    };

    /// <summary>
    /// The subqueries and calls a query computes for its own rows: none inside another subquery or in a derived table; nor in an assignment, whose variable takes the last row's
    /// value however many there are. Those read by <c>EXISTS</c>, <c>IN</c>, <c>ANY</c> or <c>ALL</c> are marked as tests.
    /// </summary>
    /// <param name="isWhole">Whether the query is one aggregate, whose arguments are then read before its one row.</param>
    private sealed class SubqueryFinder(bool isWhole) : TSqlFragmentVisitor
    {
        public List<(TSqlFragment Node, bool IsTest)> Found { get; } = [];

        public override void ExplicitVisit(ScalarSubquery node) => Found.Add((node, false));

        public override void ExplicitVisit(QueryDerivedTable node)
        {
        }

        public override void ExplicitVisit(SelectSetVariable node)
        {
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            if (isWhole && Typer.IsAggregate(node))
                return;
            Found.Add((node, false));
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(ExistsPredicate node) => Found.Add((node.Subquery, true));

        public override void ExplicitVisit(InPredicate node)
        {
            node.Expression.Accept(this);
            foreach (var value in node.Values)
                value.Accept(this);
            if (node.Subquery is { } subquery)
                Found.Add((subquery, true));
        }

        public override void ExplicitVisit(SubqueryComparisonPredicate node)
        {
            node.Expression.Accept(this);
            Found.Add((node.Subquery, true));
        }
    }
}
