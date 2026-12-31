using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// One query specification of a view or an inline function, read for whether SQL Server surely accepts it (<see cref="AcceptedQueries"/>): its sources, its
/// clauses, and which columns each clause may read, which depends on whether its rows are grouped.
/// </summary>
/// <param name="queries">What reads the module.</param>
/// <param name="query">The query.</param>
/// <param name="around">The query it stands in, whose columns it may read too; null for none.</param>
/// <param name="isValue">Whether it stands in an expression, whose other strings may meet its columns.</param>
internal sealed class AcceptedQuery(AcceptedQueries queries, BoundSpecification query, AcceptedQuery? around, bool isValue) : IExpressionPlace
{
    private static readonly BuiltInFunction[] Aggregates = [AggregateFunctions.Count, AggregateFunctions.CountBig, AggregateFunctions.Sum, AggregateFunctions.Avg, AggregateFunctions.Min, AggregateFunctions.Max];
    private static readonly BuiltInFunction[] Rankings = [WindowFunctions.RowNumber, WindowFunctions.Rank, WindowFunctions.DenseRank];

    private readonly QueryScope scope = query.Scope;

    /// <summary>The columns the rows are grouped by; null while a clause that reads the rows themselves is read, and in an ungrouped query.</summary>
    private List<ColumnRead>? groups;

    /// <summary>Whether an aggregate may stand here: in the select list and <c>HAVING</c>, in no other aggregate.</summary>
    private bool mayAggregate;

    /// <summary>Whether a ranking function may: in the select list, in no aggregate.</summary>
    private bool mayRank;

    /// <summary>Whether an aggregate's argument is being read, which may hold no subquery (130), and where another query's column would make the aggregate that query's.</summary>
    private bool inAggregate;

    /// <summary>A column of a source: a table's, or the one at a place of a relation's.</summary>
    private readonly record struct ColumnRead(BoundSource Source, Column? Column, int Ordinal)
    {
        public static ColumnRead? Of(Resolution read) => read switch
        {
            TableColumn { Source: var source, Column: var column } => new(source, column, 0),
            RelationColumn { Source: var source, Ordinal: >= 0 and var ordinal } => new(source, null, ordinal),
            _ => null,
        };
    }

    /// <summary>Whether the server surely accepts the query.</summary>
    public bool IsAccepted()
    {
        var written = query.Query;
        return written is { ForClause: null, WindowClause: null } && IsLiteral(written.TopRowFilter) && IsPaged(written) && AreAccepted(written.FromClause)
            && (written.WhereClause is null or { Cursor: null, SearchCondition: not null }) && (written.WhereClause is null || IsHeld(written.WhereClause.SearchCondition, Within(scope)))
            && IsGrouped(written) && IsSelected(written) && IsSorted(written);
    }

    /// <summary>What reads an expression of this query, in <paramref name="read"/>.</summary>
    private AcceptedExpressions Within(QueryScope read) => new(queries.Types, queries.Model, queries.Binder, read, this);

    /// <summary>Whether a condition is accepted, each it joins with <c>AND</c> by itself, since no string of one meets another's.</summary>
    private bool IsHeld(BooleanExpression condition, AcceptedExpressions here) => condition switch
    {
        BooleanParenthesisExpression inner => IsHeld(inner.Expression, here),
        BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } both => IsHeld(both.FirstExpression, here) && IsHeld(both.SecondExpression, here),
        _ => queries.Alone(() => here.IsAccepted(condition)),
    };

    /// <summary>Whether a <c>TOP</c> is of a whole number, written out.</summary>
    private static bool IsLiteral(TopRowFilter? top) => top is null || (top is { Percent: false, WithTies: false } && Inner(top.Expression) is IntegerLiteral);

    /// <summary>
    /// Whether <c>OFFSET</c> and <c>FETCH</c>, if the query has them, are of whole numbers an <c>int</c> holds, written out, with no <c>TOP</c> (10741). A <c>FETCH</c> takes one row or
    /// more (10744).
    /// </summary>
    private static bool IsPaged(QuerySpecification written) => written.OffsetClause is not { } page
        || (written is { TopRowFilter: null, OrderByClause: not null } && !page.WithApproximate && Inner(page.OffsetExpression) is IntegerLiteral
            && (page.FetchExpression is null || (Inner(page.FetchExpression) is IntegerLiteral { Value: var rows } && rows.Any(c => c != '0'))));

    private static ScalarExpression Inner(ScalarExpression expression) => expression is ParenthesisExpression inner ? Inner(inner.Expression) : expression;

    // ---- sources -----------------------------------------------------------------------------------------------------------

    private bool AreAccepted(FromClause? from) => from is null || (from.PredictTableReference is null or { Count: 0 } && scope.SourcesDiffer(queries.Model.Names) && from.TableReferences.All(IsAccepted));

    private bool IsAccepted(TableReference reference) => reference switch
    {
        QualifiedJoin { JoinHint: JoinHint.None } join => IsAccepted(join.FirstTableReference) && IsAccepted(join.SecondTableReference) && IsHeld(join.SearchCondition, Within(scope.Under(join))),
        UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossJoin or UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply } join =>
            IsAccepted(join.FirstTableReference) && IsAccepted(join.SecondTableReference),
        JoinParenthesisTableReference parenthesis => IsAccepted(parenthesis.Join),
        NamedTableReference named => IsAccepted(named),
        QueryDerivedTable => Relation(reference) is DerivedTable derived && queries.AreNamed(derived.Columns) && queries.Alone(() => queries.IsAccepted(derived.Query, this)),
        SchemaObjectFunctionTableReference call => Relation(reference) is TableFunctionCall { Callee: KnownCallee { Function: InlineFunction function } } called && IsAccepted(call, function, called.Arguments),
        _ => false,
    };

    private RelationSymbol? Relation(TableReference reference) => (Target(reference) as RelationTarget)?.Relation;

    private SourceTarget? Target(TableReference reference) => scope.SourcesUnder(reference) is [{ ThroughSynonym: false } source] && !source.IsSystemView(queries.Model) ? source.Target : null;

    /// <summary>Whether a table, view or CTE is read as it is, or with <c>NOLOCK</c> alone.</summary>
    private bool IsAccepted(NamedTableReference named)
    {
        var parts = StatementNames.Parts(named);
        if (parts > 2 || named is not { TableSampleClause: null, TemporalClause: null, ForPath: false } || !(named.TableHints is [] or [{ HintKind: TableHintKind.NoLock }]))
            return false;
        var isNamedInFull = parts == 2 || !queries.IsBound;
        return Target(named) switch
        {
            TableTarget => isNamedInFull,
            RelationTarget { Relation: ViewRelation { View: var view } } => isNamedInFull && (view.Options.IsSchemaBound || !queries.IsBound),
            RelationTarget { Relation: CommonTable { IsRecursive: false } } => true,
            _ => false,
        };
    }

    /// <summary>Whether a call of an inline function gives each of its parameters a value the server converts to its type.</summary>
    private bool IsAccepted(SchemaObjectFunctionTableReference call, InlineFunction function, QueryScope arguments)
    {
        if (call is not { ForPath: false, Columns.Count: 0, SchemaObject.Count: 2 } || (queries.IsBound && !function.Options.IsSchemaBound) || call.Parameters.Count != function.Parameters.Count)
            return false;
        var given = Within(arguments);
        return call.Parameters.Zip(function.Parameters).All(p => queries.Alone(() => given.IsAccepted(p.First)) && AcceptedExpressions.Converts(given.TypeOf(p.First), queries.Types.Of(p.Second.Type)));
    }

    // ---- clauses -----------------------------------------------------------------------------------------------------------

    /// <summary>Whether <c>GROUP BY</c> is of the query's own columns, and <c>HAVING</c> accepted. What is read after is then read of the groups.</summary>
    private bool IsGrouped(QuerySpecification written)
    {
        var by = new List<ColumnRead>();
        if (written.GroupByClause is { } grouping)
        {
            if (grouping is not { All: false, GroupByOption: GroupByOption.None })
                return false;
            foreach (var item in grouping.GroupingSpecifications)
            {
                if (item is not ExpressionGroupingSpecification { DistributedAggregation: false, Expression: ColumnReferenceExpression column } || Compared(column) is not { } read || !IsOwn(read.Source))
                    return false;
                by.Add(read);
            }
        }

        if (written.GroupByClause is not null || written.HavingClause is not null || CallsAggregate.In(written))
            groups = by;
        mayAggregate = true;
        return written.HavingClause is null || IsHeld(written.HavingClause.SearchCondition, Within(scope));
    }

    private bool IsSelected(QuerySpecification written)
    {
        mayRank = true;
        var isDistinct = written.UniqueRowFilter == UniqueRowFilter.Distinct;
        foreach (var element in written.SelectElements)
        {
            switch (element)
            {
                case SelectScalarExpression { Expression: var value } when Within(scope) is var here && queries.Alone(() => here.IsAccepted(value), unless: isValue) && (!isDistinct || (here.TypeOf(value) is { } type && (type.Type is null || AcceptedExpressions.IsPlain(type)))):
                    break;
                case SelectStarExpression star when groups is null && !queries.IsBound && queries.Binder.Star(star, scope) is ExpandedStar { Columns: { Count: > 0 } columns } && columns.All(c => ColumnRead.Of(c.Column) is { } read && IsOwn(read.Source))
                    && (!isDistinct || queries.Types.Starred(star, scope, queries.Binder)?.All(t => t is not null && AcceptedExpressions.IsPlain(t)) == true):
                    break;
                default:
                    return false;
            }
        }

        mayRank = false;
        mayAggregate = false;
        return true;
    }

    /// <summary>
    /// Whether <c>ORDER BY</c> stands with a <c>TOP</c> or an <c>OFFSET</c> (1033) and is of columns, none of them twice (169), and with a <c>DISTINCT</c> all of them the select list's (145).
    /// </summary>
    private bool IsSorted(QuerySpecification written)
    {
        if (written.OrderByClause is not { OrderByElements: var items })
            return true;
        if (written is { TopRowFilter: null, OffsetClause: null })
            return false;
        var sorted = new List<ColumnRead>();
        foreach (var item in items)
        {
            if (item.Expression is not ColumnReferenceExpression column)
                return false;
            var (isListed, listed) = StatementNames.SelectListColumn(written, column, queries.Model.Names);
            if ((isListed ? listed?.Expression as ColumnReferenceExpression : column) is not { } sorting || Compared(sorting) is not { } read || sorted.Contains(read))
                return false;
            sorted.Add(read);
        }

        return written.UniqueRowFilter != UniqueRowFilter.Distinct || sorted.TrueForAll(s => Listed(written).Contains(s));
    }

    /// <summary>The columns the select list gives as they are, or by a star.</summary>
    private IEnumerable<ColumnRead> Listed(QuerySpecification written) => written.SelectElements.SelectMany(IEnumerable<Resolution> (e) => e switch
    {
        SelectScalarExpression { Expression: ColumnReferenceExpression column } => [queries.Binder.Resolve(column, scope)],
        SelectStarExpression star when queries.Binder.Star(star, scope) is ExpandedStar { Columns: var columns } => columns.Select(c => c.Column),
        _ => [],
    }).Select(ColumnRead.Of).OfType<ColumnRead>();

    /// <summary>The column that is read to be sorted or grouped by, of a type the server compares; null where either is in doubt.</summary>
    private ColumnRead? Compared(ColumnReferenceExpression column) =>
        Within(scope) is var here && queries.Alone(() => here.IsAccepted(column)) && here.TypeOf(column) is { Type: not null } type && AcceptedExpressions.IsPlain(type) ? ColumnRead.Of(queries.Binder.Resolve(column, scope)) : null;

    // ---- what an expression holds ------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public bool MayRead(ColumnReferenceExpression column, QueryScope scope, Resolution read) =>
        column.ColumnType == ColumnType.Regular && StatementNames.Parts(column) <= 2 && ColumnRead.Of(read) is { } found && MayRead(found) && queries.IsOfOneCollation(column, scope);

    /// <summary>Whether a column may be read here, or in the queries around this one where it is theirs.</summary>
    private bool MayRead(ColumnRead read) => IsOwn(read.Source) ? groups is null || groups.Contains(read) : !inAggregate && around?.MayRead(read) == true;

    private bool IsOwn(BoundSource source) => scope.Sources.Contains(source);

    /// <inheritdoc/>
    public bool IsAccepted(ScalarSubquery subquery, QueryScope scope, bool ofOneColumn)
    {
        if (inAggregate)
            return false;
        var bound = queries.Binder.Bind(subquery.QueryExpression, scope, scope.Names);
        return (!ofOneColumn || bound.Names is { Count: 1 }) && queries.IsAccepted(bound, this, isValue: true);
    }

    /// <inheritdoc/>
    public bool? IsAccepted(FunctionCall call, AcceptedExpressions around)
    {
        if (Typer.TypingOf(call)?.Function is not { } function)
            return false;
        if (Rankings.Contains(function))
        {
            return mayRank && call is { Parameters.Count: 0, OverClause: { WindowName: null, WindowFrameClause: null, OrderByClause.OrderByElements: var sorted } over } && CallClauses.Of(call) == Clause.Over
                && over.Partitions.All(IsCompared) && sorted.All(s => IsCompared(s.Expression));
        }

        if (!Aggregates.Contains(function))
            return null;
        if (!mayAggregate || CallClauses.Of(call) is not (Clause.None or Clause.Distinct) || call.Parameters is not [var argument])
            return false;
        if (argument is ColumnReferenceExpression { ColumnType: ColumnType.Wildcard })
            return CallClauses.Of(call) == Clause.None && (function == AggregateFunctions.Count || function == AggregateFunctions.CountBig);

        // Its argument is read of the rows, not of the groups.
        var (outside, ranks) = (groups, mayRank);
        (groups, mayRank, mayAggregate, inAggregate) = (null, false, false, true);
        var accepted = around.IsAccepted(argument) && around.TypeOf(argument) is { Type: { } type } given && AcceptedExpressions.IsPlain(given)
            && (function == AggregateFunctions.Count || function == AggregateFunctions.CountBig
                || (type.Type != BuiltInType.Bit && (function == AggregateFunctions.Min || function == AggregateFunctions.Max || type.IsNumber)));
        (groups, mayRank, mayAggregate, inAggregate) = (outside, ranks, true, false);
        return accepted;

        bool IsCompared(ScalarExpression expression) => expression is ColumnReferenceExpression column && Compared(column) is not null;
    }

    /// <summary>Finds an aggregate of a query's own select list, in none of its subqueries.</summary>
    private sealed class CallsAggregate : TSqlFragmentVisitor
    {
        private bool found;

        public static bool In(QuerySpecification query)
        {
            var finder = new CallsAggregate();
            foreach (var element in query.SelectElements)
                element.Accept(finder);
            return finder.found;
        }

        public override void ExplicitVisit(ScalarSubquery node)
        {
            // Its aggregates are its own.
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            found |= Typer.TypingOf(node)?.Function is { } function && Aggregates.Contains(function);
            base.ExplicitVisit(node);
        }
    }
}
