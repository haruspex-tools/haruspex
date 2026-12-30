using System.Collections.Immutable;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What the conditions being read prove: the filters of each query whose select list is being read (<c>WHERE</c>, an inner
/// join's <c>ON</c>, <c>HAVING</c>; Typer.Refinement.cs) and the conditions of each <c>CASE</c> or <c>IIF</c> branch being read
/// (Typer.Case.cs). One immutable environment, with one set of lookups: entering a query or a branch extends it
/// (<see cref="With"/>), leaving gives back the one before. The guide's chapter <c>docs/internals/06-flow-joins-and-fixed-points.md</c>,
/// "What conditions prove", explains it.
/// </summary>
/// <remarks>
/// A filter and a branch prove different things, which <see cref="Proof"/> keeps apart. A filter proves a column non-null
/// wherever its source's row is there, so an outer join around the query may still null-extend it; a branch tested the
/// value itself, in the same row after any grouping, so a column it proves is non-null whatever else made it nullable
/// (observed: A_case_branch_runs_only_when_its_condition_is_true_and_later_ones_only_when_earlier_were_not), but only as read
/// from that row: a window function that reads another row (<c>LAG</c>, <c>FIRST_VALUE</c>) reads it under
/// <see cref="InAnotherRow"/>. Sources are compared by reference, since two sources of one table in two scopes are equal as
/// records.
/// </remarks>
internal sealed class Facts
{
    private readonly ImmutableList<Frame> frames;

    private Facts(ImmutableList<Frame> frames)
    {
        this.frames = frames;
    }

    /// <summary>Nothing proved: outside every query and branch.</summary>
    public static Facts None { get; } = new([]);

    /// <summary>How strongly a column is proved non-null.</summary>
    public enum Proof
    {
        /// <summary>Not proved.</summary>
        None,

        /// <summary>By a filter: non-null wherever its source's row is there, which an outer join may null-extend.</summary>
        WhereTheRowIsThere,

        /// <summary>By a branch that tested the value itself: non-null, whatever else made it nullable.</summary>
        OfTheValue,
    }

    /// <summary>These facts and what <paramref name="found"/> proves: for reading a query's select list, or a branch.</summary>
    public Facts With(Found found) => found.AddedTo(this);

    /// <summary>
    /// These facts where a value is read from another row of the query's result than the one being read: the argument of
    /// <c>LAG</c>, <c>LEAD</c>, <c>FIRST_VALUE</c> and <c>LAST_VALUE</c>. A filter holds of every row the query keeps, so of
    /// every row a window reads, and a variable has one value throughout the statement; but a branch tested its columns, rows
    /// and aggregates in the current row only, so those proofs are dropped (observed:
    /// A_branch_proves_nothing_of_the_other_rows_lag_lead_first_value_and_last_value_read).
    /// </summary>
    public Facts InAnotherRow() => new([.. frames.Select(f => f.Strength == Proof.OfTheValue ? f.OfVariablesOnly() : f)]);

    /// <summary>
    /// These facts where an aggregate may read rows of other groups than its own, as an approximate percentile does where its
    /// query groups by ROLLUP, CUBE or GROUPING SETS: what WHERE and the joins' ON prove of every row, and not what HAVING proves
    /// of the groups it keeps, nor what a branch tested of one (observed:
    /// An_approximate_percentile_of_a_rollup_cube_or_grouping_set_may_be_another_groups_value). Over a plain grouping, which
    /// reads its own rows, only a branch's proofs are dropped, which claims less.
    /// </summary>
    public Facts InAnyGroup() => new([.. InAnotherRow().frames.Select(f => f.OfRows ?? f)]);

    /// <summary>How strongly a column, by its source and key among the source's columns, is proved non-null.</summary>
    public Proof Proved(BoundSource source, ColumnKey key) =>
        frames.Where(f => f.Values.TryGetValue(source, out var keys) && keys.Contains(key)).Select(f => f.Strength).Aggregate(Proof.None, Stronger);

    /// <summary>
    /// The stronger of two proofs, by an order written here rather than read from the enum's values: proving the value itself
    /// says more than proving it where the row is there, which says more than nothing.
    /// </summary>
    private static Proof Stronger(Proof a, Proof b) => Rank(a) >= Rank(b) ? a : b;

    private static int Rank(Proof proof) => proof switch
    {
        Proof.None => 0,
        Proof.WhereTheRowIsThere => 1,
        Proof.OfTheValue => 2,
    };

    /// <summary>
    /// The value sets filters prove of a column, by its source and key (<see cref="Found.Set"/>): every non-null value read from it
    /// is in each. Only a filter proves one; a branch's tests decide later branches instead (Typer.Case.cs).
    /// </summary>
    public IEnumerable<FilterValues> Sets(BoundSource source, ColumnKey key) =>
        frames.SelectMany(f => f.Sets.TryGetValue(source, out var keys) && keys.TryGetValue(key, out var sets) ? sets : []);

    /// <summary>Whether a source's row is proved there, not null-extended by an outer join.</summary>
    public bool Matched(BoundSource source) => frames.Any(f => f.Rows.Contains(source));

    /// <summary>Whether a variable or parameter is proved non-null: a branch tested it, and it has one value throughout an expression.</summary>
    public bool Proved(LocalName variable) => frames.Any(f => f.Variables.Contains(variable));

    /// <summary>Whether an aggregate of <paramref name="query"/> is proved non-null: by HAVING, or by a branch read in that query's row.</summary>
    public bool Proved(QuerySpecification? query, AggregateKey aggregate) =>
        query is not null && frames.Any(f => ReferenceEquals(f.Query, query) && f.Aggregates.Contains(aggregate));

    /// <summary>
    /// Why a column of <paramref name="source"/> read now may be NULL in a super-aggregate row: its query groups by ROLLUP,
    /// CUBE or GROUPING SETS, and the column is read outside that query's aggregates (<paramref name="aggregating"/>).
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="key">The column's key among the source's, which a proof that the row doesn't total over it goes by; null for a graph table's own.</param>
    /// <param name="aggregating">The queries whose aggregates' arguments are being read.</param>
    public IrNullReason? Rolled(BoundSource source, ColumnKey? key, IReadOnlyList<QuerySpecification?> aggregating) =>
        key is not null && frames.Any(f => f.OwnValues.Any(i => i.Is(source, key)))
            ? null
            : frames.FirstOrDefault(f => f.Rolled is not null && f.Own.Contains(source) && !aggregating.Any(q => ReferenceEquals(q, f.Query)))?.Rolled;

    /// <summary>What <paramref name="query"/> is grouped by, where it has subtotal rows and its rows are being read; null otherwise.</summary>
    public GroupedExpressions? GroupedBy(QuerySpecification? query) =>
        query is null ? null : frames.FirstOrDefault(f => f.Grouped is not null && ReferenceEquals(f.Query, query))?.Grouped;

    /// <summary>
    /// The query that groups by an expression read now, where the row read is proved to hold the group's own value of it, and whether the value read is proved not to be null; null where neither is. The query
    /// is null where only the second is: that is of the value the row holds, and says nothing of the group's rows, which an aggregate reads.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it stands in.</param>
    /// <param name="aggregating">The queries whose aggregates' arguments are being read.</param>
    public (QuerySpecification? Query, bool IsNotNull)? OfItsGroup(ScalarExpression expression, QueryScope scope, IReadOnlyList<QuerySpecification?> aggregating)
    {
        if (frames.All(f => f.OwnValues.IsEmpty && f.NotNull.IsEmpty))
            return null;
        foreach (var frame in frames)
        {
            if (frame.Grouped?.ItemOf(expression, scope) is not { Column: null } item)
                continue;
            var isNotNull = frames.Any(p => p.NotNull.Contains(item));
            if (frames.Any(p => p.OwnValues.Contains(item)))
                return (frame.Query, isNotNull);
            if (isNotNull && !aggregating.Any(q => ReferenceEquals(q, frame.Query)))
                return (null, true);
        }

        return null;
    }

    /// <summary>
    /// Why an expression read now may be NULL as a whole in a super-aggregate row: it may be one that its query, or one around it, is grouped by (<see cref="GroupedExpressions"/>), read
    /// outside that query's aggregates.
    /// </summary>
    public IEnumerable<IrNullReason> Rolled(ScalarExpression expression, QueryScope scope, IReadOnlyList<QuerySpecification?> aggregating) =>
        from frame in frames
        where frame.Rolled is not null && frame.Grouped is { } grouped && !aggregating.Any(q => ReferenceEquals(q, frame.Query)) && grouped.MayBe(expression, scope)
        select frame.Rolled;

    /// <summary>
    /// What one query's filters or one branch's conditions proved, as <see cref="Found"/> gathered it. Its sources are sets by
    /// identity, and the environment is read, never compared, so nothing compares two frames.
    /// </summary>
    private sealed class Frame(
        Proof strength,
        QuerySpecification? query,
        ImmutableHashSet<BoundSource> own,
        IrNullReason? rolled,
        GroupedExpressions? grouped,
        ImmutableDictionary<BoundSource, ImmutableHashSet<ColumnKey>> values,
        ImmutableHashSet<BoundSource> rows,
        ImmutableHashSet<LocalName> variables,
        ImmutableHashSet<AggregateKey> aggregates,
        ImmutableDictionary<BoundSource, ImmutableDictionary<ColumnKey, ImmutableList<FilterValues>>> sets,
        ImmutableHashSet<GroupedExpressions.Item> ownValues,
        ImmutableHashSet<GroupedExpressions.Item> notNull,
        Frame? ofRows = null)
    {
        /// <summary>What the filters prove of every row, before <c>HAVING</c> (<see cref="Found.Grouped"/>); null where that is all they prove.</summary>
        public Frame? OfRows { get; } = ofRows;

        public Proof Strength { get; } = strength;

        public QuerySpecification? Query { get; } = query;

        public ImmutableHashSet<BoundSource> Own { get; } = own;

        public IrNullReason? Rolled { get; } = rolled;

        public GroupedExpressions? Grouped { get; } = grouped;

        public ImmutableDictionary<BoundSource, ImmutableHashSet<ColumnKey>> Values { get; } = values;

        public ImmutableHashSet<BoundSource> Rows { get; } = rows;

        public ImmutableHashSet<LocalName> Variables { get; } = variables;

        public ImmutableHashSet<AggregateKey> Aggregates { get; } = aggregates;

        public ImmutableDictionary<BoundSource, ImmutableDictionary<ColumnKey, ImmutableList<FilterValues>>> Sets { get; } = sets;

        /// <summary>The items that are the group's own value in the row read, which doesn't total over them.</summary>
        public ImmutableHashSet<GroupedExpressions.Item> OwnValues { get; } = ownValues;

        /// <summary>The items that aren't null in the row read, whatever makes them so in others. Such a value may still not be the group's own.</summary>
        public ImmutableHashSet<GroupedExpressions.Item> NotNull { get; } = notNull;

        /// <summary>This frame with only what it proves of variables, which hold the same value in every row.</summary>
        public Frame OfVariablesOnly() => new(
            Strength,
            Query,
            Own,
            Rolled,
            Grouped,
            ImmutableDictionary.Create<BoundSource, ImmutableHashSet<ColumnKey>>(ReferenceEqualityComparer.Instance),
            ImmutableHashSet.Create<BoundSource>(ReferenceEqualityComparer.Instance),
            Variables,
            [],
            Sets,
            [],
            []);
    }

    /// <summary>
    /// What one query's filters, or one branch's conditions, prove: gathered while they are read, then added to the
    /// environment whole by <see cref="With"/>.
    /// </summary>
    /// <param name="strength">A filter's proof or a branch's.</param>
    /// <param name="query">The query whose row is read, whose aggregates may be proved; null outside a query.</param>
    /// <param name="own">The query's own sources, those of its FROM; none for a branch.</param>
    public sealed class Found(Proof strength, QuerySpecification? query, IEnumerable<BoundSource> own)
    {
        private readonly Dictionary<BoundSource, HashSet<ColumnKey>> values = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<BoundSource> rows = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<LocalName> variables = [];
        private readonly HashSet<AggregateKey> aggregates = [];
        private readonly Dictionary<BoundSource, Dictionary<ColumnKey, List<FilterValues>>> sets = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<GroupedExpressions.Item> kept = [];
        private readonly HashSet<GroupedExpressions.Item> notNull = [];
        private GroupedExpressions? provedOf;
        private Frame? ofRows;

        /// <summary>The query's own sources, those of its FROM, not an enclosing query's.</summary>
        public ImmutableHashSet<BoundSource> Own { get; } = ImmutableHashSet.CreateRange<BoundSource>(ReferenceEqualityComparer.Instance, own);

        /// <summary>
        /// Where the query groups by ROLLUP, CUBE or GROUPING SETS, whose super-aggregate rows hold NULL in its grouped
        /// columns (observed: Rollup_cube_and_grouping_sets_add_rows_whose_grouped_columns_are_null); null otherwise.
        /// </summary>
        public IrNullReason? Rolled { get; init; }

        /// <summary>What such a query is grouped by, for the expressions that are NULL as a whole in those rows.</summary>
        public GroupedExpressions? Expressions { get; init; }

        /// <summary>A column proved non-null, by its source and its key among the source's columns.</summary>
        public void Value(BoundSource source, ColumnKey key)
        {
            if (!values.TryGetValue(source, out var keys))
                values[source] = keys = [];
            keys.Add(key);
        }

        /// <summary>A value set a filter proves of a column, by its source and key: what each non-null value read from it is one of.</summary>
        public void Set(BoundSource source, ColumnKey key, FilterValues set)
        {
            if (!sets.TryGetValue(source, out var keys))
                sets[source] = keys = [];
            if (!keys.TryGetValue(key, out var list))
                keys[key] = list = [];
            list.Add(set);
        }

        /// <summary>A source whose row is proved there: a null-extended row has every column NULL.</summary>
        public void Row(BoundSource source) => rows.Add(source);

        /// <summary>A variable or parameter proved non-null.</summary>
        public void Variable(LocalName name) => variables.Add(name);

        /// <summary>An aggregate of the query proved non-null: each is computed once per group.</summary>
        public void Aggregate(AggregateKey aggregate) => aggregates.Add(aggregate);

        /// <summary>An item of the query's <c>GROUP BY</c> that the row read is proved not to total over.</summary>
        public void Kept(GroupedExpressions of, GroupedExpressions.Item item)
        {
            provedOf = of;
            kept.Add(item);
        }

        /// <summary>An item of the query's <c>GROUP BY</c> that is proved not null in the row read.</summary>
        public void NotNull(GroupedExpressions of, GroupedExpressions.Item item)
        {
            provedOf = of;
            notNull.Add(item);
        }

        /// <summary>
        /// Keeps what is proved so far apart, as what holds of every row, where the query groups by ROLLUP, CUBE or GROUPING
        /// SETS: what is proved from here on is of the groups <c>HAVING</c> keeps (<see cref="InAnyGroup"/>).
        /// </summary>
        public void Grouped() => ofRows = Rolled is null ? null : ToFrame();

        /// <summary>Forgets every proof, keeping the query's own sources and rollup: for a cursor's row, read again when fetched.</summary>
        public void Forget()
        {
            values.Clear();
            rows.Clear();
            variables.Clear();
            aggregates.Clear();
            sets.Clear();
            kept.Clear();
            notNull.Clear();
            ofRows = null;
        }

        /// <summary>The same proofs, of a branch's conditions, to add to without changing these.</summary>
        public Found Copy()
        {
            var copy = new Found(strength, query, Own) { Rolled = Rolled, ofRows = ofRows };
            foreach (var (source, keys) in values)
                copy.values[source] = [.. keys];
            copy.rows.UnionWith(rows);
            copy.variables.UnionWith(variables);
            copy.aggregates.UnionWith(aggregates);
            copy.provedOf = provedOf;
            copy.kept.UnionWith(kept);
            copy.notNull.UnionWith(notNull);
            foreach (var (source, keys) in sets)
                copy.sets[source] = keys.ToDictionary(k => k.Key, k => k.Value.ToList());
            return copy;
        }

        internal Facts AddedTo(Facts facts) => new(facts.frames.Add(ToFrame()));

        private Frame ToFrame() => new(
            strength,
            query,
            Own,
            Rolled,
            Expressions,
            values.ToImmutableDictionary<KeyValuePair<BoundSource, HashSet<ColumnKey>>, BoundSource, ImmutableHashSet<ColumnKey>>(p => p.Key, p => [.. p.Value], ReferenceEqualityComparer.Instance),
            ImmutableHashSet.CreateRange<BoundSource>(ReferenceEqualityComparer.Instance, rows),
            [.. variables],
            [.. aggregates],
            sets.ToImmutableDictionary<KeyValuePair<BoundSource, Dictionary<ColumnKey, List<FilterValues>>>, BoundSource, ImmutableDictionary<ColumnKey, ImmutableList<FilterValues>>>(
                p => p.Key,
                p => p.Value.ToImmutableDictionary(q => q.Key, q => q.Value.ToImmutableList()),
                ReferenceEqualityComparer.Instance),
            [.. provedOf?.OwnValues(kept, notNull) ?? []],
            [.. notNull],
            ofRows);
    }
}
