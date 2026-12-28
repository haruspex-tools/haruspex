using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// The one table a write through a CTE or a derived table changes, the queue-claim idiom (WITH next AS (SELECT TOP (1) …)
// UPDATE next … OUTPUT inserted.…), also when the source joins. The Inference README ("OUTPUT") gives the model; the
// observations it rests on are in DmlObservationTests' OutputThrough and OutputThroughJoin parts.
public sealed partial class Binder
{
    /// <summary>
    /// The table a write through a CTE or a derived table changes, read from the source as written, or why it isn't known. The
    /// server names <c>inserted</c> and <c>deleted</c>'s columns as the source does, lists only those for a star, and types each
    /// of the table written as the table declares it (observed:
    /// Output_through_a_cte_or_derived_table_is_the_columns_it_names_typed_as_the_table_declares_them). Each level on the way
    /// down is one query whose every column is a column of one of its sources, unchanged: no aggregate, <c>DISTINCT</c> or set
    /// operation, which the server refuses
    /// (Writes_through_a_cte_of_a_join_an_aggregate_distinct_or_a_set_operation_are_refused_or_reach_another_table), and no
    /// computed column, which the server allows as its expression over the row but which is not modelled. A level may read
    /// several sources, joined, applied or listed: the write then changes the one its columns name, and the others' columns
    /// are given with no table column (<see cref="WrittenColumn.Column"/> null), since the server refuses them in
    /// <c>inserted</c> and gives them in <c>deleted</c> as the join found them
    /// (A_write_through_a_join_changes_the_one_source_its_columns_name_and_inserted_refuses_the_others).
    /// </summary>
    /// <param name="spec">The write, whose target is a CTE of <paramref name="with"/> or the alias of a source in <paramref name="from"/>.</param>
    /// <param name="from">Its FROM.</param>
    /// <param name="with">Its WITH.</param>
    public WrittenThrough WriteThrough(DataModificationSpecification spec, FromClause? from, WithCtesAndXmlNamespaces? with)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (CommonTables.Repeated(with, bindings.Model.Names) is var (_, repeated))
            return WrittenThrough.Not(repeated);
        var ctes = with?.CommonTableExpressions.ToList() ?? [];
        var level = Reference(spec.Target, aliases: true, ctes.Count);
        if (level.Why is { } why)
            return WrittenThrough.Not(why);

        // One source all the way down is the table written. Through a join, the columns the write names say which source it
        // changes, and the server refuses a write that names two.
        var (table, reason) = level.Joins ? Chosen(spec, level.Columns) : (level.Columns[0].From, null);
        if (table is null)
            return WrittenThrough.Not(reason ?? "its columns are not of one source");

        return new WrittenThrough(
            table.Table,
            [.. level.Columns.Select(c => new WrittenColumn(c.Name, c.From == table ? c.Column : null))],
            [.. level.Columns.First(c => c.From == table).Queries],
            null);

        // A source on the way down: a CTE (each sees only the CTEs before it), a derived table, or the table at the bottom.
        Level Reference(TableReference reference, bool aliases, int visible)
        {
            switch (reference)
            {
                case NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null } name } named:
                    var one = name.BaseIdentifier.Value;

                    // UPDATE p … FROM (SELECT …) AS p, or UPDATE c … FROM c JOIN …: the target is the source of that alias. On an
                    // APPLY's right side it is read again for each row of the left, so its TOP limits each, not the write.
                    // A name the collation only may take for an alias or a CTE is not followed: it may be either.
                    var aliasing = aliases && from is not null
                        ? [.. DmlTarget.Sources(from.TableReferences).Where(s => !ReferenceEquals(s, named) && May(DmlTarget.Alias(s), one))]
                        : new List<TableReferenceWithAlias>();
                    if (aliasing.Any(s => !Surely(DmlTarget.Alias(s), one)) || ctes.Take(visible).Any(c => May(c.ExpressionName.Value, one) && !Surely(c.ExpressionName.Value, one)))
                        return Level.Not($"{one} may name an alias or a CTE or the object of that name, depending on how {Model.Names.Describe} compares names, which haruspex doesn't model");
                    if (from is not null && aliasing is [var aliased])
                    {
                        var level = Reference(aliased, aliases: false, visible);
                        return Joined(from.TableReferences, applied: false).Any(s => s.Applied && ReferenceEquals(s.Source, aliased))
                            ? level with { Columns = [.. level.Columns.Select(c => c with { Queries = [] })] }
                            : level;
                    }

                    var index = ctes.FindIndex(0, visible, c => Surely(c.ExpressionName.Value, one));
                    return index >= 0 ? Query(ctes[index].QueryExpression, ctes[index].Columns, index, $"the CTE {one}") : Bottom(named);
                case NamedTableReference named:
                    return Bottom(named);
                case QueryDerivedTable derived:
                    return Query(derived.QueryExpression, derived.Columns, visible, $"the derived table {derived.Alias?.Value}");
                case InlineDerivedTable:
                    return Level.Not("its source is a VALUES list, which is no table");
                case VariableTableReference variable:
                    return Level.Not($"its source reads the table variable {variable.Variable.Name}, which is not followed");
                default:
                    return Level.Not($"its source reads {FragmentText.OneLine(reference)}, which is not one table");
            }
        }

        // The table at the bottom: one table of the project, defined once, whose star lists every column it declares. Each
        // reading of it is a source of its own, so a table joined to itself is two.
        Level Bottom(NamedTableReference named)
        {
            var text = FragmentText.OneLine(named.SchemaObject);

            // The server refuses every write through a source read FOR SYSTEM_TIME, ALL and AS OF alike: an UPDATE with 4406, a
            // DELETE with 4426 (A_write_through_a_source_read_for_system_time_is_refused). One through TABLESAMPLE runs, and its
            // columns are the table's, but it is not followed: refusing it claims less.
            if (named.TemporalClause is not null)
                return Level.Not($"its source reads {text} FOR SYSTEM_TIME, and SQL Server refuses a write through such a source (error 4406 or 4426)");
            if (named.TableSampleClause is not null)
                return Level.Not($"its source reads {text} TABLESAMPLE, which is not followed");
            if (Temporary(named.SchemaObject) is { } temporary)
                return Level.Not($"its source reads the temporary table {temporary}, which is not followed");
            if (ResolveWritten(named.SchemaObject) is not [var name] || Model.FindTableRedefinition(name) is not null || Model.FindTable(name) is not { } table)
                return Level.Not($"its source reads {text}, which is not one table of the project (a view, a synonym, a table defined elsewhere or more than one)");
            if (table.IsGraph || table.Columns.Any(c => c.IsHidden || c.IsColumnSet))
                return Level.Not($"{text} has columns a star leaves out or adds, which are not followed through a CTE");
            var underneath = new Underneath(table, [named]);
            return new Level([.. table.Columns.Select(c => new Reached(c.Name, underneath, c, []))], Joins: false, null);
        }

        // A CTE's or a derived table's query: each column one of a source's, unchanged.
        Level Query(QueryExpression expression, IList<Identifier> renamed, int visible, string what)
        {
            while (expression is QueryParenthesisExpression parenthesis)
                expression = parenthesis.QueryExpression;
            if (expression is not QuerySpecification query)
                return Level.Not($"{what} is a set operation, which the server does not write through");
            if (query.UniqueRowFilter == UniqueRowFilter.Distinct)
                return Level.Not($"{what} has DISTINCT, which the server does not write through");
            if (query.GroupByClause is not null || query.HavingClause is not null)
                return Level.Not($"{what} has GROUP BY or HAVING, which the server does not write through");
            if (query.ForClause is not null)
                return Level.Not($"{what} has a FOR clause, which is not modelled");

            var sources = new List<(TableReference Source, Level Below)>();
            foreach (var (source, applied) in Joined(query.FromClause?.TableReferences ?? [], applied: false))
            {
                var below = Reference(source, aliases: false, visible);
                if (below.Why is not null)
                    return below;

                // An APPLY's right side is read again for each row of its left, so its TOP limits the rows for each, not the
                // write (observed: A_row_joined_to_many_is_output_once_and_top_1_limits_only_on_the_written_tables_way).
                sources.Add((source, below with
                {
                    Columns = [.. below.Columns.Select(c => c with { From = c.From with { Path = [source, .. c.From.Path] }, Queries = applied ? [] : c.Queries })],
                }));
            }

            if (sources.Count == 0)
                return Level.Not($"{what} reads no source, so it is not one table");

            // With several sources, the server finds an unqualified column's by its name, which is not followed here.
            var columns = new List<Reached>();
            foreach (var element in query.SelectElements)
            {
                switch (element)
                {
                    case SelectStarExpression star:
                        if (Qualified(star.Qualifier?.Identifiers.ToList() ?? []) is not { } starred)
                            return Level.Not($"{what} has {FragmentText.OneLine(star)} without its source over several, which is not followed");
                        columns.AddRange(starred.Columns);
                        break;

                    // A column with COLLATE is not one of the table's unchanged: the server refuses a write to it (observed, 4406),
                    // and reads it in OUTPUT as a computed column, which is not modelled.
                    case SelectScalarExpression { Expression: var value, ColumnName: var alias }
                        when WithoutParentheses(value) is ColumnReferenceExpression { ColumnType: ColumnType.Regular, Collation: null, MultiPartIdentifier.Identifiers: { Count: > 0 } parts }:
                        var last = parts[parts.Count - 1].Value;
                        if (Qualified([.. parts.Take(parts.Count - 1)]) is not { } owner)
                            return Level.Not($"{what} names {last} without its source over several, which is not followed");
                        if (owner.Columns.Where(c => May(c.Name, last)).ToList() is not [var column])
                            return Level.Not($"{what} names {last}, which is not one column of its source");
                        columns.Add(column with { Name = alias?.Value ?? last });
                        break;
                    default:
                        return Level.Not($"{what} has a computed column, {FragmentText.OneLine(element)}, which is not modelled");
                }
            }

            // A column list renames the columns in order; the server refuses a list of another length.
            if (renamed.Count > 0)
            {
                if (renamed.Count != columns.Count)
                    return Level.Not($"{what} names {renamed.Count} columns for {columns.Count}");
                columns = [.. columns.Select((c, i) => c with { Name = renamed[i].Value })];
            }

            if (columns.Select((c, i) => columns.Skip(i + 1).Any(d => May(c.Name, d.Name))).Any(two => two))
                return Level.Not($"{what} gives two columns one name");
            return new Level([.. columns.Select(c => c with { Queries = [query, .. c.Queries] })], sources.Count > 1 || sources.Any(s => s.Below.Joins), null);

            // The one source a qualifier names (none names the only source), or null.
            Level? Qualified(List<Identifier> qualifier) =>
                qualifier.Count == 0 && sources.Count > 1 ? null
                : sources.Where(s => QualifiesTheSource(qualifier, s.Source)).ToList() is [var one] ? one.Below : null;
        }
    }

    /// <summary>
    /// The source a write through a join changes: the one every column it names is of, its SET's, its INSERT's column list or a
    /// MERGE's UPDATE and INSERT; or why there is none. The server refuses a write that names two, an INSERT
    /// without a column list and a DELETE (4405), and a MERGE's DELETE removes the row of the join's first table whatever the
    /// columns name (observed: A_delete_through_a_join_is_refused_and_a_merge_delete_through_one_removes_the_first_tables_row).
    /// </summary>
    private (Underneath? Written, string? Why) Chosen(DataModificationSpecification spec, EquatableArray<Reached> columns)
    {
        var named = new List<Identifier>();
        switch (spec)
        {
            case DeleteSpecification:
                return (null, "the server refuses a DELETE through a join (4405)");
            case UpdateSpecification update:
                if (Names(update.SetClauses, named) is { } set)
                    return (null, set);
                break;
            case InsertSpecification insert:
                if (insert.Columns.Count == 0)
                    return (null, "the server refuses an INSERT without a column list through a join (4405)");
                // A pseudo column, such as $from_id or $rowguid, has no name to follow.
                if (!insert.Columns.All(IsNamed))
                    return (null, "its column list names a pseudo column, which is not followed through a join");
                named.AddRange(insert.Columns.Select(c => c.MultiPartIdentifier.Identifiers[^1]));
                break;
            case MergeSpecification merge:
                foreach (var action in merge.ActionClauses.Select(c => c.Action))
                {
                    switch (action)
                    {
                        case DeleteMergeAction:
                            return (null, "a MERGE's DELETE through a join removes the row of the join's first table, whatever its columns name, which is not modelled");
                        case UpdateMergeAction { SetClauses: var clauses }:
                            if (Names(clauses, named) is { } merged)
                                return (null, merged);
                            break;
                        case InsertMergeAction { Columns: { Count: > 0 } inserted }:
                            if (!inserted.All(IsNamed))
                                return (null, "its column list names a pseudo column, which is not followed through a join");
                            named.AddRange(inserted.Select(c => c.MultiPartIdentifier.Identifiers[^1]));
                            break;
                        default:
                            return (null, "the server refuses an INSERT without a column list through a join (4405)");
                    }
                }

                break;
            default:
                return (null, "it is not followed");
        }

        var sources = new List<Underneath>();
        foreach (var name in named)
        {
            if (columns.Where(c => May(c.Name, name.Value)).ToList() is not [var column])
                return (null, $"it names {name.Value}, which is not one column of its source");
            if (!sources.Contains(column.From))
                sources.Add(column.From);
        }

        return sources switch
        {
            [var one] => (one, null),
            [] => (null, "it names no column of its source"),
            _ => (null, "it names columns of two sources of its join, which the server refuses (4405)"),
        };

        // A SET's columns; a variable alone names none. A method's call on a column is not followed.
        string? Names(IList<SetClause> clauses, List<Identifier> named)
        {
            foreach (var clause in clauses)
            {
                switch (clause)
                {
                    case AssignmentSetClause { Column: null }:
                        break;
                    case AssignmentSetClause { Column: { MultiPartIdentifier.Identifiers: var parts } column }:
                        named.Add(SetColumns.OfProperty(column, DmlTarget.KnownAs(spec, Model.Names), [.. columns.Select(c => c.Name)], Model.Names) ?? parts[^1]);
                        break;
                    default:
                        return $"its SET has {FragmentText.OneLine(clause)}, which is not followed through a join";
                }
            }

            return null;
        }
    }

    // The sources a FROM reads, each side of a join or APPLY and each source of a list, and whether each is on an APPLY's
    // right side.
    private static IEnumerable<(TableReference Source, bool Applied)> Joined(IEnumerable<TableReference> references, bool applied) => references.SelectMany(r => r switch
    {
        UnqualifiedJoin { UnqualifiedJoinType: UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply } apply =>
            Joined([apply.FirstTableReference], applied).Concat(Joined([apply.SecondTableReference], applied: true)),
        JoinTableReference join => Joined([join.FirstTableReference, join.SecondTableReference], applied),
        JoinParenthesisTableReference parenthesis => Joined([parenthesis.Join], applied),
        _ => [(r, applied)],
    });

    private static ScalarExpression WithoutParentheses(ScalarExpression expression)
    {
        while (expression is ParenthesisExpression { Collation: null } parenthesis)
            expression = parenthesis.Expression;
        return expression;
    }

    /// <summary>
    /// Whether a column's or a star's qualifier may name a source: none, its alias, or, for a table without one, its name or its
    /// schema and name. The caller follows a qualifier only to one source it may name.
    /// </summary>
    private bool QualifiesTheSource(IReadOnlyList<Identifier> qualifier, TableReference source) => (qualifier, source) switch
    {
        ([], _) => true,
        ([var one], TableReferenceWithAlias { Alias: { } alias }) => May(one.Value, alias.Value),
        (_, TableReferenceWithAlias { Alias: not null }) => false,
        ([var one], NamedTableReference { SchemaObject.BaseIdentifier.Value: var name }) => May(one.Value, name),
        ([var schema, var one], NamedTableReference { SchemaObject: { DatabaseIdentifier: null, SchemaIdentifier.Value: var owner, BaseIdentifier.Value: var name } }) =>
            May(schema.Value, owner) && May(one.Value, name),
        _ => false,
    };

    // Whether the collation may take one name for the other, or surely does. A write is followed through a name only where it
    // surely means one thing; where it may mean several, the write is not followed.
    private bool May(string? a, string b) => a is not null && Model.Names.Compare(a, b) != NameMatch.Different;

    private bool Surely(string? a, string b) => a is not null && Model.Names.Compare(a, b) == NameMatch.Same;

    // One reading of a table at the bottom of a source: the table, and the references on the way down to it, outermost first.
    // A table read twice, or a CTE read under two aliases, is two readings.
    private sealed record Underneath(Table Table, EquatableArray<TableReference> Path);

    // A column of a source on the way down: its name there, the reading of the table it is a column of, that column, and the
    // queries between, outermost first, whose TOP and OFFSET … FETCH limit the rows the write reaches.
    private sealed record Reached(string Name, Underneath From, Column Column, EquatableArray<QuerySpecification> Queries);

    // A source's columns, whether a join is anywhere in it, or why it is not followed.
    private sealed record Level(EquatableArray<Reached> Columns, bool Joins, string? Why)
    {
        public static Level Not(string why) => new([], Joins: false, why);
    }
}
