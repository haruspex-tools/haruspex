using System.Globalization;
using System.Text;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which expressions of a query with subtotal rows may be one it is grouped by, and so NULL as a whole in a row that totals over it, whatever they are of (observed:
/// <c>GroupedExpressionObservationTests</c>; docs/decisions/0269-a-grouped-expression-is-null-in-a-subtotal-row.md).
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it goes by columns.</b> The server takes one expression for another written differently, such as a <c>COALESCE</c> for its <c>CASE</c>, so no comparison of what is written
/// finds them all. But outside its aggregates it takes a column of the query only where the column is grouped alone or is inside a grouped expression. So an expression with a column that is
/// neither grouped alone nor inside a smaller grouped expression may be a grouped one itself, and no other is: where both could be, the server works it out from the column, or from the smaller one.
/// </para>
/// <para>What it finds that isn't one only claims less.</para>
/// </remarks>
internal sealed class GroupedExpressions
{
    private readonly Binder binder;
    private readonly IReadOnlyCollection<BoundSource> own;
    private readonly List<Resolution> alone = [];
    private readonly List<Resolution> named = [];
    private readonly HashSet<string> rolled = new(StringComparer.Ordinal);

    /// <summary>
    /// Those listed beside the subtotals, which no row totals over: but only where no other item reads a column of theirs, since the server works them out from a smaller one that is totalled over
    /// (observed: <c>A_plain_expression_over_one_that_is_totalled_over_is_null_with_it</c>).
    /// </summary>
    private readonly HashSet<string> always = new(StringComparer.Ordinal);

    private readonly Dictionary<string, Item> listed = new(StringComparer.Ordinal);

    /// <summary>What each item reads, with its key, or null where that isn't known.</summary>
    private readonly List<(string? Key, List<Resolution> Reads)> reads = [];

    private readonly Dictionary<ScalarExpression, string?> keys = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ScalarExpression, bool> answers = new(ReferenceEqualityComparer.Instance);

    /// <summary>Reads what a query is grouped by.</summary>
    /// <param name="grouping">The query's <c>GROUP BY</c>.</param>
    /// <param name="scope">The query's scope.</param>
    /// <param name="binder">The binder of the module.</param>
    public GroupedExpressions(GroupByClause grouping, QueryScope scope, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(grouping);
        ArgumentNullException.ThrowIfNull(scope);
        this.binder = binder;
        own = new HashSet<BoundSource>(scope.Sources, ReferenceEqualityComparer.Instance);
        var items = new Items();
        grouping.Accept(items);
        var plain = items.Found.Where(i => grouping.GroupByOption == GroupByOption.None && grouping.GroupingSpecifications.Contains(i)).ToList();
        var totalled = items.Found.Except(plain).SelectMany(i => Reads(i.Expression)).ToList();
        foreach (var item in items.Found)
        {
            var by = Typer.Strip(item.Expression);
            var itself = KeyOf(by, scope);
            reads.Add((itself, Reads(by)));
            if (itself is not null)
                listed.TryAdd(itself, new Item(itself, by is ColumnReferenceExpression read ? binder.Resolve(read, scope) : null));
            if (by is ColumnReferenceExpression { Collation: null } column)
                alone.Add(binder.Resolve(column, scope));
            else if (itself is not { } key)
                continue;
            else if (!plain.Contains(item))
                rolled.Add(key);
            else if (!Reads(by).Any(r => totalled.Any(t => MayShare(r, t))))
                always.Add(key);
        }

        List<Resolution> Reads(ScalarExpression expression)
        {
            var parts = new Parts();
            expression.Accept(parts);
            return [.. parts.Columns.Select(c => binder.Resolve(c.Column, scope))];
        }
    }

    /// <summary>
    /// Whether two columns may be one, or one of them given by an expression that reads what the other is or is made from, since the server reads through some columns
    /// (<see cref="ColumnReads.IsReadThrough"/>). A table's computed column says what it is made from; any other such column may read anything.
    /// </summary>
    private bool MayShare(Resolution one, Resolution other) => (one, other) switch
    {
        (TableColumn a, TableColumn b) => ReferenceEquals(a.Source, b.Source) && MadeFrom(a).Intersect(MadeFrom(b), ReferenceEqualityComparer.Instance).Any(),
        _ => ColumnReads.SourceOf(one) is null || ColumnReads.SourceOf(other) is null || ColumnReads.IsReadThrough(one) || ColumnReads.IsReadThrough(other) || ColumnReads.Same(one, other),
    };

    /// <summary>The stored columns a table's column is made from: itself, or those its expression reads; all of them where one it reads isn't known.</summary>
    private IEnumerable<Column> MadeFrom(TableColumn column)
    {
        if (column.Column.ComputedExpression is not { } expression)
            return [column.Column];
        var parts = new Parts();
        expression.Accept(parts);
        var row = QueryScope.OfRow(new BoundSource(null, new TableTarget(column.Table), null, new NamedTableReference()), NameEnvironment.Empty);
        var read = parts.Columns.Select(c => (binder.Resolve(c.Column, row) as TableColumn)?.Column).ToList();
        return read.Contains(null) ? column.Table.Columns : read.OfType<Column>();
    }

    /// <summary>Whether an expression read outside the query's aggregates, in it or in a query inside it, may be one it is grouped by that some rows total over.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it stands in.</param>
    public bool MayBe(ScalarExpression expression, QueryScope scope)
    {
        if (!answers.TryGetValue(expression, out var answer))
            answers[expression] = answer = expression is not ColumnReferenceExpression && Read(expression, scope);
        return answer;
    }

    /// <summary>The item an expression surely is, written as it is but for white space, comments and the case of a function's name; null for any other.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it stands in.</param>
    public Item? ItemOf(ScalarExpression expression, QueryScope scope) =>
        Typer.Strip(expression) is not Literal and var bare && KeyOf(bare, scope) is { } key ? listed.GetValueOrDefault(key) : null;

    /// <summary>
    /// Those of the items proved that are the group's own value in the row. A column alone is. An expression is worked out from another item that reads a column of its own, with NULL for it where the row
    /// totals over that, so the row must be proved not to total over any such item (observed:
    /// <c>GroupingProofObservationTests.An_expression_that_shares_a_column_with_an_item_that_is_totalled_over_is_null_with_grouping_0</c>). One worked out so may be a value too, which the group's
    /// own isn't, so an expression that isn't null shows nothing of another (observed: <c>GroupingProofObservationTests.One_worked_out_from_an_item_that_is_totalled_over_may_be_a_value_the_group_lacks</c>).
    /// </summary>
    /// <param name="kept">The items that the row doesn't total over.</param>
    /// <param name="notNull">The items that aren't null in it.</param>
    public IEnumerable<Item> OwnValues(IReadOnlySet<Item> kept, IReadOnlySet<Item> notNull)
    {
        return kept.Union(notNull).Where(item => item.Column is not null || !reads.Any(other => other.Key != item.Key
            && !IsThere(other.Key) && other.Reads.Any(o => reads.First(r => r.Key == item.Key).Reads.Any(r => MayShare(r, o)))));

        bool IsThere(string? key) => key is not null && listed[key] is var item && (kept.Contains(item) || (item.Column is not null && notNull.Contains(item)));
    }

    private bool Read(ScalarExpression expression, QueryScope scope)
    {
        var parts = new Parts();
        expression.Accept(parts);

        // What it is itself, in brackets or not, covers its columns only where no row totals over it.
        var whole = Typer.Strip(expression);
        var covering = parts.Expressions
            .Where(e => KeyOf(e, scope) is { } key && (always.Contains(key) || (e.FragmentLength < whole.FragmentLength && rolled.Contains(key))))
            .ToList();

        // Nor is what is inside one that no row totals over, which is read after it (Typer.Selected).
        foreach (var inside in covering.Where(e => KeyOf(e, scope) is { } key && always.Contains(key)).SelectMany(e => parts.Expressions.Where(i => Holds(e, i))))
            answers[inside] = false;
        return parts.Columns.Any(c => IsHeld(c.Column, c.IsNested, scope) && !covering.Any(e => Holds(e, c.Column)));
    }

    /// <summary>Whether a column may be one of the query's own that isn't grouped alone. One of a nested query is taken as this scope binds its name, which claims less.</summary>
    private bool IsHeld(ColumnReferenceExpression column, bool isNested, QueryScope scope) => binder.Resolve(column, scope) switch
    {
        MissingColumn => !isNested,
        var to when ColumnReads.SourceOf(to) is { } source => own.Contains(source) && !alone.Any(a => ColumnReads.Same(a, to)),
        _ => true,
    };

    /// <summary>
    /// What an expression is, so that two with one key are surely one to the server: what is written, but for white space, comments and the case of a function's name, with each column as what it binds to. Null
    /// where a column isn't surely bound, or where it holds a query.
    /// </summary>
    private string? KeyOf(ScalarExpression expression, QueryScope scope)
    {
        if (keys.TryGetValue(expression, out var known))
            return known;
        var parts = new Parts();
        expression.Accept(parts);
        return keys[expression] = parts.HasQuery ? null : Written(expression, parts, scope);
    }

    private string? Written(ScalarExpression expression, Parts parts, QueryScope scope)
    {
        var columns = new Dictionary<int, (int Last, int Index)>();
        foreach (var (column, _) in parts.Columns)
        {
            var to = binder.Resolve(column, scope);
            if (ColumnReads.SourceOf(to) is null || column.Collation is not null)
                return null;
            var index = named.FindIndex(n => ColumnReads.Same(n, to));
            if (index < 0)
            {
                index = named.Count;
                named.Add(to);
            }

            columns[column.FirstTokenIndex] = (column.LastTokenIndex, index);
        }

        var text = new StringBuilder();
        for (var i = expression.FirstTokenIndex; i <= expression.LastTokenIndex; i++)
        {
            var token = expression.ScriptTokenStream[i];
            if (columns.TryGetValue(i, out var column))
            {
                text.Append('\u0001').Append(column.Index.ToString(CultureInfo.InvariantCulture));
                i = column.Last;
            }
            else if (token.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
            {
                text.Append(parts.Functions.Contains(i) ? token.Text.ToUpperInvariant() : token.Text);
            }
            else
            {
                continue;
            }

            text.Append('\u0001');
        }

        return text.ToString();
    }

    private static bool Holds(TSqlFragment outer, TSqlFragment inner) => inner.FirstTokenIndex >= outer.FirstTokenIndex && inner.LastTokenIndex <= outer.LastTokenIndex;

    /// <summary>What a query is grouped by, once however often it is listed. Two are one only where they are the same object.</summary>
    /// <param name="key">Its key.</param>
    /// <param name="column">What it binds to where it is a column alone; null for an expression.</param>
    public sealed class Item(string key, Resolution? column)
    {
        /// <summary>What <see cref="KeyOf"/> gives for it.</summary>
        public string Key { get; } = key;

        /// <summary>What it binds to where it is a column alone; null for an expression.</summary>
        public Resolution? Column { get; } = column;

        /// <summary>Whether it is this column alone.</summary>
        /// <param name="source">The source the column is read through.</param>
        /// <param name="of">The column's key among the source's.</param>
        public bool Is(BoundSource source, ColumnKey of) => Column switch
        {
            TableColumn c => ReferenceEquals(c.Source, source) && ColumnKey.Of(c) == of,
            RelationColumn { Ordinal: >= 0 } c => ReferenceEquals(c.Source, source) && ColumnKey.Of(c) == of,
            _ => false,
        };
    }

    private sealed class Items : TSqlFragmentVisitor
    {
        public List<ExpressionGroupingSpecification> Found { get; } = [];

        public override void Visit(ExpressionGroupingSpecification node) => Found.Add(node);
    }

    /// <summary>What an expression reads outside the aggregates in it, whose arguments are read from the rows a group is made of.</summary>
    private sealed class Parts : TSqlFragmentVisitor
    {
        private int depth;

        public List<(ColumnReferenceExpression Column, bool IsNested)> Columns { get; } = [];

        /// <summary>Every expression in it, itself among them, but none in a nested query.</summary>
        public List<ScalarExpression> Expressions { get; } = [];

        /// <summary>The tokens that name a built-in function.</summary>
        public HashSet<int> Functions { get; } = [];

        public bool HasQuery { get; private set; }

        public override void Visit(ScalarExpression node)
        {
            if (depth == 0 && node is not ColumnReferenceExpression)
                Expressions.Add(node);
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType != ColumnType.Wildcard)
                Columns.Add((node, depth > 0));
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            if (node.CallTarget is null)
                Functions.Add(node.FunctionName.FirstTokenIndex);
            if (depth > 0 || !Typer.IsAggregate(node))
                base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
            HasQuery = true;
            depth++;
            base.ExplicitVisit(node);
            depth--;
        }
    }
}
