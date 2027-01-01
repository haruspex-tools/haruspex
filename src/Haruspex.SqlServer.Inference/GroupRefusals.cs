using System.Globalization;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because of which columns the clauses of one query read together: a <c>GROUP BY</c> item without a column, a
/// column read beside a group that doesn't have it, a <c>DISTINCT</c> sorted by what it doesn't select, and the queries and the <c>ORDER BY</c>
/// of a set operation (observed: <c>RefusedClauseObservationTests</c>). <see cref="ExpressionsAtCreate"/> gives it each query once its expressions have been gone through.
/// </summary>
/// <remarks>Nothing is said where a column of the clause isn't surely bound: the server refuses the name first, or takes it for another.</remarks>
/// <param name="types">The types of its operands.</param>
/// <param name="reads">The columns and aggregates its expressions read.</param>
/// <param name="binder">The binder of the module.</param>
/// <param name="model">The project's, for how names compare and its declared level.</param>
internal sealed class GroupRefusals(OperandTypes types, ColumnReads reads, Binder binder, DatabaseModel model)
{
    private readonly bool observed = ModuleRefusal.ObservedAt(model.CompatibilityLevel);
    private readonly Dictionary<BoundQuery, int[]> widthsOf = new(ReferenceEqualityComparer.Instance);

    /// <summary>What refuses one query, all that it holds gone through.</summary>
    /// <param name="query">The query.</param>
    /// <param name="exists">Whether it is all an <c>EXISTS</c> has, which doesn't read a star's columns.</param>
    /// <param name="paths">What was found of the path in a call of one of XML's methods, and the call.</param>
    /// <param name="found">What is found so far.</param>
    public void Query(BoundSpecification query, bool exists, IReadOnlyDictionary<ModuleRefusal, FunctionCall> paths, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(found);
        if (!observed)
            return;
        var items = Items(query.Query.GroupByClause);
        Unsaid(query, found);
        foreach (var item in items)
            Item(item, query.Scope, found);
        var another = items.Any(IsCollatedConstant) || RefusesWindow(query.Query) || GroupsAnother(query, items);
        var ungrouped = another ? [] : Ungrouped(query, items, exists, found);
        UnreadPaths(query, items, ungrouped, paths, found);
        if (another)
            return;
        Distinct(query, found);
    }

    /// <summary>
    /// Notes where the server refuses a query for what haruspex doesn't say, so that nothing after it is called the first: a window function in its <c>WHERE</c> or <c>HAVING</c> (4108, or 8121 for a
    /// column in it), before what the window holds; an aggregate in its <c>WHERE</c> or a join (147); and one over the columns of two queries (8124).
    /// </summary>
    private void Unsaid(BoundSpecification query, List<PlacedRefusal> found)
    {
        foreach (var (call, _) in Windows(query.Query.WhereClause).Concat(Windows(query.Query.HavingClause)))
            Before(found, PlacedRefusal.MayBe(call, call.StartOffset));
        TSqlFragment?[] ungrouped = [query.Query.FromClause, query.Query.WhereClause];
        foreach (var aggregate in ungrouped.OfType<TSqlFragment>().SelectMany(c => reads.AggregatesIn(c, query.Scope)).Concat(reads.OverTwoQueries(query.Scope)))
            Before(found, PlacedRefusal.MayBe(aggregate, End(aggregate)));
    }

    // ---- GROUP BY ----------------------------------------------------------------------------------------------------------

    /// <summary>Every expression a <c>GROUP BY</c> groups by, those in a <c>ROLLUP</c>, a <c>CUBE</c> and <c>GROUPING SETS</c> too.</summary>
    private static List<ExpressionGroupingSpecification> Items(GroupByClause? clause)
    {
        var finder = new GroupItems();
        clause?.Accept(finder);
        return finder.Found;
    }

    private void Item(ExpressionGroupingSpecification item, QueryScope scope, List<PlacedRefusal> found)
    {
        var parts = Parts.Of(item.Expression);
        var shown = $"GROUP BY {FragmentText.OneLine(item.Expression)}";
        const string Remedy = "work it out in a derived table or an APPLY, and group by that one's column";
        if (parts.Subqueries is [var subquery, ..])
            found.Add(new PlacedRefusal(subquery, subquery.StartOffset, Why($"{shown} has a subquery", "144", Remedy)));
        foreach (var call in reads.AggregatesIn(item, scope))
            found.Add(new PlacedRefusal(call, End(call), Why($"{shown} has an aggregate", "144", Remedy)));

        // A window function and a method of an xml are refused for what they are (4108, 4148), a method of a CLR value isn't, and a number with a COLLATE for that (447).
        if (parts.Subqueries.Count > 0 || parts.Aggregates.Count > 0 || parts.HasWindow || parts.Methods.Exists(m => types.Clr(binder).TypeOf(m, scope) is null) || item.Expression is PrimaryExpression { Collation: not null })
            return;

        // A call refused for itself, wherever it stands, is refused for that and not for the item (302, 9844; observed: RefusedClauseObservationTests).
        if (parts.Calls.Exists(c => IsRefusedItself(c, scope)))
        {
            Before(found, PlacedRefusal.MayBe(item, ClauseRefusals.After(item)));
            return;
        }

        var columns = reads.In(item.Expression);
        if (columns.All(c => ColumnReads.SourceOf(c.To) is { } source && !scope.Sources.Contains(source)) && !parts.OtherColumns)
        {
            Before(found, item, ClauseRefusals.After(item), Why(
                $"{shown} has no column of its own query",
                "164",
                SortConstant.Of(item.Expression) is { Position: not null } ? "name the column to group by, since a number is no position there" : "group by a column of the query, or leave the item out"));
        }
    }

    /// <summary>Whether a call is one the server takes only in a column's default, a <c>NEWSEQUENTIALID</c>, or may be a <c>UNISTR</c> of a string that isn't national, which its collation decides.</summary>
    private bool IsRefusedItself(FunctionCall call, QueryScope scope) => Typer.TypingOf(call)?.Function is { } function
        && (function == ScalarFunctions.NewSequentialId
            || (function == ScalarFunctions.Unistr && call.Parameters is [var text, ..] && Bare(text) is not NullLiteral && types.Of(text, scope, binder) is not { Type.IsNational: true }));

    /// <summary>Whether an item is a constant with a <c>COLLATE</c>, which the server refuses for what it is (447, 164) before a column beside it.</summary>
    private bool IsCollatedConstant(ExpressionGroupingSpecification item) => item.Expression is PrimaryExpression { Collation: not null } && reads.In(item.Expression).Count == 0;

    /// <summary>Whether a <c>WHERE</c> or a <c>HAVING</c> has a window function, which the server refuses before a column beside it (4108).</summary>
    internal static bool RefusesWindow(QuerySpecification query) =>
        Windows(query.WhereClause).Count > 0 || Windows(query.HavingClause).Count > 0;

    /// <summary>Whether a call is a <c>GROUPING</c> or a <c>GROUPING_ID</c>.</summary>
    /// <param name="call">A call.</param>
    internal static bool IsGrouping(FunctionCall call) =>
        BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is { } function && (function == AggregateFunctions.Grouping || function == AggregateFunctions.GroupingId);

    /// <summary>
    /// Whether a <c>GROUPING</c> or a <c>GROUPING_ID</c> of the query may be of what it isn't grouped by, which the server refuses before a column beside it (8161): of anything
    /// but a column that is an item, or what is written as an item is.
    /// </summary>
    private bool GroupsAnother(BoundSpecification query, List<ExpressionGroupingSpecification> items)
    {
        var grouped = items.Select(i => Bare(i.Expression)).ToList();
        return Clauses(query.Query).SelectMany(c => reads.AggregatesIn(c.At, query.Scope)).Where(IsGrouping).SelectMany(a => a.Parameters).Select(Bare).Any(p => !grouped.Any(g => IsSame(g, p)));

        bool IsSame(ScalarExpression item, ScalarExpression of) => item is ColumnReferenceExpression && of is ColumnReferenceExpression
            ? reads.In(item) is [{ To: var one }] && reads.In(of) is [{ To: var other }] && ColumnReads.Same(one, other)
            : FragmentText.Normalised(item) == FragmentText.Normalised(of);
    }

    // ---- a column beside a group -------------------------------------------------------------------------------------------

    /// <summary>
    /// A column the select list, the <c>HAVING</c> or the <c>ORDER BY</c> reads outside every aggregate, where the query is grouped and no item it is
    /// grouped by has it. One that an item has only inside an expression may be read as that expression is, so nothing is said of it. Nor is anything of one that may be
    /// only NULL, but where it stands alone: the server takes it inside most expressions, as it takes a <c>NULL</c> written, and refuses it
    /// inside others (observed: <c>NullColumnObservationTests.A_column_that_is_only_null_is_refused_beside_a_group_where_it_stands_alone</c>).
    /// Nor is anything of a column the server may read as the expression that gives it, a computed one for example, where that may be what an item is (<see cref="MayBeAnother"/>).
    /// </summary>
    /// <returns>The columns that refuse it.</returns>
    private HashSet<ColumnReferenceExpression> Ungrouped(BoundSpecification query, List<ExpressionGroupingSpecification> items, bool exists, List<PlacedRefusal> found)
    {
        var refused = new HashSet<ColumnReferenceExpression>(ReferenceEqualityComparer.Instance);
        var specification = query.Query;
        var clauses = Clauses(specification);
        var known = specification.GroupByClause is not null || specification.HavingClause is not null;

        // Without either clause the server knows that a query is grouped once it comes to the first aggregate, and says so there.
        var first = known ? 0 : clauses.FindIndex(c => reads.AggregatesIn(c.At, query.Scope).Any());
        if (first < 0 || clauses.Any(c => reads.HasOddAggregate(c.At, query.Scope)))
            return refused;

        // Before that aggregate the server doesn't work a column away, but for one it is said of here only where it surely is read (observed: What_stands_before_the_first_aggregate_is_refused_at_it).
        if (!known && reads.AggregatesIn(clauses[first].At, query.Scope).MinBy(a => a.StartOffset) is { } grouping && clauses.Take(first + 1).Any(c => ReadsAway(query, c.At, grouping)))
            Before(found, PlacedRefusal.MayBe(grouping, End(grouping)));
        var grouped = items.SelectMany(i => reads.In(i.Expression)).Select(r => r.To).ToList();
        if (grouped.Any(g => ColumnReads.SourceOf(g) is null) || items.Any(i => Parts.Of(i.Expression).OtherColumns))
            return refused;
        var byExpression = items.Any(i => Bare(i.Expression) is not ColumnReferenceExpression);
        for (var i = 0; i < clauses.Count; i++)
        {
            var (at, clause) = clauses[i];
            var ungrouped = Outside(query, at, exists).Where(c => !grouped.Any(g => ColumnReads.Same(g, c.To)) && !(items.Count > 0 && MayBeAnother(c.To, byExpression)) && (StandsAlone(at, c.Column) || !types.MayBeOnlyNull(c.To, binder))).ToList();
            if (ungrouped.Count == 0)
                continue;
            refused.UnionWith(ungrouped.Select(c => c.Column).OfType<ColumnReferenceExpression>());

            // The first aggregate of a query without either clause has its error for the columns before it, in its own item too (observed: What_stands_before_the_first_aggregate_is_refused_at_it).
            var aggregate = known || i > first ? null : reads.AggregatesIn(clauses[first].At, query.Scope).MinBy(a => a.StartOffset);
            if (i == first && aggregate is not null)
            {
                var before = ungrouped.Where(c => c.Column is not null && c.Column.StartOffset < aggregate.StartOffset).ToList();
                if (before.Count == 0)
                    aggregate = null;
                else
                    ungrouped = before;
            }

            // What a window reads is looked at before its function's arguments are, what they read before what the function takes, and the rest once the whole item is gone through.
            var windows = aggregate is not null ? [] : Windows(at);
            var (call, sorts) = windows.FirstOrDefault(w => ungrouped.Any(c => c.Column is not null && Holds(w.Call, c.Column)));
            var over = sorts is null ? null : ungrouped.FirstOrDefault(c => c.Column is not null && Holds(sorts, c.Column)).Shown;

            // One in a subquery is found where its own item there ends, so it is placed by itself (observed: A_column_in_a_subquery_of_a_grouped_query_is_refused_at_the_end_of_its_item_there).
            if (aggregate is null)
            {
                var nested = Nested(at, ungrouped, windows);
                foreach (var (item, inIt) in nested)
                    found.Add(new PlacedRefusal(item, End(item), Refused(inIt.Shown)));
                ungrouped.RemoveAll(nested.SelectMany(n => ungrouped.Where(c => c.Column is not null && Holds(n.Item, c.Column))).ToHashSet().Contains);
            }

            if (ungrouped.Count > 0)
            {
                var column = over ?? (call is null ? ungrouped[0] : ungrouped.First(c => c.Column is not null && Holds(call, c.Column))).Shown;
                Place(Refused(column));
            }

            // The server converts what a query sets its variables to once it has gone through the select list.
            foreach (var converted in found.Where(f => f.At is SelectSetVariable set && !(aggregate is null && ReferenceEquals(set, at)) && !f.Unsaid && specification.SelectElements.Contains(set)).ToList())
                Before(found, PlacedRefusal.MayBe(converted.At, converted.Offset));

            ModuleRefusal Refused(string column) => Why(
                known ? $"its {clause} reads {column}, which is neither in the GROUP BY nor inside an aggregate" : $"its {clause} reads {column} beside an aggregate, without a GROUP BY",
                clause switch { "HAVING" => "8121", "ORDER BY" => "8127", _ => "8120" },
                specification.GroupByClause is null ? "group by it, or put it in an aggregate such as MAX" : "add it to the GROUP BY, or put it in an aggregate such as MAX");

            void Place(ModuleRefusal why)
            {
                if (call is not null && sorts is not null && over is not null)
                {
                    // A window's errors are all said where its function starts, so beside another it isn't told whether a column in a subquery comes first.
                    if (found.Exists(f => ReferenceEquals(f.At, call) && f.Offset == call.StartOffset) && Nested(sorts, ungrouped, []).Count > 0)
                        Before(found, PlacedRefusal.MayBe(call, call.StartOffset));
                    found.Add(new PlacedRefusal(call, call.StartOffset, why));
                }
                else if (call is null && aggregate is not null)
                {
                    found.Add(new PlacedRefusal(aggregate, End(aggregate), why));
                }
                else
                {
                    var (place, offset) = call is not null ? (call, End(call)) : (at, at is SelectSetVariable ? End(at) : ClauseRefusals.After(at));
                    Before(found, place, offset, why);
                }
            }
        }

        return refused;
    }

    /// <summary>
    /// Takes out what is said of the path in a call of one of XML's methods that reads a column in no group: once the server knows that the query is grouped it refuses the column, and doesn't come to
    /// the path (observed: <c>RefusedXmlMethodObservationTests</c>). It doesn't come to it either where it works such a column away, or takes it as only <c>NULL</c>, and then it may refuse nothing at all, so
    /// nothing is said there. Where the column isn't surely in no group for any other reason, the path's error stays, unless another comes first.
    /// A window has only its first error said, so with that taken out it isn't told what else it is refused for.
    /// </summary>
    private void UnreadPaths(BoundSpecification query, List<ExpressionGroupingSpecification> items, HashSet<ColumnReferenceExpression> ungrouped, IReadOnlyDictionary<ModuleRefusal, FunctionCall> paths, List<PlacedRefusal> found)
    {
        var clauses = Clauses(query.Query);
        var said = found.Where(f => paths.ContainsKey(f.Why) && clauses.Exists(c => Holds(c.At, f.At))).ToList();
        if (said.Count == 0)
            return;
        var known = query.Query.GroupByClause is not null || query.Query.HavingClause is not null || clauses.Exists(c => reads.HasOddAggregate(c.At, query.Scope));
        var first = clauses.SelectMany(c => reads.AggregatesIn(c.At, query.Scope)).Select(End).DefaultIfEmpty(int.MaxValue).Min();
        var grouped = items.SelectMany(i => reads.In(i.Expression)).Select(r => r.To).ToList();
        foreach (var path in said.Where(f => known || first <= End(paths[f.Why])))
        {
            // One a method is written on, g.x in g.x.value(…), isn't parsed as a column. It is read in this query's scope, so a subquery's source of the same name only leaves more unsaid.
            var on = from call in Parts.Of(paths[path.Why]).Methods
                     where !reads.IsTaken(call)
                     let column = ClrMethodReads.Column(call)
                     where column is not null
                     let to = binder.Resolve(column, query.Scope)
                     where ColumnReads.SourceOf(to) is not null
                     select (Column: column, To: to);
            var columns = reads.In(paths[path.Why]).Where(r => !reads.IsTaken(r.Column)).Concat(on).Where(r => ColumnReads.SourceOf(r.To) is not { } source || query.Scope.Sources.Contains(source)).ToList();
            var unsure = columns.Where(c => !grouped.Exists(g => ColumnReads.Same(g, c.To))).ToList();
            var away = clauses.Where(c => Holds(c.At, path.At)).SelectMany(c => WorkedAway.In(c.At)).ToList();
            var unread = columns.Exists(c => ungrouped.Contains(c.Column));
            if (unread || unsure.Exists(c => away.Exists(a => Holds(a, c.Column)) || types.MayBeOnlyNull(c.To, binder)))
            {
                var at = found.FindIndex(f => ReferenceEquals(f, path));
                if (unread && ReferenceEquals(path.At, paths[path.Why]))
                    found.RemoveAt(at);
                else
                    found[at] = PlacedRefusal.MayBe(path.At, path.Offset);
            }
            else if (unsure.Count > 0)
            {
                Before(found, PlacedRefusal.MayBe(path.At, path.At.StartOffset));
            }
        }
    }

    /// <summary>
    /// The items of queries in <paramref name="part"/> that read one of <paramref name="ungrouped"/>, each the innermost, and the first it reads: an entry of a select list or an <c>ORDER BY</c>, a
    /// <c>WHERE</c>, a join's condition. One in a window is left out.
    /// </summary>
    private static List<(TSqlFragment Item, (string Shown, Resolution To, ColumnReferenceExpression? Column) Column)> Nested(
        TSqlFragment part, List<(string Shown, Resolution To, ColumnReferenceExpression? Column)> ungrouped, List<(TSqlFragment Call, OverClause Over)> windows)
    {
        var items = new QueryItems();
        part.Accept(items);
        var held = from column in ungrouped
                   where column.Column is not null && !windows.Exists(w => Holds(w.Call, column.Column))
                   let item = items.Found.Where(i => Holds(i, column.Column)).MinBy(i => i.FragmentLength)
                   where item is not null
                   select (Item: item, Column: column);
        return [.. held.DistinctBy(h => h.Item, ReferenceEqualityComparer.Instance)];
    }

    /// <summary>Whether a column of the query stands before <paramref name="grouping"/> in what may be worked away (<see cref="WorkedAway"/>).</summary>
    private bool ReadsAway(BoundSpecification query, TSqlFragment part, FunctionCall grouping)
    {
        var away = WorkedAway.In(part);
        return away.Count > 0
            && reads.In(part).Any(r => r.Column.StartOffset < grouping.StartOffset && ColumnReads.SourceOf(r.To) is { } source && query.Scope.Sources.Contains(source) && !reads.IsTaken(r.Column) && away.Any(a => Holds(a, r.Column)));
    }

    /// <summary>
    /// Whether a column may be another item of the query under its own name: the server may read it as the expression that gives it (<see cref="ColumnReads.IsReadThrough"/>), and the query has an
    /// expression among those items, or it may only pass a column on. Which expression it is isn't compared, so some of what the server refuses isn't said.
    /// </summary>
    /// <param name="column">The column.</param>
    /// <param name="besideExpression">Whether an item the column may be is an expression, and not a column by itself.</param>
    private static bool MayBeAnother(Resolution column, bool besideExpression) => ColumnReads.IsReadThrough(column) && (besideExpression || MayPassOn(column));

    /// <summary>Whether a column that is read through may be given by a column alone.</summary>
    private static bool MayPassOn(Resolution column) => column switch
    {
        TableColumn { Column.ComputedExpression: { } made } => Bare(made) is ColumnReferenceExpression,
        RelationColumn { Relation: DerivedTable { Query: var query }, Ordinal: var ordinal } => MayGiveAColumn(query, ordinal),
        RelationColumn { Relation: ValuesTable { Syntax.RowValues: [var row] }, Ordinal: >= 0 and var ordinal } => ordinal >= row.ColumnValues.Count || Bare(row.ColumnValues[ordinal]) is ColumnReferenceExpression,
        _ => true,
    };

    /// <summary>Whether a query's column may be another column alone, as it may be where a star is before it.</summary>
    private static bool MayGiveAColumn(BoundQuery query, int ordinal) => query switch
    {
        BoundSpecification specification => MayGiveAColumn(specification.Query.SelectElements, ordinal),
        BoundParenthesis { Inner: var inner } => MayGiveAColumn(inner, ordinal),
        BoundSetOperation { First: var first, Second: var second } => MayGiveAColumn(first, ordinal) || MayGiveAColumn(second, ordinal),
    };

    private static bool MayGiveAColumn(IList<SelectElement> elements, int ordinal) =>
        ordinal < 0 || ordinal >= elements.Count || elements.Take(ordinal + 1).Any(e => e is not SelectScalarExpression)
        || (elements[ordinal] is SelectScalarExpression { Expression: var given } && Bare(given) is ColumnReferenceExpression);

    /// <summary>Whether a column is all that an item of the select list or the <c>ORDER BY</c> is, or is a star's.</summary>
    private static bool StandsAlone(TSqlFragment item, ColumnReferenceExpression? column) => column is null || ReferenceEquals(column, item switch
    {
        SelectScalarExpression selected => Bare(selected.Expression),
        ExpressionWithSortOrder sorted => Bare(sorted.Expression),
        _ => null,
    });

    internal static List<(TSqlFragment Call, OverClause Over)> Windows(TSqlFragment? part)
    {
        var finder = new WindowCalls();
        part?.Accept(finder);
        return finder.Found;
    }

    private static bool Holds(TSqlFragment outer, TSqlFragment inner) => inner.StartOffset >= outer.StartOffset && End(inner) <= End(outer);

    /// <summary>What a query reads after it is grouped, in the order the server goes through it: the <c>HAVING</c>, each of the select list and each it is sorted by.</summary>
    private List<(TSqlFragment At, string Clause)> Clauses(QuerySpecification query) =>
    [
        .. query.HavingClause is { } having ? [(having, "HAVING")] : Array.Empty<(TSqlFragment, string)>(),
        .. query.SelectElements.Select(e => ((TSqlFragment)e, "select list")),
        .. (query.OrderByClause?.OrderByElements ?? []).Where(e => !StatementNames.NamesSelectListColumn(query, e.Expression, model.Names)).Select(e => ((TSqlFragment)e, "ORDER BY")),
    ];

    /// <summary>The query's own columns that <paramref name="part"/> surely reads (<see cref="WorkedAway"/>) outside every aggregate, in a subquery of it too.</summary>
    private IEnumerable<(string Shown, Resolution To, ColumnReferenceExpression? Column)> Outside(BoundSpecification query, TSqlFragment part, bool exists)
    {
        if (part is SelectStarExpression star)
        {
            return !exists && binder.Star(star, query.Scope) is ExpandedStar { Columns: var columns }
                ? columns.Where(c => ColumnReads.SourceOf(c.Column) is not null).Select(c => (c.Name, c.Column, (ColumnReferenceExpression?)null))
                : [];
        }

        var away = WorkedAway.In(part);
        return reads.In(part).Where(r => ColumnReads.SourceOf(r.To) is { } source && query.Scope.Sources.Contains(source) && !reads.IsTaken(r.Column) && !away.Any(a => Holds(a, r.Column))).Select(r => (FragmentText.OneLine(r.Column), r.To, (ColumnReferenceExpression?)r.Column));
    }

    // ---- DISTINCT ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A <c>SELECT DISTINCT</c> sorted by what it doesn't select. An expression counts only where every item selected is a column, and only one that surely stays an
    /// expression (<see cref="ComputedExpression"/>): the server takes <c>+id</c>, and may take <c>CAST(id AS int)</c>, for the column <c>id</c> (observed).
    /// Nothing is said of a column that may be what is selected under another name (<see cref="MayBeAnother"/>), nor of a column sorted by twice (169). The server gives either error before
    /// what the <c>DISTINCT</c> compares (421), so where one may come, nothing after it is called the first.
    /// </summary>
    private void Distinct(BoundSpecification query, List<PlacedRefusal> found)
    {
        var specification = query.Query;
        if (specification.UniqueRowFilter != UniqueRowFilter.Distinct || specification.OrderByClause?.OrderByElements is not { } sorted)
            return;
        if (Selected(query) is not var (columns, computed))
        {
            Before(found, PlacedRefusal.MayBe(specification, End(specification)));
            return;
        }

        foreach (var item in sorted)
        {
            var by = Bare(item.Expression);
            if (StatementNames.NamesSelectListColumn(specification, by, model.Names) || SortConstant.Of(by) is not null || !reads.AllBound(by))
                continue;
            var refused = by is ColumnReferenceExpression { Collation: null }
                ? reads.In(by) is [{ To: var to }] && !columns.Any(c => ColumnReads.Same(c, to)) && !computed.SelectMany(reads.In).Any(r => ColumnReads.Same(r.To, to)) && !MayBeAnother(to, computed.Count > 0)
                : computed.Count == 0 && ComputedExpression.Surely(by);
            if (refused)
            {
                Before(found, specification, End(specification), Why(
                    $"its SELECT DISTINCT is sorted by {FragmentText.OneLine(item.Expression)}, which it doesn't select", "145", "select it too, or sort by a column it selects"));
                if (SortsTwice([.. sorted.Select(s => Bare(s.Expression))]))
                    Before(found, PlacedRefusal.MayBe(specification, End(specification)));
                return;
            }
        }

        var sortedBy = sorted.Select(s => Bare(s.Expression)).Where(b => SortConstant.Of(b) is null || b is IntegerLiteral).ToList();
        var places = sortedBy.Select(b => PlaceOf(b, query)).ToList();
        if (places.Contains(null) || places.Distinct().Count() < places.Count || (sortedBy.Count > 1 && sortedBy.SelectMany(reads.In).Any(r => IsWorkedOut(r.To, computed.Count > 0))))
            Before(found, PlacedRefusal.MayBe(specification, End(specification)));
    }

    /// <summary>
    /// Whether a column is a computed one that the server may take for another thing the query is sorted by: for an expression it selects, or, where the column is made of another column alone, for that one. What a
    /// derived table or a view gives is never taken so.
    /// </summary>
    private static bool IsWorkedOut(Resolution column, bool besideExpression) =>
        column is TableColumn { Column.ComputedExpression: { } made } && (besideExpression || Bare(made) is ColumnReferenceExpression);

    /// <summary>Whether two of what a query is sorted by are one column, or are written the same.</summary>
    private bool SortsTwice(IReadOnlyList<ScalarExpression> sorted) => sorted.Where((by, i) => sorted.Skip(i + 1).Any(other => FragmentText.Normalised(by) == FragmentText.Normalised(other)
        || (by is ColumnReferenceExpression && other is ColumnReferenceExpression && reads.In(by) is [{ To: var one }] && reads.In(other) is [{ To: var two }] && ColumnReads.Same(one, two)))).Any();

    /// <summary>
    /// Which column of a select list an <c>ORDER BY</c>'s expression surely is: by its position, by its name, as the same column, or as an expression written the same, which one with a subquery or a window in it never is; null where that isn't sure
    /// (observed: <c>ClrValueObservationTests.What_a_distinct_is_sorted_by_is_refused_before_what_it_compares</c>).
    /// </summary>
    private int? PlaceOf(ScalarExpression by, BoundSpecification query)
    {
        if (by is IntegerLiteral position)
            return int.TryParse(position.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var place) ? place - 1 : null;
        var elements = query.Query.SelectElements;
        if (StatementNames.SelectListColumn(query.Query, by, model.Names).Column is { } named)
            return elements.IndexOf(named);
        if (!reads.AllBound(by) || Parts.Of(by) is { HasWindow: true } or { Subqueries.Count: > 0 })
            return null;
        var given = elements.SelectMany(e => e switch
        {
            SelectStarExpression star => binder.Star(star, query.Scope) is ExpandedStar { Columns: var starred } ? starred.Select(c => ((ScalarExpression?)null, (Resolution?)c.Column)) : [],
            SelectScalarExpression { Expression: var expression } => [(Bare(expression), Bare(expression) is ColumnReferenceExpression { Collation: null } own && reads.In(own) is [{ To: var to }] ? to : null)],
            _ => [(null, null)],
        }).ToList();
        var at = by is ColumnReferenceExpression { Collation: null } column
            ? reads.In(column) is [{ To: var read }] ? given.FindIndex(g => g.Item2 is { } listed && ColumnReads.Same(listed, read)) : -1
            : given.FindIndex(g => g.Item1 is { } listed && FragmentText.Normalised(listed) == FragmentText.Normalised(by));
        return at < 0 ? null : at;
    }

    /// <summary>What a select list gives: the columns it has as they are, and what it works out; null where a column of it isn't known.</summary>
    private (List<Resolution> Columns, List<ScalarExpression> Computed)? Selected(BoundSpecification query)
    {
        var columns = new List<Resolution>();
        var computed = new List<ScalarExpression>();
        foreach (var element in query.Query.SelectElements)
        {
            if (element is SelectStarExpression star)
            {
                if (binder.Star(star, query.Scope) is not ExpandedStar { Columns: var starred } || starred.Any(c => ColumnReads.SourceOf(c.Column) is null))
                    return null;
                columns.AddRange(starred.Select(c => c.Column));
                continue;
            }

            if (((element as SelectScalarExpression)?.Expression ?? (element as SelectSetVariable)?.Expression) is not { } expression || !reads.AllBound(expression))
                return null;
            if (Bare(expression) is ColumnReferenceExpression { Collation: null } column && reads.In(column) is [{ To: var to }])
                columns.Add(to);
            else
                computed.Add(expression);
        }

        return (columns, computed);
    }

    // ---- set operations ----------------------------------------------------------------------------------------------------

    /// <summary>The queries of a set operation that differ in how many columns they have.</summary>
    /// <param name="set">The outermost operation of a chain of queries combined at once.</param>
    /// <param name="ownDocument">Whether a <c>FOR</c> clause of its last query is the statement's, and so after it is combined, or makes that query one column.</param>
    /// <param name="found">What is found so far.</param>
    public void Widths(BoundSetOperation set, bool ownDocument, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(set);
        var widths = TwoWidths(set, ownDocument);
        if (!observed || widths.Length < 2)
            return;
        var operation = set.Operation;
        found.Add(new PlacedRefusal(operation, End(operation.SecondQueryExpression), Why(
            string.Create(CultureInfo.InvariantCulture, $"its {operation.BinaryQueryExpressionType.ToString().ToUpperInvariant()} combines queries of {widths[0]} and {widths[1]} columns"), "205", "give each query the same number of columns")));
    }

    /// <summary>The first two widths that differ among the queries of <paramref name="query"/>, kept for the next operation of a long list, whose first query this one is.</summary>
    private int[] TwoWidths(BoundQuery query, bool ownDocument)
    {
        // The whole statement's are asked for once, and a FOR clause counts otherwise there.
        if (ownDocument)
            return Listed();
        if (!widthsOf.TryGetValue(query, out var known))
            widthsOf[query] = known = Listed();
        return known;

        int[] Listed() => query switch
        {
            BoundParenthesis parenthesis => TwoWidths(parenthesis.Inner, ownDocument),
            BoundSetOperation set => [.. TwoWidths(set.First, ownDocument).Concat(TwoWidths(set.Second, ownDocument)).Distinct().Take(2)],
            BoundSpecification { Query.ForClause: not null } when !ownDocument => [1],
            BoundSpecification specification when Width(specification) is { } width => [width],
            _ => [],
        };
    }

    private int? Width(BoundSpecification query) => ClauseRefusals.Count(query, binder);

    /// <summary>What a statement's own set operation is sorted by that is worked out: only a column of its first query may be there. A subquery's, a CTE's or a view's may be (observed).</summary>
    /// <param name="item">An item of its <c>ORDER BY</c>, gone through in the first query's scope.</param>
    /// <param name="set">The operation.</param>
    /// <param name="found">What is found so far.</param>
    public void Sorted(ExpressionWithSortOrder item, BoundSetOperation set, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(set);
        if (observed && SortConstant.Of(item.Expression) is null && reads.AllBound(item.Expression) && Parts.Of(item.Expression).Aggregates.Count == 0 && ComputedExpression.Surely(Bare(item.Expression)))
        {
            found.Add(new PlacedRefusal(item, ClauseRefusals.After(item), Why(
                $"its {set.Operation.BinaryQueryExpressionType.ToString().ToUpperInvariant()} is sorted by the expression {FragmentText.OneLine(item.Expression)}", "104", "sort by a column of its first query, or put the set operation in a derived table")));
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Places a refusal that the server gives before the others of the same place that are already found: which columns a clause reads is looked at before what a sort, a group or a
    /// <c>DISTINCT</c> compares (observed).
    /// </summary>
    private static void Before(List<PlacedRefusal> found, TSqlFragment at, int offset, ModuleRefusal why) => Before(found, new PlacedRefusal(at, offset, why));

    private static void Before(List<PlacedRefusal> found, PlacedRefusal refusal)
    {
        var same = found.FindIndex(f => ReferenceEquals(f.At, refusal.At) && f.Offset == refusal.Offset);
        found.Insert(same < 0 ? found.Count : same, refusal);
    }

    private static ModuleRefusal Why(string what, string error, string remedy) => new($"{what}, which SQL Server refuses (error {error})", remedy);

    /// <summary>An expression out of its parentheses and a plus before it, which change nothing for the server.</summary>
    private static ScalarExpression Bare(ScalarExpression expression) => expression switch
    {
        ParenthesisExpression { Collation: null } inner => Bare(inner.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } plus => Bare(plus.Expression),
        _ => expression,
    };

    private static int End(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    private sealed class GroupItems : TSqlFragmentVisitor
    {
        public List<ExpressionGroupingSpecification> Found { get; } = [];

        public override void Visit(ExpressionGroupingSpecification node) => Found.Add(node);

        public override void ExplicitVisit(ScalarSubquery node)
        {
        }
    }

    /// <summary>What each query in a fragment has in its clauses, of which the server looks at one after another.</summary>
    private sealed class QueryItems : TSqlFragmentVisitor
    {
        public List<TSqlFragment> Found { get; } = [];

        public override void Visit(QuerySpecification node)
        {
            Found.AddRange(node.SelectElements);
            foreach (var clause in new TSqlFragment?[] { node.WhereClause, node.HavingClause, node.TopRowFilter, node.OffsetClause })
            {
                if (clause is not null)
                    Found.Add(clause);
            }

            Found.AddRange(node.GroupByClause?.GroupingSpecifications ?? []);
            Sorted(node);
        }

        public override void Visit(BinaryQueryExpression node) => Sorted(node);

        public override void Visit(QueryParenthesisExpression node) => Sorted(node);

        public override void Visit(QualifiedJoin node) => Found.Add(node.SearchCondition);

        public override void Visit(RowValue node) => Found.AddRange(node.ColumnValues);

        public override void Visit(TableReferenceWithAlias node) => Found.Add(node);

        private void Sorted(QueryExpression query) => Found.AddRange(query.OrderByClause?.OrderByElements ?? []);
    }

    private sealed class WindowCalls : TSqlFragmentVisitor
    {
        public List<(TSqlFragment Call, OverClause Over)> Found { get; } = [];

        public override void ExplicitVisit(FunctionCall node)
        {
            if (node.OverClause is { } over)
                Found.Add((node, over));
            else
                base.ExplicitVisit(node);
        }

        public override void Visit(NextValueForExpression node)
        {
            if (node.OverClause is { } over)
                Found.Add((node, over));
        }

        public override void ExplicitVisit(ScalarSubquery node)
        {
        }
    }
}
