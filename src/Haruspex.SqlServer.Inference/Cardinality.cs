using System.Collections.Immutable;
using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// How many rows a query returns: exactly one, at most one, or any number. Each rule is observed in
/// <c>RefinementObservationTests</c>, and the README beside this file says why each is sound. Anything not recognised is
/// <see cref="IrCardinality.Many"/>, which claims nothing.
/// </summary>
/// <remarks>
/// A collaborator of the <see cref="Typer"/>, with its inputs passed in: what each source holds and the names in force come
/// in the <see cref="ReadScope"/>, and whether the statement reads uncommitted as an argument. It holds the model, the
/// binder and the summaries only, and keeps nothing between questions.
/// </remarks>
/// <param name="model">The model whose tables' keys and column types are read.</param>
/// <param name="binder">The binder of the body being read, which says which source a column reads.</param>
/// <param name="summaries">What the types of expressions are read from, for the warning's count alone, what each view and function it reads looks up, and which expressions may lose a row.</param>
/// <param name="source">The body being read, which reaches the views and functions asked for what they look up.</param>
/// <param name="read">How the whole body reads its tables where it is used.</param>
internal sealed partial class Cardinality(DatabaseModel model, Binder binder, Summaries summaries, SourceSpan source, RowsRead read)
{
    private readonly SourceSpan source = source;
    private readonly RowsRead read = read;
    private readonly Summaries summaries = summaries;
    private readonly DatabaseModel model = model;
    private readonly Binder binder = binder;

    /// <summary>How many rows <paramref name="query"/> returns, read in <paramref name="scope"/>.</summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope, with what each of its sources holds attached.</param>
    /// <param name="readUncommitted">Whether the statement may read uncommitted rows, so that no key holds (<see cref="Fixed"/>).</param>
    /// <param name="counted">What to take the server to do with a key; a claim rests on <see cref="CountedAs.Claimed"/>, or on <see cref="CountedAs.Plain"/> or <see cref="CountedAs.Statement"/> for a statement's own query.</param>
    /// <param name="whateverRepeats">Whether to leave out that a subquery may repeat a row, which takes none away (<see cref="Row.AtLeastOne"/>).</param>
    public IrCardinality Of(QuerySpecification query, ReadScope scope, bool readUncommitted, CountedAs counted = CountedAs.Claimed, bool whateverRepeats = false)
    {
        var rows = Unlimited(query, scope, readUncommitted, counted);
        if (counted == CountedAs.KeylessForEachRow && rows != IrCardinality.Many && RepeatedBySubquery(query, scope, isForEachRow: true) is not null)
            rows = IrCardinality.Many;
        if (!whateverRepeats && counted is CountedAs.Claimed or CountedAs.Plain or CountedAs.Statement && rows != IrCardinality.Many && RepeatedBySubquery(query, scope, isStatement: counted == CountedAs.Statement) is not null)
            rows = IrCardinality.Many;

        rows = Limited(Limited(rows, query.TopRowFilter), query.OffsetClause);

        // A row that is always there may still be lost to a scalar subquery of an UNPIVOT (LostRows).
        return rows == IrCardinality.One && summaries.LostRows.From(query, query.GroupByClause is null && HasAggregate(query, scope), scope.Bound.Names) ? IrCardinality.AtMostOne : rows;
    }

    /// <summary>How many rows <paramref name="query"/> has before its <c>TOP</c> or <c>OFFSET</c>, as <see cref="Of"/> counts them.</summary>
    private IrCardinality Unlimited(QuerySpecification query, ReadScope scope, bool readUncommitted, CountedAs counted)
    {
        IrCardinality rows;
        if (counted != CountedAs.KeylessForEachRow && query.GroupByClause is null && (query.HavingClause is not null || HasAggregate(query, scope) || (counted == CountedAs.Committed && MayBeOneAggregate(query, scope.Bound))))
        {
            // An aggregate query without GROUP BY returns exactly one row, over no rows too; HAVING may filter it out
            // (observed: An_aggregate_without_group_by_returns_exactly_one_row_even_over_no_rows,
            // Having_over_no_groups_returns_no_row_and_without_group_by_at_most_one). With GROUP BY, even GROUP BY (), no
            // rows means no groups (An_aggregate_with_group_by_returns_no_row_over_no_rows).
            rows = query.HavingClause is null ? IrCardinality.One : IrCardinality.AtMostOne;
        }
        else if (query.FromClause is null && query.GroupByClause is null)
        {
            // No FROM: one row, which WHERE may filter out (A_scalar_subquery_of_an_aggregate_without_group_by_always_has_a_value_for_count).
            rows = query.WhereClause is null && query.HavingClause is null ? IrCardinality.One : IrCardinality.AtMostOne;
        }
        else if (counted != CountedAs.KeylessForEachRow && query.GroupByClause is null && AllOneRow(query, scope))
        {
            rows = query.WhereClause is null ? IrCardinality.One : IrCardinality.AtMostOne;
        }
        else if (counted == CountedAs.Committed && query.GroupByClause is { All: false, GroupByOption: GroupByOption.None } group && group.GroupingSpecifications.All(g => g is GrandTotalGroupingSpecification))
        {
            // GROUP BY () makes one group of every row, or none over no rows, and so does GROUP BY (), (). No claim says so yet.
            rows = IrCardinality.AtMostOne;
        }
        else
        {
            // Grouping never makes more rows than it reads, so a filter that fixes every source's key bounds it too; but
            // ROLLUP, CUBE and GROUPING SETS add super-aggregate rows (observed:
            // Rollup_cube_and_grouping_sets_add_rows_whose_grouped_columns_are_null).
            rows = !Typer.SuperAggregate(query) && Fixed(query, scope, readUncommitted, counted, alone: false) is { } found && found.Count == scope.Bound.Sources.Count ? IrCardinality.AtMostOne : IrCardinality.Many;

            // A keyed read of a row an existence guard found, and holds for it still, finds it: exactly one row (FoundRow).
            if (rows == IrCardinality.AtMostOne && Guard(query, scope) is { Held: true })
                rows = IrCardinality.One;
        }

        return rows;
    }

    /// <summary>
    /// Whether the index a hint names is surely a key's. A name the database may take for another isn't enough: where case counts, <c>uq_stock</c> and <c>UQ_Stock</c> may be two indexes of a table.
    /// </summary>
    /// <param name="key">The key, whose index has its name.</param>
    /// <param name="index">The name the hint writes.</param>
    internal bool IsNamed(UniqueKey key, string index) => key.Name is { } name && model.Names.Compare(name, index) == NameMatch.Same;

    /// <summary>
    /// TOP never adds rows. <c>TOP (0)</c> or <c>(1)</c>, without PERCENT or WITH TIES, keeps at most one; any TOP may keep
    /// none, unless it is a literal of one or more, which keeps a row that is always there (observed:
    /// Top_1_and_fetch_1_give_at_most_one_row_but_with_ties_gives_more).
    /// </summary>
    public static IrCardinality Limited(IrCardinality rows, TopRowFilter? top)
    {
        if (top is null)
            return rows;
        var n = top.Percent ? null : Literal(top.Expression);
        if (rows == IrCardinality.One)
            return n >= 1 ? IrCardinality.One : IrCardinality.AtMostOne;
        return n <= 1 && !top.WithTies ? IrCardinality.AtMostOne : rows;
    }

    /// <summary>OFFSET skips rows, so only <c>OFFSET 0</c> keeps one that is always there; FETCH of 0 or 1 keeps at most one.</summary>
    public static IrCardinality Limited(IrCardinality rows, OffsetClause? offset)
    {
        if (offset is null)
            return rows;
        var skip = Literal(offset.OffsetExpression);
        var fetch = offset.FetchExpression is null ? null : Literal(offset.FetchExpression);
        if (rows == IrCardinality.One)
            return skip == 0 && (offset.FetchExpression is null || fetch >= 1) ? IrCardinality.One : IrCardinality.AtMostOne;
        return fetch <= 1 ? IrCardinality.AtMostOne : rows;
    }

    private static long? Literal(ScalarExpression? expression) =>
        Typer.Strip(expression ?? new NullLiteral()) is IntegerLiteral literal
        && long.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>
    /// Whether the select list has an aggregate of this query, which makes it an aggregate query. COUNT(*) is always
    /// this query's. An aggregate whose argument reads only an enclosing query's columns is that query's in SQL, so one
    /// counts only when every column its arguments read is of this query's own sources; an argument that reads none is not
    /// counted, which only claims less. A subquery's aggregates are its own.
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    private bool HasAggregate(QuerySpecification query, ReadScope scope)
    {
        var finder = new AggregateFinder();
        // A select list of assignments (SELECT @v = COUNT(*) …) is an aggregate query as much as one of columns.
        foreach (var element in query.SelectElements)
        {
            var expression = element switch
            {
                SelectScalarExpression scalar => scalar.Expression,
                SelectSetVariable assignment => assignment.Expression,
                _ => null,
            };
            expression?.Accept(finder);
        }
        return finder.Found.Any(call =>
        {
            if (call.Parameters is [ColumnReferenceExpression { ColumnType: ColumnType.Wildcard }])
                return true;
            var columns = new ColumnFinder();
            foreach (var value in Typer.ValuesOf(call))
                value.Accept(columns);
            return columns.Found.Count > 0 && columns.Found.All(c => binder.Resolve(c, scope.Bound) switch
            {
                TableColumn b => scope.Bound.Sources.Contains(b.Source, ReferenceEqualityComparer.Instance),
                RelationColumn l => scope.Bound.Sources.Contains(l.Source, ReferenceEqualityComparer.Instance),
                _ => false,
            });
        });
    }

    /// <summary>The aggregates in an expression, not inside a subquery, and the calls <paramref name="also"/> counts as ones.</summary>
    internal sealed class AggregateFinder(Func<FunctionCall, bool>? also = null) : TSqlFragmentVisitor
    {
        public List<FunctionCall> Found { get; } = [];

        public override void ExplicitVisit(ScalarSubquery node)
        {
        }

        public override void Visit(FunctionCall node)
        {
            if (Typer.IsAggregate(node) || also?.Invoke(node) == true)
                Found.Add(node);
        }
    }

    /// <summary>The column references in an expression, a subquery's included (they may read this query's columns too).</summary>
    private sealed class ColumnFinder : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Found { get; } = [];

        public override void Visit(ColumnReferenceExpression node) => Found.Add(node);
    }

    // ---- keys ----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A condition that must be TRUE for a row to be kept, and the sources whose key it may fix: a working value of one query's
    /// reading, whose sources are a set by identity, so nothing compares two.
    /// </summary>
    /// <param name="condition">A conjunct of WHERE, or of a join's ON.</param>
    /// <param name="within">The sources it may fix: any for WHERE; those of its join for ON, the optional side's for an outer join.</param>
    private sealed class Fixing(BooleanExpression condition, HashSet<BoundSource>? within)
    {
        /// <summary>A conjunct of WHERE, or of a join's ON.</summary>
        public BooleanExpression Condition { get; } = condition;

        /// <summary>The sources it may fix; null for any.</summary>
        public HashSet<BoundSource>? Within { get; } = within;
    }

    /// <summary>
    /// The sources a whole unique key of which the filters fix, or null when that isn't known; when it is every source, the query
    /// returns at most one row. A source is fixed when each column of one of its keys is compared with <c>=</c> to a value that is the same for every row of the
    /// query: a literal, a variable, an enclosing query's column, or a column of a source already fixed; or tested with
    /// <c>IS NULL</c>, since a key holds one NULL at most (observed: A_unique_constraint_allows_one_null_only). Then each
    /// combination of fixed sources' rows matches at most one row of the next, and there is one combination at most.
    /// <para>The comparison must be made in the key's own type and collation, which is what makes it the key's equality:
    /// one that converts the key can match several rows (observed: A_comparison_that_converts_the_key_can_match_several_rows,
    /// A_varchar_key_under_a_sql_collation_compared_with_nvarchar_can_match_several_rows). See <see cref="InKeysType"/>.</para>
    /// <para>Only a WHERE conjunct, or an ON conjunct of a join that fixes a source inside it, counts: a row an inner join
    /// keeps passed its ON, and an outer join matches at most one optional row per kept row when its ON fixes the optional
    /// side's key, and gives one null-extended row otherwise. Under OR nothing is fixed. Tables, views (ViewKeys), table
    /// variables (TableVariableValues) and temporary tables (TemporaryKeys) are keyed here, and a relation of at most one row is
    /// fixed already; a CTE or a derived table of more rows has no key but for the warning (<see cref="KeysOut"/>).</para>
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    /// <param name="readUncommitted">Whether the statement may read uncommitted rows, so that no key holds.</param>
    /// <param name="counted">What to take the server to do with a key (<see cref="Of"/>).</param>
    /// <param name="alone">
    /// Whether each source must be one row for the whole query, whatever the others are (<see cref="IsOneRow"/>): a relation that an
    /// <c>APPLY</c> reads then starts unfixed, since it is at most one row for each outer row only.
    /// </param>
    /// <param name="order">Given the sources in the order they were found fixed, each after those its key is compared with.</param>
    /// <param name="given">
    /// A source to take as one row, to ask which others it leaves one row of (<see cref="KeysOut"/>).
    /// </param>
    private HashSet<BoundSource>? Fixed(QuerySpecification query, ReadScope scope, bool readUncommitted, CountedAs counted, bool alone, List<BoundSource>? order = null, BoundSource? given = null)
    {
        var (claimed, committed) = (counted is CountedAs.Claimed or CountedAs.Plain or CountedAs.Statement, counted == CountedAs.Committed);
        if (scope.Bound.Sources.Count == 0)
            return null;

        // A FULL JOIN is never bounded by its sides: two sides of one row each that do not match give two rows, and a key
        // tested IS NULL matches every row the other side null-extends (observed:
        // A_full_join_of_two_queries_of_at_most_one_row_can_return_two). A WHERE that fixes a key of each side by = would
        // bound it, which is not worth the care yet, so a query with one is many.
        if (query.FromClause?.TableReferences.Any(HasFullJoin) == true)
            return null;

        // Each source's keys: a table's enforced ones, a view's (ViewKeys), a table variable's, a temporary table's as it stands. A
        // relation of at most one row is fixed from the start: it matches at most one row for each combination of the others' rows,
        // and for an APPLY's right side, read for each outer row, at most one for each (observed:
        // Top_1_applied_gives_at_most_one_row_for_every_outer_row). A CTE's or a derived table's columns are no key, and an unresolved source makes the answer many.
        var fixedSources = new HashSet<BoundSource>(ReferenceEqualityComparer.Instance);
        var keys = new Dictionary<BoundSource, List<List<KeyColumn>>>(ReferenceEqualityComparer.Instance);
        foreach (var source in scope.Bound.Sources)
        {
            // For the warning alone, a lookup AS OF by a whole key is one row, though a race may repeat it: advice to compare a key would be no use.
            if ((committed ? source.HasVersions || read.Versions : MayBeHistory(source)) || (!committed && !source.IsTheSessionsOwn && (source.Uncommitted || readUncommitted)) || (claimed && IsScanned(source, scope)))
            {
                // Read uncommitted (a NOLOCK or READUNCOMMITTED hint, or the procedure's isolation level), a scan can return a
                // row twice, so no key holds either; the same rule as history. A body's own table isn't written by any other session, so
                // it is read as at any level (observed: A_read_at_any_level_gives_the_one_row).
                // History rows repeat every key, and AS OF may give a row twice by one too (MayBeHistory). A view was read as its
                // reader reads it, so the rows it has under FOR SYSTEM_TIME stand: a TOP (1) bounds them and a key in its WHERE
                // doesn't. Read uncommitted, only one of exactly one row (an ungrouped aggregate, no FROM) stays so.
                keys[source] = [];
                if ((!alone || !IsApplied(source, query)) && source.Target is RelationTarget && scope.Of(source) is { Why: null, Rows: var rows }
                    && (rows == IrCardinality.One || (rows == IrCardinality.AtMostOne && source.History && !source.Uncommitted && !readUncommitted && !IsScanned(source, scope))))
                {
                    fixedSources.Add(source);
                }
                else if (source.Target is UnresolvedTarget)
                {
                    return null;
                }
            }
            else if (counted is CountedAs.Keyless or CountedAs.KeylessForEachRow)
            {
                keys[source] = [];

                // The server drops an aggregate over a lookup that runs for each outer row, whose row then comes twice (observed:
                // An_apply_by_a_key_compared_with_a_column_returns_the_outer_row_twice), so an aggregate doesn't bound such a relation.
                if (source.Target is RelationTarget && scope.Of(source) is { Why: null } bounded)
                {
                    var isForEachRow = counted == CountedAs.KeylessForEachRow || (IsApplied(source, query) && IsRepeatedByApply(source, bounded));
                    if ((isForEachRow ? bounded.KeylessRowsForEachRow : bounded.KeylessRows) != IrCardinality.Many)
                        fixedSources.Add(source);
                }
            }
            else if (source.Target is TableTarget { Table: var table })
            {
                // A hint that names one index leaves the key that index is of, whose matches keep their place in it.
                var index = claimed && RowsMayMove(source, scope) ? source.Scan?.Index : null;
                keys[source] = [.. SchemaRules.EnforcedKeys(table)
                    .Where(k => index is null || IsNamed(k, index))
                    .Where(k => !claimed || !MayBeScannedForAKey(source, k, counted == CountedAs.Plain, scope))
                    .Select(k => k.Columns
                    .Select(c => new KeyColumn(c, -1, SchemaRules.ResolveType(model, table.Column(c)?.Type)?.Type)).ToList())];
            }
            else if (source.Target is RelationTarget && scope.Of(source) is { Why: null } held)
            {
                var values = counted == CountedAs.Plain ? held.AsPlain ?? held : held;
                if ((!alone || !IsApplied(source, query)) && (values.Rows != IrCardinality.Many || (committed && values.CommittedRows != IrCardinality.Many) || (!claimed && values.SoughtRows != IrCardinality.Many))
                    && !(claimed && IsRepeatedByApply(source, values)))
                {
                    fixedSources.Add(source);
                }

                keys[source] = claimed && IsRepeatedByApply(source, values) ? [] : [.. (claimed ? values.Keys : committed ? values.CommittedKeys : values.SoughtKeys).Select(k => k.Ordinals.Zip(k.Types, (o, t) => new KeyColumn(null, o, t)).ToList())];
            }
            else
            {
                return null;
            }
        }

        // For the warning, what an APPLY reads waits for the rows it is read for, by its key as by a row of its own. Otherwise a column it hands back would fix the very source it came from.
        var waiting = new Dictionary<BoundSource, List<BoundSource>>(ReferenceEqualityComparer.Instance);
        var isOneForEach = new HashSet<BoundSource>(ReferenceEqualityComparer.Instance);
        if (committed)
        {
            foreach (var source in scope.Bound.Sources.Where(s => IsApplied(s, query)))
            {
                waiting[source] = ReadBy(source, query, scope);
                if (fixedSources.Remove(source))
                    isOneForEach.Add(source);
            }
        }

        if (given is not null)
            fixedSources.Add(given);

        order?.AddRange(scope.Bound.Sources.Where(fixedSources.Contains));
        var conditions = new List<Fixing>();
        // GROUP BY ALL returns the groups its WHERE leaves empty too, so what that compares fixes nothing.
        if (query.GroupByClause is not { All: true } && query.WhereClause?.SearchCondition is { } where)
            conditions.AddRange(Conjuncts(where).Select(c => new Fixing(c, null)));
        foreach (var reference in query.FromClause?.TableReferences ?? [])
            JoinConditions(reference, scope, conditions);

        bool progress;
        do
        {
            progress = false;
            foreach (var source in scope.Bound.Sources.Where(s => !fixedSources.Contains(s) && (!waiting.TryGetValue(s, out var left) || left.TrueForAll(fixedSources.Contains))))
            {
                // A hint that names the key's own index keeps it here too: the keys of the others are gone already.
                var mayScan = claimed && source.Scan?.Index is null && RowsMayMove(source, scope);
                if (isOneForEach.Contains(source) || keys[source].Any(key => key.All(column => conditions.Any(c => Fixes(c, source, column, scope, fixedSources, committed) && !(mayScan && JoinsColumns(c.Condition, scope))))))
                {
                    fixedSources.Add(source);
                    order?.Add(source);
                    progress = true;
                }
            }
        }
        while (progress);

        return fixedSources;
    }

    /// <summary>
    /// What has <paramref name="query"/>, which returns one row at most when each key is sought, return any number: the first source that a scan leaves unfixed, or else a
    /// subquery or function call that may repeat its rows. A source that is one row with no key to bound it, as by a <c>TOP (1)</c> of its own, is none: no scan repeats its row. Null for neither. With what the source's table has that may have it scanned, where that alone takes the key away.
    /// </summary>
    public (BoundSource? Source, KeyScanCause? Because, TSqlFragment? Subquery) RepeatedBy(QuerySpecification query, ReadScope scope, bool readUncommitted, CountedAs counted)
    {
        var sought = new List<BoundSource>();
        _ = Fixed(query, scope, readUncommitted, CountedAs.Sought, alone: false, sought);
        var claimed = Fixed(query, scope, readUncommitted, counted, alone: false);
        var keyless = Fixed(query, scope, readUncommitted, CountedAs.Keyless, alone: false);
        if (sought.Find(s => claimed?.Contains(s) != true && keyless?.Contains(s) != true) is not { } source)
            return (null, null, RepeatedBySubquery(query, scope, isStatement: counted == CountedAs.Statement));
        var because = source.Target is TableTarget { Table: { KeyScan: not null } table } && Fixed(query, scope, readUncommitted, CountedAs.Plain, alone: false)?.Contains(source) == true
            ? table.ClusteredKeyScan ?? table.KeyScan
            : null;
        return (source, because, null);
    }

    /// <summary>
    /// Whether an equality compares columns of two of the query's own sources. One that does fixes no key: the server may read the key's table whole for each row it is
    /// joined to, or first, meeting the match twice (observed: An_outer_join_by_a_key_compared_with_a_column_returns_the_row_twice,
    /// An_inner_join_of_three_tables_can_return_a_row_twice). One with a variable or a literal was always sought. A column of an enclosing query is one value
    /// here; what looks a row up by it is judged where the query is read (<see cref="LookedUp(BoundQuery, ReadScope, bool, bool, bool)"/>).
    /// </summary>
    private bool JoinsColumns(BooleanExpression condition, ReadScope scope)
    {
        return condition is BooleanComparisonExpression equals && IsOwn(equals.FirstExpression) && IsOwn(equals.SecondExpression);

        bool IsOwn(ScalarExpression side) => Typer.Strip(side) is ColumnReferenceExpression column
            && binder.Resolve(column, scope.Bound) switch
            {
                TableColumn table => scope.Bound.Sources.Contains(table.Source, ReferenceEqualityComparer.Instance),
                RelationColumn relation => scope.Bound.Sources.Contains(relation.Source, ReferenceEqualityComparer.Instance),
                _ => false,
            };
    }

    /// <summary>
    /// Whether a scan of <paramref name="source"/> may meet a row of it twice, or miss one, since another session may move it meanwhile. Every rule that lets
    /// a scan take a key away asks this, and nothing else decides it: a hint that scans (<see cref="IsScanned"/>), a lookup the server may make by a scan
    /// (<see cref="LookedUp(BoundQuery, ReadScope, bool, bool, bool)"/>), and a view's <c>TOP</c> (<see cref="Typer"/>'s <c>ViewKeys</c>).
    /// None does where the config file has haruspex assume so (<see cref="IsAssumedToStay"/>).
    /// </summary>
    internal bool RowsMayMove(BoundSource source, ReadScope scope) => !IsHeld(source, scope) && !IsAssumedToStay(source, scope);

    /// <summary>Whether no other session can move a row of <paramref name="source"/> while it is read.</summary>
    private static bool IsHeld(BoundSource source, ReadScope scope) => source.IsTheSessionsOwn || HoldsWhatItReads(source, scope.State);

    /// <summary>
    /// Whether the config file's <c>assume.scansFindEachKeyOnce</c> has a scan of <paramref name="source"/> meet each key once
    /// (docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md). It is declared of rows as they are committed now, so not of a source that is read uncommitted or as it was,
    /// or that may read anything so (<see cref="UncommittedReaders"/>), nor of one whose reads aren't known.
    /// </summary>
    private bool IsAssumedToStay(BoundSource source, ReadScope scope)
    {
        if (!summaries.Assumed.ScansFindEachKeyOnce || source.Uncommitted || ReadsUncommitted(scope) || MayBeHistory(source))
            return false;
        var readers = summaries.UncommittedReaders;
        return source.Target switch
        {
            TableTarget { Table: Table table } => !readers.May(table),
            RelationTarget { Relation: ViewRelation { View: var view } } => !readers.May(view),
            RelationTarget { Relation: TableFunctionCall { Callee: KnownCallee { Function: var function } } } => !readers.May(function),
            RelationTarget { Relation: DerivedTable derived } => !readers.May(derived.Syntax) && Specifications(derived.Query).All(q => q.Scope.Sources.All(s => IsAssumedToStay(s, scope))),

            // One CTE may read another, so all in scope are asked.
            RelationTarget { Relation: CommonTable } => !scope.Named.Keys.OfType<CommonTable>().Any(c => readers.May(c.Definition)),
            RelationTarget { Relation: var relation } => relation is TableVariable or TemporaryTable or ValuesTable or OpenJsonCall or OpenXmlCall or XmlNodesCall or SplitCall or SeriesCall or RegexpTableCall or ChunksCall or PseudoTable,
            _ => false,
        };
    }

    /// <summary>
    /// Whether a row read of <paramref name="source"/> may be one its table held once: under <c>FOR SYSTEM_TIME</c>, in any form, its own or that of what reads
    /// the view it is in. Its constraints judged only the rows that were current when they were made or since, so a history row is of the columns'
    /// types and <c>NOT NULL</c>, and nothing else of the schema holds (observed: A_history_row_may_break_a_trusted_check_and_share_a_unique_key,
    /// A_history_row_s_computed_column_and_foreign_key_are_of_its_own_time). <c>AS OF</c> gives one version of a row, but reads the current rows and then the history, so
    /// a row that moves between the two is met twice, by its primary key too (observed: A_row_read_as_of_a_time_by_its_primary_key_can_be_returned_twice).
    /// </summary>
    internal bool MayBeHistory(BoundSource source) => source.History || read.History;

    /// <summary>
    /// Whether its table's <c>CHECK</c> constraints judged each row a read of <paramref name="source"/> returns, so that what they prove holds of it. Every fact a
    /// constraint gives a column asks this, and nothing else decides it.
    /// </summary>
    /// <remarks>
    /// A row read uncommitted may be one that its writer has put in the table and a <c>CHECK</c> is about to refuse (observed:
    /// A_read_of_uncommitted_data_sees_a_row_its_check_is_about_to_refuse). A row that the statement itself writes is locked and judged before it is
    /// given (observed: A_write_waits_for_the_row_it_changes_and_gives_no_row_it_refuses), but <c>inserted</c> and <c>deleted</c> have no rule of their own here, which only claims less. A scan that a hint asks for meets only judged rows, twice or not.
    /// A temporary table and a table variable aren't asked about: only their session writes them, so it reads none half written.
    /// </remarks>
    /// <param name="source">The source, a table.</param>
    /// <param name="state">What the statement reads under.</param>
    internal bool IsJudged(BoundSource source, FlowState state) =>
        !MayBeHistory(source) && !(source.Uncommitted || read.Uncommitted || state.ReadUncommitted);

    /// <summary>
    /// Whether SQL Server may scan <paramref name="source"/> for a row it looks up by <paramref name="key"/>, though the key is compared with a variable or a literal and no hint asks for it: over a table that
    /// has a columnstore index or that an indexed view reads (<see cref="Table.KeyScan"/>), it was seen to for any key but the clustered one (observed:
    /// A_columnstore_index_or_an_indexed_view_has_a_key_compared_with_a_variable_scanned), and for that one too where the view reads another table (<see cref="Table.ClusteredKeyScan"/>,
    /// observed: An_indexed_view_of_a_join_has_both_tables_scanned_for_their_clustered_keys). It was never seen to in a plain lookup, nor under a hint that names the key's own index.
    /// Every rule that lets such an index take a key away asks this.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="key">The key.</param>
    /// <param name="isPlain">Whether the query is a plain lookup and a statement's own, or is read by a name in one that is (<see cref="CountedAs.Plain"/>).</param>
    /// <param name="scope">What the statement reads under.</param>
    internal bool MayBeScannedForAKey(BoundSource source, UniqueKey key, bool isPlain, ReadScope scope) =>
        !isPlain
        && source.Target is TableTarget { Table: var table }
        && (key.IsClustered ? table.ClusteredKeyScan : table.KeyScan) is not null
        && RowsMayMove(source, scope)
        && !(source.Scan?.Index is { } index && IsNamed(key, index));

    /// <summary>
    /// Whether <paramref name="query"/> is a plain lookup (<see cref="PlainLookup"/>) for which that makes a difference: over a table SQL Server may scan for a key, or over a
    /// relation whose own query is one.
    /// </summary>
    internal static bool IsPlainLookup(QuerySpecification query, ReadScope scope) =>
        scope.Bound.Sources is [var source]
        && source.Target switch
        {
            TableTarget { Table: { KeyScan: not null } table } => PlainLookup.Is(table),
            RelationTarget => scope.Of(source).AsPlain is not null,
            _ => false,
        }
        && PlainLookup.Is(query);

    /// <summary>
    /// Whether a hint has <paramref name="source"/> read by a scan that can return a row twice, or miss it (<see cref="ScanHint"/>,
    /// <see cref="RowsMayMove"/>). A hint that names one index is not one here for a table, whose key by that index still holds.
    /// </summary>
    internal bool IsScanned(BoundSource source, ReadScope scope) =>
        (scope.State.Scans || (source.Scan is { } scan && (scan.Index is null || source.Target is not TableTarget)))
        && RowsMayMove(source, scope);

    /// <summary>What a hint on <paramref name="source"/>, or on the statement, has every table under it read by.</summary>
    internal NameHint HintOn(BoundSource source, ReadScope scope) =>
        new(source.Syntax is NamedTableReference { TableHints.Count: > 0 }, source.Uncommitted, IsScanned(source, scope));

    /// <summary>
    /// Whether nothing another session does moves a row a scan of <paramref name="source"/> has yet to end with: <c>HOLDLOCK</c> or
    /// <c>SERIALIZABLE</c> keeps the range read locked, as a body at <c>SERIALIZABLE</c> does, and one at <c>SNAPSHOT</c> reads what was committed when it
    /// began (observed: What_a_scan_locks_decides_whether_a_row_is_read_twice_or_missed). A level counts only for a table, read with no hint but
    /// those that choose an index, since <c>READCOMMITTED</c> and <c>READCOMMITTEDLOCK</c> undo it, and a view, a function or a derived table may read its
    /// tables with either.
    /// </summary>
    private static bool HoldsWhatItReads(BoundSource source, FlowState state)
    {
        var hints = (source.Syntax as NamedTableReference)?.TableHints ?? [];
        return hints.Any(h => h.HintKind is TableHintKind.HoldLock or TableHintKind.Serializable)
            || (source.Target is TableTarget && state.Isolation is IsolationLevel.Serializable or IsolationLevel.Snapshot
                && hints.All(h => h is IndexTableHint or ForceSeekTableHint || h.HintKind is TableHintKind.ForceScan or TableHintKind.ForceSeek));
    }

    /// <summary>
    /// Whether <paramref name="source"/> is one row for every row <paramref name="query"/> returns, though the query may return many: its key
    /// is fixed whatever the other sources are, and it isn't on an outer join's optional side, which is null-extended for some rows. Then
    /// <c>FOR JSON AUTO</c>, whose outermost source it is, nests every row in one object (observed:
    /// Auto_writes_one_object_for_each_row_of_its_outermost_table_that_stays_the_same). Counted as committed, as <see cref="Of"/> may be.
    /// </summary>
    public bool IsOneRow(BoundSource source, QuerySpecification query, ReadScope scope) =>
        source.Optional is null && !Typer.SuperAggregate(query) && Fixed(query, scope, readUncommitted: false, CountedAs.Committed, alone: true)?.Contains(source) == true;

    /// <summary>
    /// Whether <paramref name="source"/> is on an <c>APPLY</c>'s right side, read for each row of its left, so that one row of it is one for each
    /// of those (observed: Auto_writes_one_object_for_each_row_of_its_outermost_table_that_stays_the_same).
    /// </summary>
    private static bool IsApplied(BoundSource source, QuerySpecification query)
    {
        bool Within(TableReference reference, bool applied) => reference switch
        {
            UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply } apply =>
                Within(apply.FirstTableReference, applied) || Within(apply.SecondTableReference, true),
            JoinTableReference join => Within(join.FirstTableReference, applied) || Within(join.SecondTableReference, applied),
            JoinParenthesisTableReference parenthesis => Within(parenthesis.Join, applied),
            _ => applied && ReferenceEquals(reference, source.Syntax),
        };

        return query.FromClause?.TableReferences.Any(r => Within(r, applied: false)) == true;
    }

    private static bool HasFullJoin(TableReference reference) => reference switch
    {
        QualifiedJoin { QualifiedJoinType: QualifiedJoinType.FullOuter } => true,
        JoinTableReference join => HasFullJoin(join.FirstTableReference) || HasFullJoin(join.SecondTableReference),
        JoinParenthesisTableReference parenthesis => HasFullJoin(parenthesis.Join),
        _ => false,
    };

    /// <summary>
    /// Whether a FROM clause is only cross joins (or commas) of relations of exactly one row each, which is one row (observed:
    /// A_cross_join_of_two_one_row_queries_is_one_row_and_with_an_empty_side_none). An inner join's ON or an APPLY may drop it.
    /// </summary>
    private static bool AllOneRow(QuerySpecification query, ReadScope scope)
    {
        static bool Crossed(TableReference reference) => reference switch
        {
            UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossJoin } cross => Crossed(cross.FirstTableReference) && Crossed(cross.SecondTableReference),
            JoinParenthesisTableReference parenthesis => Crossed(parenthesis.Join),
            JoinTableReference => false,
            _ => true,
        };

        return query.FromClause is { TableReferences: var references }
            && references.All(Crossed)
            && scope.Bound.Sources.Count > 0
            && scope.Bound.Sources.All(s => s.Target is RelationTarget && scope.Of(s) is { Why: null, Rows: IrCardinality.One, AtLeastOne: true });
    }

    private static void JoinConditions(TableReference reference, ReadScope scope, List<Fixing> into)
    {
        switch (reference)
        {
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.Inner } join:
                JoinConditions(join.FirstTableReference, scope, into);
                JoinConditions(join.SecondTableReference, scope, into);
                into.AddRange(Conjuncts(join.SearchCondition).Select(c => new Fixing(c, Typer.Sources(join, scope))));
                break;
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.LeftOuter } join:
                JoinConditions(join.FirstTableReference, scope, into);
                JoinConditions(join.SecondTableReference, scope, into);
                into.AddRange(Conjuncts(join.SearchCondition).Select(c => new Fixing(c, Typer.Sources(join.SecondTableReference, scope))));
                break;
            case QualifiedJoin { QualifiedJoinType: QualifiedJoinType.RightOuter } join:
                // A left join mirrored: its ON fixes only its optional side, the left.
                JoinConditions(join.FirstTableReference, scope, into);
                JoinConditions(join.SecondTableReference, scope, into);
                into.AddRange(Conjuncts(join.SearchCondition).Select(c => new Fixing(c, Typer.Sources(join.FirstTableReference, scope))));
                break;
            case UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossJoin } cross:
                JoinConditions(cross.FirstTableReference, scope, into);
                JoinConditions(cross.SecondTableReference, scope, into);
                break;
            case UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply } apply:
                // No ON of its own; the joins on either side keep theirs. An OUTER APPLY's right side gives one null-extended
                // row when it has none, so one that matches at most one row per outer row keeps the bound, as a left join's.
                JoinConditions(apply.FirstTableReference, scope, into);
                JoinConditions(apply.SecondTableReference, scope, into);
                break;
            case JoinParenthesisTableReference parenthesis:
                JoinConditions(parenthesis.Join, scope, into);
                break;
        }
    }

    /// <summary>A column of a source's key: a table's by name, a relation's by position; with its built-in type, when known.</summary>
    private sealed record KeyColumn(string? Name, int Ordinal, BuiltInType? Type);

    /// <summary>The conjuncts of a condition joined by AND, through parentheses.</summary>
    private static List<BooleanExpression> Conjuncts(BooleanExpression condition)
    {
        // One list for the whole condition: an iterator for each AND would pass every conjunct through all those above it.
        var found = new List<BooleanExpression>();
        Add(condition);
        return found;

        void Add(BooleanExpression part)
        {
            switch (part)
            {
                case BooleanParenthesisExpression p:
                    Add(p.Expression);
                    break;
                case BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And } and:
                    Add(and.FirstExpression);
                    Add(and.SecondExpression);
                    break;
                default:
                    found.Add(part);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether a condition fixes this column of this source, given the sources already fixed. For the warning (<paramref name="committed"/>)
    /// <c>key IN (@p)</c> fixes it, and so does any expression that is one value for the whole query (<see cref="IsOneValue"/>).
    /// </summary>
    private bool Fixes(Fixing fixing, BoundSource source, KeyColumn column, ReadScope scope, HashSet<BoundSource> fixedSources, bool committed)
    {
        if (fixing.Within is { } within && !within.Contains(source))
            return false;

        // A view's key column is its table's, unchanged (ViewKeys), so it compares in that column's type and collation.
        bool IsKeyColumn(ScalarExpression e) =>
            Typer.Strip(e) is ColumnReferenceExpression { Collation: null } reference
            && binder.Resolve(reference, scope.Bound) switch
            {
                TableColumn bound => ReferenceEquals(bound.Source, source) && column.Name is { } name && NameComparison.Folds(bound.Column.Name, name),
                RelationColumn local => ReferenceEquals(local.Source, source) && column.Name is null && local.Ordinal == column.Ordinal,
                _ => false,
            };

        switch (fixing.Condition)
        {
            case BooleanIsNullExpression { IsNot: false } isNull:
                return IsKeyColumn(isNull.Expression);
            case BooleanComparisonExpression { ComparisonType: BooleanComparisonType.Equals } equals:
            {
                ScalarExpression other;
                if (IsKeyColumn(equals.FirstExpression))
                    other = equals.SecondExpression;
                else if (IsKeyColumn(equals.SecondExpression))
                    other = equals.FirstExpression;
                else
                    return false;

                return IsFixedBy(other);
            }

            case InPredicate { NotDefined: false, Subquery: null, Values: [var only] } among when committed && IsKeyColumn(among.Expression):
                return IsFixedBy(only);

            default:
                return false;
        }

        bool IsFixedBy(ScalarExpression value) =>
            column.Type is { } keyType
            && ((ValueType(Typer.Strip(value), source, scope, fixedSources) is { } valueType && InKeysType(keyType, valueType))
                || (committed && IsOneValue(Typer.Strip(value), keyType, scope, fixedSources)));
    }

    /// <summary>
    /// Whether an expression is one value for the whole query, for the warning alone: it is computed (<c>SCOPE_IDENTITY()</c>,
    /// <c>ISNULL(@p, 0)</c>, a scalar subquery), reads no column of a source that isn't fixed, and calls nothing that gives each row a value of
    /// its own. Its type has to leave the key as it is, as a variable's has (<see cref="InKeysType"/>): a <c>varchar</c> key compared with an
    /// <c>int</c>, or a <c>bigint</c> key with a <c>float</c>, is converted, and two keys can become one value (observed:
    /// A_key_converted_to_the_type_it_is_compared_with_can_match_several_rows). Where the type isn't known (<see cref="OperandTypes"/>), a
    /// string key isn't taken to be fixed and any other is, which can leave a warning out for a <c>float</c>.
    /// </summary>
    private bool IsOneValue(ScalarExpression value, BuiltInType key, ReadScope scope, HashSet<BoundSource> fixedSources)
    {
        if (value is Microsoft.SqlServer.TransactSql.ScriptDom.Literal or VariableReference or ColumnReferenceExpression or PrimaryExpression { Collation: not null })
            return false;
        var parts = new ValueParts();
        value.Accept(parts);
        if (parts.ForEachRow || !parts.Columns.TrueForAll(c => IsSame(c, scope.Bound)))
            return false;
        // Types of its own, not the summaries' (Summaries.OperandTypes): those know the CTEs bound so far, so what they answer here, and
        // would remember for the checks of what CREATE refuses, would depend on what was asked before.
        if (new OperandTypes(summaries).Of(value, scope.Bound, binder) is { } type ? !InKeysType(key, new KeyValue(type.Type?.Type)) : key.Family == TypeFamily.String)
            return false;

        // A subquery's names are bound in its own scope first; one nested deeper is read in that scope too, which finds a column of this query's
        // where there may be none, and so only warns more.
        return parts.Subqueries.TrueForAll(s =>
        {
            if (binder.Bind(s.QueryExpression, scope.Bound, scope.Names) is not BoundSpecification bound)
                return false;
            var inside = new ColumnFinder();
            s.Accept(inside);
            return inside.Found.TrueForAll(c => IsSame(c, bound.Scope));
        });

        bool IsSame(ColumnReferenceExpression column, QueryScope within) =>
            column.ColumnType == ColumnType.Wildcard || binder.Resolve(column, within) switch
            {
                TableColumn table => !Varies(table.Source),
                RelationColumn relation => !Varies(relation.Source),
                _ => false,
            };

        bool Varies(BoundSource source) => scope.Bound.Sources.Contains(source, ReferenceEqualityComparer.Instance) && !fixedSources.Contains(source);
    }

    /// <summary>What an expression is computed from: the columns outside its subqueries, and those subqueries.</summary>
    private sealed class ValueParts : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        public List<ScalarSubquery> Subqueries { get; } = [];

        /// <summary>Whether it calls a function that gives each row a value of its own.</summary>
        public bool ForEachRow { get; private set; }

        public override void ExplicitVisit(ScalarSubquery node) => Subqueries.Add(node);

        public override void Visit(ColumnReferenceExpression node) => Columns.Add(node);

        public override void Visit(NextValueForExpression node) => ForEachRow = true;

        public override void Visit(FunctionCall node) =>
            ForEachRow |= node.CallTarget is null && BuiltInFunctions.Named(node.FunctionName.Value) is { } function
                && (function == ScalarFunctions.NewId || function == ScalarFunctions.CryptGenRandom);
    }

    /// <summary>
    /// The built-in type of a value that is the same for every row of the query, with no COLLATE of its own; null when it
    /// is not such a value, or its type is not known. A null literal is <see cref="KeyValue.Null"/>: it matches no row.
    /// </summary>
    private KeyValue? ValueType(ScalarExpression value, BoundSource keySource, ReadScope scope, HashSet<BoundSource> fixedSources)
    {
        return value switch
        {
            PrimaryExpression { Collation: not null } => null,
            NullLiteral => KeyValue.Null,
            IntegerLiteral literal => new KeyValue(long.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= int.MaxValue ? BuiltInType.Int : BuiltInType.Numeric),
            NumericLiteral => new KeyValue(BuiltInType.Numeric),
            // A literal holding a SQLCMD variable is its value once deployed, which may not even be a string (decision 0046).
            StringLiteral literal when SqlcmdVariableReference.IsIn(literal) => null,
            StringLiteral literal => new KeyValue(literal.IsNational ? BuiltInType.NVarChar : BuiltInType.VarChar),
            VariableReference variable => Binder.Resolve(variable, scope.Names) switch
            {
                ParameterVariable parameter => KeyValue.Of(SchemaRules.ResolveType(model, parameter.Parameter.Type)?.Type),
                LocalVariable local => KeyValue.Of(SchemaRules.ResolveType(model, local.Type)?.Type),
                UndeclaredVariable or CaseVariantVariable => null,
            },
            ColumnReferenceExpression reference => binder.Resolve(reference, scope.Bound) switch
            {
                // A column of an enclosing query is one value while this query runs; one of this query is, once its
                // source is fixed. Never the key's own source: t.id = t.n fixes nothing.
                TableColumn bound when !ReferenceEquals(bound.Source, keySource)
                    && (!scope.Bound.Sources.Contains(bound.Source, ReferenceEqualityComparer.Instance) || fixedSources.Contains(bound.Source))
                    => KeyValue.Of(SchemaRules.ResolveType(model, bound.Column.Type)?.Type),

                // So is a column of a body's table, a CTE or a derived table, of its value's SQL type. A string one only of
                // a body's table: a COLLATE inside a CTE or derived table stays explicit outside it, so key = d.v compares
                // under d.v's collation, not the key's (A_derived_table_s_explicit_collation_compares_a_key_under_it).
                // A table's column is implicit, and one of another collation than the key's is refused (468).
                RelationColumn local when !ReferenceEquals(local.Source, keySource)
                    && (!scope.Bound.Sources.Contains(local.Source, ReferenceEqualityComparer.Instance) || fixedSources.Contains(local.Source))
                    && scope.Sources.TryGetValue(local.Source, out var values) && values.Values is { } columns
                    && (columns[local.Ordinal].Shape as ScalarShape)?.BuiltIn?.Type is { } type
                    && (type.Family != TypeFamily.String || local.Relation is TemporaryTable or TableVariable)
                    => new KeyValue(type),
                _ => null,
            },
            _ => null,
        };
    }

    /// <summary>A value compared with a key: of a built-in type, or the NULL literal (<see cref="Type"/> null).</summary>
    private sealed record KeyValue(BuiltInType? Type)
    {
        public static KeyValue Null { get; } = new((BuiltInType?)null);

        public static KeyValue? Of(BuiltInType? type) => type is null ? null : new KeyValue(type);
    }

    /// <summary>
    /// Whether <c>key = value</c> compares in the key's own terms, so that it matches only rows whose key equals one value,
    /// of which a unique key has one at most. SQL Server converts the side of lower precedence to the other's type, and
    /// compares strings under the key's collation when the value is a literal or variable (its collation is the database's
    /// default, and the column's wins) or a column (a different one is an error, 468). So it is enough that the key is
    /// not converted, or only widened without merging values:
    /// <list type="bullet">
    /// <item>the same type, or both integers, or both exact decimals, or an integer with a decimal (each widens exactly);</item>
    /// <item>varchar or char with varchar or char;</item>
    /// <item>nvarchar or nchar with any of the four string types: a varchar value becomes nvarchar, the key is unchanged;</item>
    /// <item>a key of any type but a string or binary type with a string value, which is converted to the key's type.</item>
    /// </list>
    /// A varchar key with an nvarchar value is not: the key becomes nvarchar, compared by Unicode rules, under which a SQL
    /// collation's distinct varchar values can be equal (observed). Nor is a string key with a number (observed). sql_variant
    /// compares across types, and is left out.
    /// </summary>
    private static bool InKeysType(BuiltInType key, KeyValue value)
    {
        if (value.Type is not { } type)
            return true;
        if (key == BuiltInType.SqlVariant || type == BuiltInType.SqlVariant)
            return false;
        if (key == type)
            return true;
        static bool Exact(BuiltInType t) => t.Family is TypeFamily.Integer or TypeFamily.Decimal;
        static bool Text(BuiltInType t) => t.Family == TypeFamily.String;
        if (Exact(key) && Exact(type))
            return true;
        if (Text(key) && Text(type) && (key.IsNational || !type.IsNational))
            return true;
        return !Text(key) && key.Family != TypeFamily.Binary && Text(type);
    }
}
