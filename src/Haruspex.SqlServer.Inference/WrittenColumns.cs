using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The columns a write stores its values in, of the table it names or, through a view, an inline function, a CTE or a derived table, of the one
/// underneath. The server checks a value against the table's column as it creates the module where every column the write names there is a plain column of one
/// table; where one names an expression's column, or goes through a <c>DISTINCT</c>, a <c>GROUP BY</c>, a table's history or
/// a view <c>WITH CHECK OPTION</c> over a <c>TOP</c>, it creates one through a view, an inline function or a CTE, which fails when it runs (4406, 4403, 4427), and refuses one through a derived table for that (4421, 4418), as it does
/// one that names columns of two tables (4405, 4420). It checks a write through a synonym too, but a module that names one is not
/// warned of (docs/decisions/0225). All observed: <c>RefusedWriteObservationTests</c>.
/// </summary>
/// <param name="summaries">The run's summaries, whose bindings are shared.</param>
/// <param name="types">The types of expressions, which hold the statement's CTEs.</param>
internal sealed class WrittenColumns(Summaries summaries, OperandTypes types)
{
    private readonly DatabaseModel model = summaries.Model;
    private readonly Dictionary<SchemaObject, IReadOnlyList<Plain?>?> columnsOf = new(ReferenceEqualityComparer.Instance);

    /// <summary>The views and inline functions whose rows are those of one table.</summary>
    private readonly HashSet<SchemaObject> oneTable = new(ReferenceEqualityComparer.Instance);

    /// <summary>The views and inline functions the server writes through where no column is named (<see cref="TakesWrites(BoundSource, Binder)"/>).</summary>
    private readonly HashSet<SchemaObject> writable = new(ReferenceEqualityComparer.Instance);

    /// <summary>The columns a write names, or those it writes where it names none; null where one isn't there, or which they are isn't known.</summary>
    /// <param name="target">What it writes.</param>
    /// <param name="from">Its <c>FROM</c>, whose alias the target may be.</param>
    /// <param name="columns">The columns it names, or none.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    /// <param name="known">For a <c>SET</c>, the name the target is known by; null for a list of columns.</param>
    public IReadOnlyList<StoredColumn>? Of(TableReference target, FromClause? from, IList<ColumnReferenceExpression> columns, NameEnvironment names, Binder binder, string? known = null)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return binder.WrittenTable(target, from, names) is { } table ? OfTable(table, columns, known) : Through(target, from, columns, names, binder, stored: true, known);
    }

    /// <summary>
    /// Every column of what a write writes, by the name it has there, with the table's column it is, null for an expression's; or null where which they are isn't known.
    /// </summary>
    /// <param name="target">What it writes.</param>
    /// <param name="from">Its <c>FROM</c>, whose alias the target may be.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<(string Name, Column? Column)>? Named(TableReference target, FromClause? from, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return binder.WrittenTable(target, from, names) is { } table ? [.. table.Columns.Select(c => (c.Name, (Column?)c))] : Exposed(target, from, names, binder)?.ConvertAll(c => (c.Name, c.Plain?.Column));
    }

    /// <summary>
    /// Whether each column a <c>MERGE</c>'s <c>INSERT</c> lists is surely one of what it writes through, by its name alone (observed: <c>RefusedWriteObservationTests</c>). It says so of no
    /// recursive CTE, which the server refuses for itself (4417), and where an identity column is listed, for which it may refuse the module first (1077).
    /// </summary>
    /// <param name="target">What it writes.</param>
    /// <param name="columns">The columns it lists.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public bool HasNames(TableReference target, IList<ColumnReferenceExpression> columns, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(columns);
        return DmlTarget.Source(target, null, model.Names) is { } source && Source(source, names, binder) is { Sources: [{ Target: not RelationTarget { Relation: CommonTable { IsRecursive: true } } }] }
            && Exposed(target, null, names, binder) is { } exposed
            && columns.All(c => Binder.IsNamed(c) && Binder.WrittenColumn(c) is var name
                && exposed.Where(e => model.Names.Compare(e.Name, name) != NameMatch.Different).ToList() is [{ Plain: not { Column.IsIdentity: true } } only] && model.Names.Compare(only.Name, name) == NameMatch.Same);
    }

    /// <summary>The columns an <c>OUTPUT INTO</c> names, as <see cref="Of"/> gives a write's, but only of a table: through a view it is refused for that (330).</summary>
    /// <param name="into">The clause.</param>
    /// <param name="names">The names in force.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<StoredColumn>? OfOutput(OutputIntoClause into, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(into);
        ArgumentNullException.ThrowIfNull(binder);
        return binder.WrittenTable(into.IntoTable, null, names) is { } table ? OfTable(table, into.IntoTableColumns, known: null) : null;
    }

    /// <summary>
    /// Whether the server surely reads what an <c>UPDATE</c> sets and the <c>OUTPUT</c> of any write as it creates the module. Through a view, an inline function or a CTE that
    /// can't take the write it creates the module and reads neither, a variable's value and a subquery there included; it still reads the rest of the statement, with
    /// all that a <c>MERGE</c>'s <c>UPDATE</c> sets (observed: <c>RefusedWriteObservationTests</c>). A derived table that can't take it (4418, 4421) and the table of a
    /// multi-statement function (270) are refused for that.
    /// </summary>
    /// <param name="write">The write.</param>
    /// <param name="from">An <c>UPDATE</c>'s or <c>DELETE</c>'s <c>FROM</c>, or null.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public bool Reads(DataModificationSpecification write, FromClause? from, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(binder);
        var target = DmlTarget.Source(write.Target, from, model.Names);

        // Its FROM may read the table's history, which can't be written (4417, 4421).
        if (target is NamedTableReference { TemporalClause: not null })
            return false;
        if (binder.WrittenTable(write.Target, from, names) is not null)
            return true;
        if (target is null)
            return false;

        // A name of no object known leaves the statement to when it runs, which is the reader's question.
        if (Source(target, names, binder) is not { Sources: [{ Target: RelationTarget } source] })
            return true;
        return write switch
        {
            UpdateSpecification { SetClauses: var clauses } => Changed(clauses) is { Count: > 0 } changed
                ? Through(write.Target, from, changed, names, binder, stored: false, DmlTarget.KnownAs(write, model.Names)) is not null
                : AnyPlain(target, names, binder),
            InsertSpecification insert => Through(write.Target, from, insert.Columns, names, binder, stored: true, known: null) is not null,
            MergeSpecification merge => OfMerge(merge, names, binder, stored: false) is { } columns && (columns.Count > 0 || AnyPlain(target, names, binder)),
            _ => OneTable(source, binder),
        };
    }

    /// <summary>
    /// Whether the server surely reads what an <c>UPDATE</c> sets, as it creates the module or, for a temporary table, as the statement runs. Where the target
    /// is no object of the project, or is named through a synonym, it may stand for a view that can't take the write, so it isn't sure
    /// (observed: <c>UnreadAssignmentObservationTests</c>).
    /// </summary>
    /// <param name="update">The <c>UPDATE</c>.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public bool ReadsSet(UpdateSpecification update, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(update);
        return DmlTarget.IsTemporary(update.Target, update.FromClause, names, model.Names) || (IsOfTheProject(update, names, binder) && Reads(update, update.FromClause, names, binder));
    }

    /// <summary>
    /// Whether what an <c>UPDATE</c> writes is surely known: one of the project's objects by its own name, a table variable, a CTE or a derived table. A synonym,
    /// a temporary table and a name the project lacks aren't.
    /// </summary>
    /// <param name="update">The <c>UPDATE</c>.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public bool IsOfTheProject(UpdateSpecification update, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(update);
        return !DmlTarget.IsTemporary(update.Target, update.FromClause, names, model.Names)
            && DmlTarget.Source(update.Target, update.FromClause, model.Names) is { } target
            && Source(target, names, binder) is { Sources: [{ ThroughSynonym: false, Target: TableTarget or RelationTarget }] };
    }

    /// <summary>
    /// The columns each action of a <c>MERGE</c> through another source stores its values in, or null where they aren't all plain columns of one table (4405), or where one of the
    /// table's columns is named twice, for which the server refuses the module before it looks at a value (264), or by two names, where it may look at one first (<see cref="MergedTwice"/>).
    /// </summary>
    /// <param name="merge">The write.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<StoredColumn>? OfMerge(MergeSpecification merge, NameEnvironment names, Binder binder) => OfMerge(merge, names, binder, stored: true);

    private List<StoredColumn>? OfMerge(MergeSpecification merge, NameEnvironment names, Binder binder, bool stored)
    {
        ArgumentNullException.ThrowIfNull(merge);
        ArgumentNullException.ThrowIfNull(binder);
        var known = DmlTarget.KnownAs(merge, model.Names);
        var named = new List<ColumnReferenceExpression>();
        foreach (var action in merge.ActionClauses.Select(c => c.Action))
        {
            var columns = Named(action);
            if (columns is null || (columns.Count == 0 && action is UpdateMergeAction))
                continue;
            if (Through(merge.Target, null, columns, names, binder, stored, known) is not { } found || found.Select(c => c.Column).Distinct(ReferenceEqualityComparer.Instance).Count() != found.Count)
                return null;
            named.AddRange(columns);
        }

        if (named.Count == 0)
            return [];

        // Two actions may store one column by one name, and not by two names a view gives it.
        return Through(merge.Target, null, named, names, binder, stored, known) is { } all && all.GroupBy(c => c.Column, ReferenceEqualityComparer.Instance).All(g => g.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() == 1)
            ? all
            : null;

        IList<ColumnReferenceExpression>? Named(MergeAction action) => action switch
        {
            UpdateMergeAction update when !stored => Changed(update.SetClauses),
            UpdateMergeAction update => [.. ConversionRefusals.Setting(update.SetClauses).Select(c => c.Column)],
            InsertMergeAction insert => insert.Columns,
            _ => null,
        };
    }

    /// <summary>
    /// The columns a <c>SET</c> changes: those it stores a value in, and those a method changes in place, <c>c.WRITE(…)</c> or <c>x.modify(…)</c>, which the server follows to
    /// their table as it does the others (observed: <c>UnreadAssignmentObservationTests</c>).
    /// </summary>
    private static List<ColumnReferenceExpression> Changed(IEnumerable<SetClause> clauses)
    {
        var all = clauses.ToList();
        return
        [
            .. ConversionRefusals.Setting(all).Select(c => c.Column),
            .. all.OfType<FunctionCallSetClause>().Select(Binder.MutatedColumn).OfType<string>()
                .Select(Reference),
        ];
    }

    private static ColumnReferenceExpression Reference(string name) => new() { MultiPartIdentifier = new MultiPartIdentifier { Identifiers = { new Identifier { Value = name } } } };

    /// <summary>
    /// Whether a source has a plain column of a table, and is written through as far as its first table. That is enough where no column is named: an <c>UPDATE</c> that
    /// sets variables alone, and a <c>MERGE</c> that only deletes, which the server refuses for a join (4405) after it has read the <c>OUTPUT</c>.
    /// </summary>
    private bool AnyPlain(TableReference target, NameEnvironment names, Binder binder) =>
        Source(target, names, binder) is { Sources: [var source, ..] } read && TakesWrites(source, binder) && binder.Star(new SelectStarExpression(), read) is ExpandedStar { Columns: var all } && all.Any(c => Follow(c.Column, binder) is { TakesNoWrite: false });

    /// <summary>
    /// Whether a source reads one table and no other, so that its rows can be deleted: a column that is an expression's is no obstacle, and a join is one. A
    /// query that selects no plain column may be of an aggregate, so it counts as one that can't.
    /// </summary>
    private bool OneTable(BoundSource source, Binder binder) => source switch
    {
        { Target: TableTarget, Syntax: not NamedTableReference { TemporalClause: not null } } or { Target: RelationTarget { Relation: TableVariable } } => true,
        { Target: RelationTarget { Relation: DerivedTable derived } } => OneTable(derived.Query, binder),
        { Target: RelationTarget { Relation: CommonTable { IsRecursive: false } common } } => types.QueryOf(common) is { } query && OneTable(query, binder),
        { Target: RelationTarget { Relation: ViewRelation { View: var view } } } => ColumnsOf(view) is not null && oneTable.Contains(view),
        { Target: RelationTarget { Relation: TableFunctionCall { Callee: KnownCallee { Function: InlineFunction function } } } } => ColumnsOf(function) is not null && oneTable.Contains(function),
        _ => false,
    };

    private bool OneTable(BoundQuery query, Binder binder) =>
        Written(query) is { Scope.Sources: [var only] } && Selected(query, binder) is { } columns && columns.Any(c => c is not null) && OneTable(only, binder);

    /// <summary>
    /// Whether the server writes through a source where the write names no column. It asks this of the first source in the <c>FROM</c>, as written and whatever the
    /// join, and so on down: one behind a <c>DISTINCT</c>, a <c>GROUP BY</c>, a <c>UNION</c> or a checked <c>TOP</c> takes no write (4403, 4426, 4427), whatever stands beside it.
    /// A <c>VALUES</c> is no obstacle there (observed: <c>RefusedWriteObservationTests</c>).
    /// </summary>
    private bool TakesWrites(BoundSource source, Binder binder) => source switch
    {
        { Target: TableTarget, Syntax: not NamedTableReference { TemporalClause: not null } } or { Target: RelationTarget { Relation: TableVariable or ValuesTable } } => true,
        { Target: RelationTarget { Relation: DerivedTable derived } } => TakesWrites(derived.Query, binder),
        { Target: RelationTarget { Relation: CommonTable { IsRecursive: false } common } } => types.QueryOf(common) is { } query && TakesWrites(query, binder),
        { Target: RelationTarget { Relation: ViewRelation { View: var view } } } => ColumnsOf(view) is not null && writable.Contains(view),
        { Target: RelationTarget { Relation: TableFunctionCall { Callee: KnownCallee { Function: InlineFunction function } } } } => ColumnsOf(function) is not null && writable.Contains(function),
        _ => false,
    };

    /// <summary>One that selects no plain column and calls a function, in its <c>ORDER BY</c> if not in what it selects, may be of an aggregate, so it counts as one that takes none.</summary>
    private bool TakesWrites(BoundQuery query, Binder binder) =>
        Written(query) is { Scope.Sources: [var first, ..], Query: var written } && Selected(query, binder) is { } columns
        && (columns.Any(c => c is not null) || !Calls.In(written)) && TakesWrites(first, binder);

    private List<StoredColumn>? OfTable(ITable table, IList<ColumnReferenceExpression> columns, string? known)
    {
        if (columns.Count == 0)
            return table.IsGraph || table.Columns.Any(c => c.IsHidden || c.IsColumnSet) ? null : [.. table.Columns.Where(c => !c.IsComputed && !c.IsIdentity).Select(c => new StoredColumn(c.Name, table, c))];
        var written = columns.Select(c => Binder.AssignedColumn(table, c, known, model.Names)).OfType<Column>().ToList();
        return written.Count == columns.Count ? [.. written.Select(c => new StoredColumn(c.Name, table, c))] : null;
    }

    /// <summary>The columns of what a write writes through, or null where it can't be read.</summary>
    private List<(string Name, Plain? Plain)>? Exposed(TableReference target, FromClause? from, NameEnvironment names, Binder binder) =>
        DmlTarget.Source(target, from, model.Names) is { } source && Source(source, names, binder) is { } read && binder.Star(new SelectStarExpression(), read) is ExpandedStar { Columns: var all }
            ? [.. all.Select(c => (c.Name, Follow(c.Column, binder)))]
            : null;

    /// <param name="stored">Whether the columns are asked for the values stored in them: a property's value isn't, so a list that sets one gives none.</param>
    /// <param name="known">For a <c>SET</c>, the name the target is known by; null for a list of columns.</param>
    private List<StoredColumn>? Through(TableReference target, FromClause? from, IList<ColumnReferenceExpression> columns, NameEnvironment names, Binder binder, bool stored, string? known)
    {
        if (Exposed(target, from, names, binder) is not { } plain)
            return null;

        var named = new List<(string Name, Plain? Plain)>();
        if (columns.Count == 0)
        {
            // An identity column is left out, and a computed one isn't (observed: 8101 and 271).
            named.AddRange(plain.Where(c => c.Plain is not { Column.IsIdentity: true }));
        }
        else
        {
            if (!columns.All(Binder.IsNamed))
                return null;
            foreach (var column in columns)
            {
                var property = known is null ? null : SetColumns.OfProperty(column, known, [.. plain.Select(p => p.Name)], model.Names);
                if (stored && property is not null)
                    return null;
                var name = property?.Value ?? Binder.WrittenColumn(column);
                if (plain.Where(c => model.Names.Compare(c.Name, name) != NameMatch.Different).ToList() is not [var only] || model.Names.Compare(only.Name, name) != NameMatch.Same)
                    return null;
                named.Add(only);
            }
        }

        // One table read twice is two sources, so that a write of both is refused as one of two tables is.
        var found = new List<StoredColumn>();
        Plain? first = null;
        foreach (var (name, column) in named)
        {
            first ??= column;
            if (column is null or { TakesNoWrite: true } || first is null || !column.Path.SequenceEqual(first.Path, ReferenceEqualityComparer.Instance))
                return null;
            found.Add(new StoredColumn(name, column.Table, column.Column) { Views = [.. Views(column)] });
        }

        return found;
    }

    /// <summary>The views on the way to a column: the writes each has an <c>INSTEAD OF</c> trigger for, and which of its columns this one is.</summary>
    private List<(DmlEvents Instead, int Ordinal)> Views(Plain column)
    {
        var views = new List<(DmlEvents Instead, int Ordinal)>();
        foreach (var (source, ordinal) in column.Path.Zip(column.Ordinals))
        {
            if (source.Target is RelationTarget { Relation: ViewRelation { View: var view } })
                views.Add((model.TriggersOn(view.Name).Where(t => t.InsteadOf).Aggregate(DmlEvents.None, (events, t) => events | t.Events), ordinal));
        }

        return views;
    }

    /// <summary>
    /// The two names by which a <c>MERGE</c> through another source stores values in one column, in one action or in two, for which the server refuses the module (264); null where it does no such thing,
    /// a trigger runs in place of one of its actions and its view tells the two apart, or where its columns go isn't known (observed: <c>RefusedWriteObservationTests</c>).
    /// </summary>
    /// <param name="merge">The write.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public (StoredColumn First, StoredColumn Second)? MergedTwice(MergeSpecification merge, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(merge);
        ArgumentNullException.ThrowIfNull(binder);
        if (binder.WrittenTable(merge.Target, null, names) is not null)
            return null;
        var known = DmlTarget.KnownAs(merge, model.Names);
        var stored = new List<StoredColumn>();
        foreach (var action in merge.ActionClauses.Select(c => c.Action))
        {
            var columns = action switch
            {
                UpdateMergeAction update => [.. ConversionRefusals.Setting(update.SetClauses).Select(c => c.Column)],
                InsertMergeAction insert => insert.Columns,
                _ => null,
            };
            if (columns is null || (columns.Count == 0 && action is UpdateMergeAction))
                continue;
            if (Through(merge.Target, null, columns, names, binder, stored: true, known) is not { } found)
                return null;
            stored.AddRange(found);
        }

        // The actions together may write two tables, or one read twice, which is refused for that (4405).
        if (stored.Count == 0 || Through(merge.Target, null, [.. stored.Select(s => Reference(s.Name))], names, binder, stored: true, known: null) is null)
            return null;

        var events = MergeEvents.Of(merge);
        foreach (var (column, i) in stored.Select((c, i) => (c, i)))
        {
            if (stored.Take(i).FirstOrDefault(s => s.Name != column.Name && column.Repeats(s, events)) is { } earlier)
                return (earlier, column);
        }

        return null;
    }

    /// <summary>The project's table a write names by a synonym, or null where it names anything else.</summary>
    /// <param name="target">What it writes.</param>
    /// <param name="from">Its <c>FROM</c>, whose alias the target may be.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public ITable? ThroughSynonym(TableReference target, FromClause? from, NameEnvironment names, Binder binder) =>
        DmlTarget.Source(target, from, model.Names) is { } source && Source(source, names, binder) is { Sources: [{ ThroughSynonym: true, Target: TableTarget { Table: var table } }] } ? table : null;

    /// <summary>The scope a source is read in alone.</summary>
    private static QueryScope? Source(TableReference source, NameEnvironment names, Binder binder) =>
        binder.Bind(new QuerySpecification { FromClause = new FromClause { TableReferences = { source } } }, null, names) is BoundSpecification { Scope: var scope } ? scope : null;

    /// <summary>The table's column a column is, unchanged, or null where it is an expression's, or of what isn't followed.</summary>
    private Plain? Follow(Resolution column, Binder binder) => column switch
    {
        TableColumn { Source: { Syntax: not NamedTableReference { TemporalClause: not null } } source, Table: var table, Column: var read }
            when ReferenceEquals(model.FindTable(table.Name), table) && model.FindTableRedefinition(table.Name) is null => new Plain(table, read, [source], []),
        RelationColumn { Source: var source, Relation: var relation, Ordinal: >= 0 and var ordinal } => relation switch
        {
            TableVariable { Declaration: var declared } => declared.Columns.ElementAtOrDefault(ordinal) is { } read ? new Plain(declared, read, [source], []) : null,
            DerivedTable derived => Under(source, Selected(derived.Query, binder), ordinal),
            CommonTable { IsRecursive: false } common => Under(source, types.QueryOf(common) is { } query ? Selected(query, binder) : null, ordinal),
            ViewRelation { View: var view } => Under(source, ColumnsOf(view), ordinal),
            TableFunctionCall { Callee: KnownCallee { Function: InlineFunction function } } => Under(source, ColumnsOf(function), ordinal),
            _ => null,
        },
        _ => null,
    };

    private static Plain? Under(BoundSource source, IReadOnlyList<Plain?>? columns, int ordinal) =>
        columns?.ElementAtOrDefault(ordinal) is { } column ? column with { Path = [source, .. column.Path], Ordinals = [ordinal, .. column.Ordinals] } : null;

    /// <summary>The columns a query selects, null for one that isn't a table's own; null altogether where the server writes through no such query, or a star in it can't be expanded.</summary>
    private List<Plain?>? Selected(BoundQuery query, Binder binder)
    {
        if (Written(query) is not { Scope: var scope, Query: var written })
            return null;

        var columns = new List<Plain?>();
        foreach (var element in written.SelectElements)
        {
            switch (element)
            {
                case SelectScalarExpression scalar:
                    columns.Add(Unwrapped(scalar.Expression) is ColumnReferenceExpression { Collation: null } column ? Follow(binder.Resolve(column, scope), binder) : null);
                    break;
                case SelectStarExpression star when binder.Star(star, scope) is ExpandedStar { Columns: var starred }:
                    columns.AddRange(starred.Select(c => Follow(c.Column, binder)));
                    break;
                default:
                    return null;
            }
        }

        return columns;
    }

    /// <summary>The query itself, where the server may write through one of its form.</summary>
    private static BoundSpecification? Written(BoundQuery query)
    {
        while (query is BoundParenthesis { Inner: var inner })
            query = inner;
        return query is BoundSpecification { Query: { GroupByClause: null, HavingClause: null, ForClause: null, UniqueRowFilter: not UniqueRowFilter.Distinct } } written
            && !written.Scope.Sources.Any(s => s.Target is RelationTarget { Relation: PivotTable or UnpivotTable })
            ? written
            : null;
    }

    private static ScalarExpression Unwrapped(ScalarExpression expression)
    {
        while (expression is ParenthesisExpression { Collation: null, Expression: var inner })
            expression = inner;
        return expression;
    }

    /// <summary>The columns of a view or an inline function.</summary>
    private IReadOnlyList<Plain?>? ColumnsOf(SchemaObject module)
    {
        if (columnsOf.TryGetValue(module, out var known))
            return known;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        var query = summaries.Created.InCycle(module) ? null : module switch
        {
            View { Redefinition: null, Query: { } select } => Bound(select, NameEnvironment.Empty),
            InlineFunction { Redefinition: null } inline => Bound(inline.Query, NameEnvironment.Empty.WithDeclarations(binder.Declarations(inline.Parameters))),
            _ => null,
        };
        if (query is not null && OneTable(query, binder))
            oneTable.Add(module);
        var columns = query is null ? null : Selected(query, binder);
        if (columns is not null && module is View { Options.IsChecked: true } && MayHoldTop(module, new(ReferenceEqualityComparer.Instance)))
            columns = [.. columns.Select(c => c is null ? null : c with { TakesNoWrite = true })];
        else if (query is not null && TakesWrites(query, binder))
            writable.Add(module);
        return columnsOf[module] = columns;

        BoundQuery? Bound(SelectStatement select, NameEnvironment names) =>
            select.QueryExpression is { } query ? binder.Bind(query, null, types.Bind(select.WithCtesAndXmlNamespaces, names, binder).Names) : null;
    }

    /// <summary>
    /// Whether a <c>TOP</c> or an <c>OFFSET</c> stands in a view or function, in a subquery of it or in one it names. The server writes through no view
    /// <c>WITH CHECK OPTION</c> where one does (4427; observed: <c>RefusedWriteObservationTests</c>). One that names what isn't followed, such as a synonym, may.
    /// </summary>
    private bool MayHoldTop(SchemaObject module, HashSet<SchemaObject> seen)
    {
        TSqlFragment? definition = module switch
        {
            View view => view.Query,
            InlineFunction inline => inline.Query,
            TableFunction { Body: SqlBody { Statements: var table } } => table,
            ScalarFunction { Body: SqlBody { Statements: var scalar } } => scalar,
            _ => null,
        };
        if (definition is null || !seen.Add(module))
            return false;
        var binder = summaries.Bindings.For(module.Span, SchemaSearch.Within(module));
        return Tops.In(definition) || !binder.NamesOnlyTheProject(module, _ => true) || binder.ModulesNamed(module).Any(m => MayHoldTop(m, seen));
    }

    /// <summary>Finds a function's call, which may be an aggregate's.</summary>
    private sealed class Calls : TSqlFragmentVisitor
    {
        private bool found;

        public static bool In(QuerySpecification query)
        {
            var finder = new Calls();
            foreach (var element in query.SelectElements)
                element.Accept(finder);
            query.OrderByClause?.Accept(finder);
            return finder.found;
        }

        public override void Visit(FunctionCall node) => found = true;
    }

    /// <summary>Finds a <c>TOP</c> or an <c>OFFSET</c>.</summary>
    private sealed class Tops : TSqlFragmentVisitor
    {
        private bool found;

        public static bool In(TSqlFragment text)
        {
            var finder = new Tops();
            text.Accept(finder);
            return finder.found;
        }

        public override void Visit(TopRowFilter node) => found = true;

        public override void Visit(OffsetClause node) => found = true;
    }

    /// <summary>
    /// A table's column, and the sources on the way down to it, outermost first, with which of the columns of each but the last it is. One takes no write where a view <c>WITH CHECK OPTION</c> over a <c>TOP</c> is on the
    /// way, though the rows can still be deleted.
    /// </summary>
    private sealed record Plain(ITable Table, Column Column, EquatableArray<BoundSource> Path, EquatableArray<int> Ordinals, bool TakesNoWrite = false);
}
