using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The columns a write stores its values in, of the table it names or, through a view, an inline function, a CTE or a derived table, of the one
/// underneath. The server checks a value against the table's column as it creates the module where every column the write names there is a plain column of one
/// table; where one names an expression's column, or goes through a <c>DISTINCT</c>, a <c>GROUP BY</c> or a table's history, it creates
/// one through a view, an inline function or a CTE, which fails when it runs (4406, 4403), and refuses one through a derived table for that (4421, 4418), as it does
/// one that names columns of two tables (4405, 4420). It checks a write through a synonym too, but a module that names one is not
/// warned of (docs/decisions/0225). All observed: <c>RefusedWriteObservationTests</c>.
/// </summary>
/// <param name="summaries">The run's summaries, whose bindings are shared.</param>
/// <param name="types">The types of expressions, which hold the statement's CTEs.</param>
internal sealed class WrittenColumns(Summaries summaries, OperandTypes types)
{
    private readonly DatabaseModel model = summaries.Model;
    private readonly Dictionary<SchemaObject, IReadOnlyList<Plain?>?> columnsOf = new(ReferenceEqualityComparer.Instance);

    /// <summary>The columns a write names, or those it writes where it names none; null where one isn't there, or which they are isn't known.</summary>
    /// <param name="target">What it writes.</param>
    /// <param name="from">Its <c>FROM</c>, whose alias the target may be.</param>
    /// <param name="columns">The columns it names, or none.</param>
    /// <param name="names">The names in force, its CTEs included.</param>
    /// <param name="binder">The binder of the module.</param>
    public IReadOnlyList<StoredColumn>? Of(TableReference target, FromClause? from, IList<ColumnReferenceExpression> columns, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return binder.WrittenTable(target, from, names) is { } table ? OfTable(table, columns) : Through(target, from, columns, names, binder);
    }

    /// <summary>The columns an <c>OUTPUT INTO</c> names, as <see cref="Of"/> gives a write's, but only of a table: through a view it is refused for that (330).</summary>
    /// <param name="into">The clause.</param>
    /// <param name="names">The names in force.</param>
    /// <param name="binder">The binder of the module.</param>
    public static IReadOnlyList<StoredColumn>? OfOutput(OutputIntoClause into, NameEnvironment names, Binder binder)
    {
        ArgumentNullException.ThrowIfNull(into);
        ArgumentNullException.ThrowIfNull(binder);
        return binder.WrittenTable(into.IntoTable, null, names) is { } table ? OfTable(table, into.IntoTableColumns) : null;
    }

    private static List<StoredColumn>? OfTable(ITable table, IList<ColumnReferenceExpression> columns)
    {
        if (columns.Count == 0)
            return table.IsGraph || table.Columns.Any(c => c.IsHidden || c.IsColumnSet) ? null : [.. table.Columns.Where(c => !c.IsComputed && !c.IsIdentity).Select(c => new StoredColumn(c.Name, table, c))];
        var written = columns.Select(c => Binder.AssignedColumn(table, c)).OfType<Column>().ToList();
        return written.Count == columns.Count ? [.. written.Select(c => new StoredColumn(c.Name, table, c))] : null;
    }

    private List<StoredColumn>? Through(TableReference target, FromClause? from, IList<ColumnReferenceExpression> columns, NameEnvironment names, Binder binder)
    {
        if (DmlTarget.Source(target, from, model.Names) is not { } source || Source(source, names, binder) is not { } read || binder.Star(new SelectStarExpression(), read) is not ExpandedStar { Columns: var all })
            return null;

        var plain = all.Select(c => (c.Name, Plain: Follow(c.Column, binder))).ToList();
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
            foreach (var name in columns.Select(Binder.WrittenColumn))
            {
                if (plain.Where(c => model.Names.Compare(c.Name, name) != NameMatch.Different).ToList() is not [var only] || model.Names.Compare(only.Name, name) != NameMatch.Same)
                    return null;
                named.Add(only);
            }
        }

        // One table read twice is two sources, so that a write of both is refused as one of two tables is.
        var stored = new List<StoredColumn>();
        Plain? first = null;
        foreach (var (name, column) in named)
        {
            first ??= column;
            if (column is null || first is null || !column.Path.SequenceEqual(first.Path, ReferenceEqualityComparer.Instance))
                return null;
            stored.Add(new StoredColumn(name, column.Table, column.Column));
        }

        return stored;
    }

    /// <summary>The scope a source is read in alone.</summary>
    private static QueryScope? Source(TableReference source, NameEnvironment names, Binder binder) =>
        binder.Bind(new QuerySpecification { FromClause = new FromClause { TableReferences = { source } } }, null, names) is BoundSpecification { Scope: var scope } ? scope : null;

    /// <summary>The table's column a column is, unchanged, or null where it is an expression's, or of what isn't followed.</summary>
    private Plain? Follow(Resolution column, Binder binder) => column switch
    {
        TableColumn { Source: { Syntax: not NamedTableReference { TemporalClause: not null } } source, Table: var table, Column: var read }
            when ReferenceEquals(model.FindTable(table.Name), table) && model.FindTableRedefinition(table.Name) is null => new Plain(table, read, [source]),
        RelationColumn { Source: var source, Relation: var relation, Ordinal: >= 0 and var ordinal } => relation switch
        {
            TableVariable { Declaration: var declared } => declared.Columns.ElementAtOrDefault(ordinal) is { } read ? new Plain(declared, read, [source]) : null,
            DerivedTable derived => Under(source, Selected(derived.Query, binder), ordinal),
            CommonTable { IsRecursive: false } common => Under(source, types.QueryOf(common) is { } query ? Selected(query, binder) : null, ordinal),
            ViewRelation { View: var view } => Under(source, ColumnsOf(view), ordinal),
            TableFunctionCall { Callee: KnownCallee { Function: InlineFunction function } } => Under(source, ColumnsOf(function), ordinal),
            _ => null,
        },
        _ => null,
    };

    private static Plain? Under(BoundSource source, IReadOnlyList<Plain?>? columns, int ordinal) =>
        columns?.ElementAtOrDefault(ordinal) is { } column ? column with { Path = [source, .. column.Path] } : null;

    /// <summary>The columns a query selects, null for one that isn't a table's own; null altogether where the server writes through no such query, or a star in it can't be expanded.</summary>
    private List<Plain?>? Selected(BoundQuery query, Binder binder)
    {
        while (query is BoundParenthesis { Inner: var inner })
            query = inner;
        if (query is not BoundSpecification { Scope: var scope, Query: { GroupByClause: null, HavingClause: null, ForClause: null, UniqueRowFilter: not UniqueRowFilter.Distinct } written }
            || scope.Sources.Any(s => s.Target is RelationTarget { Relation: PivotTable or UnpivotTable }))
        {
            return null;
        }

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
        return columnsOf[module] = query is null ? null : Selected(query, binder);

        BoundQuery? Bound(SelectStatement select, NameEnvironment names) =>
            select.QueryExpression is { } query ? binder.Bind(query, null, types.Bind(select.WithCtesAndXmlNamespaces, names, binder).Names) : null;
    }

    /// <summary>A table's column, and the sources on the way down to it, outermost first.</summary>
    private sealed record Plain(ITable Table, Column Column, EquatableArray<BoundSource> Path);
}
