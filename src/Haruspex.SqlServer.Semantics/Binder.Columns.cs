using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

// What a column reference means: the one resolver, and a write's column list.
public sealed partial class Binder
{
    /// <summary>
    /// What a column reference means in <paramref name="scope"/>: the one rule, SQL Server's, by which every column in a body is
    /// resolved. A qualified column is the column of the source its qualifier names in the innermost scope that has one: by its
    /// alias, or by its table's name when it has none (<c>t.id</c>), or by its full name when it has none (<c>dbo.t.id</c>,
    /// <see cref="ExposedName"/>). An unqualified one is the column of the one source of the innermost scope that has a column
    /// of its name, ambiguous when more than one there has it, and of a source whose columns are not known when none is known to.
    /// </summary>
    /// <param name="column">The reference.</param>
    /// <param name="scope">The scope of the query it is read in.</param>
    public Resolution Resolve(ColumnReferenceExpression column, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(scope);
        var at = At(column);
        if (GraphPseudoColumns.Of(column.ColumnType) is { } pseudo)
            return Graph(column, pseudo, scope, at);
        if (column.ColumnType != ColumnType.Regular || column.MultiPartIdentifier is null)
            return new UnmodelledReference(Problem(BindingProblemKind.UnsupportedReference, $"The column reference {FragmentText.OneLine(column)} is not modelled yet.", at));

        // SQL Server binds db.schema.table.column in the database the query runs in (observed:
        // A_four_part_column_reference_binds_in_this_database), so leaving it unknown claims less, never more. No corpus
        // haruspex is measured on writes one (docs/corpus-harvest.md).
        var parts = column.MultiPartIdentifier.Identifiers;
        if (parts.Count > 3)
            return new UnmodelledReference(Problem(BindingProblemKind.UnsupportedReference, $"The column reference {FragmentText.OneLine(column)} names its database, which is not modelled yet.", at));

        var name = parts[^1].Value;
        var qualifier = parts.Take(parts.Count - 1).ToList();

        // Innermost scope first: a correlated subquery sees its own sources before the outer query's. A source the collation may or
        // may not take for the qualifier, or whose column it may or may not take for the name, is the one read only where nothing
        // further out may be: otherwise SQL Server reads either (NameComparison; observed:
        // A_name_the_database_decides_is_compared_by_its_collations_rules).
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (qualifier.Count > 0)
            {
                var named = SourcesNamedBy(qualifier, s.Sources);
                var surely = named.Where(n => n.Match == NameMatch.Same).ToList();
                if (surely.Count > 1)
                    return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, Repeated(qualifier), at));
                if (surely.Count == 1)
                    return FromNamed(surely[0].Source, qualifier, name, scope, at);
                if (named.Count == 1 && !Further(s.Parent, x => SourcesNamedBy(qualifier, x.Sources).Any(n => QualifierOutranks(qualifier, named[0], n))))
                    return FromNamed(named[0].Source, qualifier, name, scope, at);
                if (named.Count > 0)
                    return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, Unsettled(string.Join('.', qualifier.Select(i => i.Value)), named.Select(n => n.Source.Alias ?? "a source")), at));
                continue;
            }

            var matches = s.Sources.Select(x => (Source: x, Match: Match(x, name))).Where(m => m.Match != NameMatch.Different).ToList();
            var sure = matches.Where(m => m.Match == NameMatch.Same).ToList();
            if (sure.Count > 1)
                return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, $"The column {name} is ambiguous: more than one table in scope has it.", at)) { Refusal = 209 };
            if (sure.Count == 1)
                return FromSource(sure[0].Source, name, at);
            // A source of this scope whose columns aren't known may have the name as written, and is then the one read (or the
            // reference is ambiguous): an unsettled match is no better than it.
            if (matches.Count == 1 && !s.Sources.Any(IsUnlisted) && !Further(s.Parent, x => x.Sources.Any(y => IsUnlisted(y) || Outranks(matches[0].Source, y, name))))
                return FromSource(matches[0].Source, name, at);
            if (matches.Count > 0)
                return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, Unsettled(name, matches.Select(m => Spelling(m.Source, name))), at));

            // A source that cannot be bound, or whose columns are not known, may be the one that has this column.
            if (s.Sources.FirstOrDefault(IsUnlisted) is { } unknown)
                return FromSource(unknown, name, at);
        }

        // Unqualified, it is refused (207) whatever the collation, since no column of any source may be it. A qualifier that names
        // no source may be a column of a CLR type read by its property (location.Lat), so it is given no error.
        var missing = new MissingColumn(Problem(BindingProblemKind.UnresolvedColumn, qualifier.Count == 2
            ? Unnamed(qualifier, scope)
            : $"No table in scope has the column {FragmentText.OneLine(column)}.", at));
        return qualifier.Count == 0 ? missing with { Refusal = 207 } : missing;
    }

    /// <summary>
    /// A graph table's pseudo-column, by SQL Server's rule (observed: A_graph_pseudo_column_binds_to_the_one_table_in_scope_of_its_kind):
    /// qualified, the pseudo-column of the source its qualifier names, by alias, name or full name, a synonym's target included,
    /// which must be a table of its kind (207 otherwise); unqualified, of the one table of its kind in the innermost scope that
    /// has one, ambiguous with two (209). A table is of its kind when it is a node table for <c>$node_id</c> and an edge table for
    /// the others. A view, a derived table, a CTE and every other relation, and an unqualified one in a scope that reads anything
    /// but tables or reads a <c>FOR PATH</c> table, are not modelled: a view whose <c>*</c> carried the pseudo-column's column has
    /// it (observed). A <c>FOR PATH</c> table's, qualified, binds as any table's; the server reads it only in an aggregate over a
    /// path's steps, which inference checks (<c>Typer.ShortestPath.cs</c>).
    /// </summary>
    private Resolution Graph(ColumnReferenceExpression column, GraphPseudoColumn pseudo, QueryScope scope, SourceLocation at)
    {
        var kind = pseudo == GraphPseudoColumn.NodeId ? GraphKind.Node : GraphKind.Edge;
        var text = FragmentText.OneLine(column);
        var qualifier = column.MultiPartIdentifier?.Identifiers.ToList() ?? [];
        if (qualifier.Count > 2)
            return new UnmodelledReference(Problem(BindingProblemKind.UnsupportedReference, $"The column reference {text} names its database, which is not modelled yet.", at));

        for (var s = scope; s is not null; s = s.Parent)
        {
            if (qualifier.Count > 0)
            {
                var named = SourcesNamedBy(qualifier, s.Sources);
                var surely = named.Where(n => n.Match == NameMatch.Same).ToList();
                if (surely.Count > 1)
                    return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, Repeated(qualifier), at));
                if (surely.Count == 1)
                    return Of(surely[0].Source);
                if (named.Count == 1 && !Further(s.Parent, x => SourcesNamedBy(qualifier, x.Sources).Any(n => QualifierOutranks(qualifier, named[0], n))))
                    return Of(named[0].Source);
                if (named.Count > 0)
                    return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, Unsettled(string.Join('.', qualifier.Select(i => i.Value)), named.Select(n => n.Source.Alias ?? "a source")), at));
                continue;
            }

            if (s.Sources.FirstOrDefault(x => x.Target is not TableTarget || ForPath(x)) is { } other)
                return Unmodelled($"The column reference {text} may be read from {other.Alias ?? "a source"}, whose pseudo-columns are not modelled; qualify it with its table.");
            var matches = s.Sources.Where(x => x.Target is TableTarget { Table.Graph: var g } && g == kind).ToList();
            if (matches.Count > 1)
                return new AmbiguousColumn(Problem(BindingProblemKind.UnresolvedColumn, $"The column {pseudo.Text()} is ambiguous: more than one {Kind()} table in scope has it (Msg 209).", at));
            if (matches.Count == 1)
                return Of(matches[0]);
        }

        return new MissingColumn(Problem(BindingProblemKind.UnresolvedColumn, qualifier.Count > 0
            ? $"No source in scope is named {string.Join('.', qualifier.Select(i => i.Value))}."
            : $"No {Kind()} table in scope has the column {pseudo.Text()} (Msg 207).", at));

        Resolution Of(BoundSource source) => source.Target switch
        {
            TableTarget { Table: { Graph: var g } table } when g == kind => new GraphColumn(source, table, pseudo),
            TableTarget { Table: var table } => new MissingColumn(Problem(BindingProblemKind.UnresolvedColumn, $"{table.Name} is not {(kind == GraphKind.Node ? "a node" : "an edge")} table, so it has no {pseudo.Text()} (Msg 207).", at)),
            UnresolvedTarget { Problem: var problem } => new UnboundSource(source, problem with { At = at }),

            // inserted and deleted in OUTPUT hold the written table's rows, its ids among them (observed:
            // Output_reads_the_ids_of_the_rows_a_write_inserts_and_deletes).
            RelationTarget { Relation: PseudoTable { Written: Table { Graph: var g } table } } when g == kind => new GraphColumn(source, table, pseudo),
            RelationTarget { Relation: PseudoTable { Written: Table table } } => new MissingColumn(Problem(BindingProblemKind.UnresolvedColumn, $"{table.Name} is not {(kind == GraphKind.Node ? "a node" : "an edge")} table, so it has no {pseudo.Text()} (Msg 207).", at)),
            _ => Unmodelled($"{text} reads {source.Alias ?? "a source"}, which is not a table; only a node or edge table's pseudo-columns are modelled."),
        };

        string Kind() => kind == GraphKind.Node ? "node" : "edge";
        UnmodelledReference Unmodelled(string why) => new(Problem(BindingProblemKind.UnsupportedReference, why, at));
        static bool ForPath(BoundSource source) => source.Syntax is NamedTableReference { ForPath: true };
    }

    /// <summary>
    /// Why no source is named by a full name: SQL Server refuses the column (4104). An alias hides a table's own name (observed:
    /// An_alias_hides_a_tables_full_name), which is said only when a source in scope reads a table of that name through one.
    /// </summary>
    private string Unnamed(List<Identifier> qualifier, QueryScope scope)
    {
        var table = qualifier[1].Value;
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (s.Sources.Any(x => x.Syntax is NamedTableReference { Alias: not null, SchemaObject.BaseIdentifier.Value: var own } && Model.Names.Compare(own, table) != NameMatch.Different))
                return $"No source in scope is named {FullName(qualifier)}: the table of that name has an alias, which hides its own name.";
        }

        return $"No source in scope is named {FullName(qualifier)}, as a column of three parts needs.";
    }

    /// <summary>
    /// The sources of one scope a qualifier of one or two parts names: by alias, or by table name when there is none
    /// (<see cref="BoundSource.Alias"/>); or by full name (<see cref="BoundSource.Exposed"/>). A source whose full name can't be
    /// told (it names another database the project doesn't hold, which may be this one, or a name whose schema is the caller's)
    /// is counted when its own name matches, so that a column is never taken from a source further out that SQL Server might
    /// not reach. A table of a database the project holds through a reference is bound, and has no full name: a reference names
    /// another database, whose tables a full name never names (observed:
    /// A_full_name_binds_a_source_named_with_this_databases_name), so a full name passes it by, outward, as SQL Server does.
    /// </summary>
    private List<(BoundSource Source, NameMatch Match)> SourcesNamedBy(List<Identifier> qualifier, IEnumerable<BoundSource> sources) => qualifier switch
    {
        [var alias] => [.. sources.Select(s => (Source: s, Match: s.Alias is null ? NameMatch.Different : Model.Names.Compare(s.Alias, alias.Value))).Where(s => s.Match != NameMatch.Different)],
        [var schema, var table] => [.. sources.Select(s => (Source: s, Match: s.Exposed is { } exposed
            ? exposed.Named(schema.Value, table.Value, Model.Names)
            : s is { Target: UnresolvedTarget, Syntax: NamedTableReference { Alias: null, SchemaObject.BaseIdentifier.Value: var own } }
              ? Model.Names.Compare(own, table.Value)
              : NameMatch.Different)).Where(s => s.Match != NameMatch.Different)],
        _ => throw new ArgumentException($"A qualifier of {qualifier.Count} parts names no source of this database.", nameof(qualifier)),
    };

    /// <summary>
    /// Why a qualifier that names more than one source of a scope means none: SQL Server refuses such a FROM (observed:
    /// Two_sources_of_one_name_without_aliases_are_refused), so the query never runs.
    /// </summary>
    private static string Repeated(List<Identifier> qualifier) => qualifier.Count == 2
        ? $"Two sources in scope are named {FullName(qualifier)}, which SQL Server refuses (Msg 1013)."
        : $"Two sources in scope are named {qualifier[0].Value}, which SQL Server refuses.";

    /// <summary>A qualifier of two parts as T-SQL writes it, with a part bracketed where it must be.</summary>
    private static string FullName(List<Identifier> qualifier) => new ObjectName(qualifier[0].Value, qualifier[1].Value).ToString();

    /// <summary>Whether a source can't be bound or its columns aren't known, so that it may be the one that has any column.</summary>
    private static bool IsUnlisted(BoundSource source) => source.Target is UnresolvedTarget or RelationTarget { Relation.Columns: null };

    /// <summary>
    /// Whether a source further out may have the column a name means where the nearest source's column only may be it: any
    /// column the collation may take for the name, except where both differ from it only in case under the one collation not known,
    /// which takes both or neither (<see cref="NameComparison.DiffersOnlyInCase"/>): there the nearest is read, or the statement is
    /// refused (207).
    /// </summary>
    private bool Outranks(BoundSource nearest, BoundSource further, string name) => Match(further, name) switch
    {
        NameMatch.Different => false,
        NameMatch.Same => true,
        _ => !(ReferenceEquals(NamesOf(nearest), NamesOf(further)) && OnlyInCase(nearest, name) && OnlyInCase(further, name)),
    };

    /// <summary>Whether every column of a source the collation may take for the name differs from it only in case.</summary>
    private bool OnlyInCase(BoundSource source, string name)
    {
        var names = NamesOf(source);
        return ColumnsOf(source)?.Where(c => names.Compare(c, name) == NameMatch.Unsure).All(c => names.DiffersOnlyInCase(c, name)) ?? false;
    }

    /// <summary>
    /// Whether a source further out may be the one a qualifier names where the nearest only may be: as for a column
    /// (<see cref="Outranks"/>), a one-part qualifier that differs only in case from both names neither or the nearest. One further out
    /// that is surely named doesn't, so it may be.
    /// </summary>
    private bool QualifierOutranks(List<Identifier> qualifier, (BoundSource Source, NameMatch Match) nearest, (BoundSource Source, NameMatch Match) further) =>
        !(qualifier is [var one]
          && nearest.Source.Alias is { } near && Model.Names.DiffersOnlyInCase(near, one.Value)
          && further.Source.Alias is { } far && Model.Names.DiffersOnlyInCase(far, one.Value));

    /// <summary>Whether any scope from <paramref name="scope"/> outward passes <paramref name="test"/>.</summary>
    private static bool Further(QueryScope? scope, Func<QueryScope, bool> test)
    {
        for (var s = scope; s is not null; s = s.Parent)
        {
            if (test(s))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How a source's column names are compared: by the server's collation for a temporary table's or a table variable's, which
    /// are tempdb's, and by the database's for every other (observed: A_name_the_database_decides_is_compared_by_its_collations_rules),
    /// which is the other database's for a table of one (observed: Another_databases_columns_are_told_apart_by_its_own_collation).
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="model">The project's model.</param>
    internal static NameComparison NamesOf(BoundSource source, DatabaseModel model) => source.Target switch
    {
        RelationTarget { Relation: TemporaryTable or TableVariable } => NameComparison.Server,
        TableTarget { Table.Name.Database: { } other } => SystemViews.NamesIn(model, other),
        _ => model.Names,
    };

    private NameComparison NamesOf(BoundSource source) => NamesOf(source, Model);

    /// <summary>The names of a source's columns, in order; null when they aren't known.</summary>
    private static EquatableArray<string>? ColumnsOf(BoundSource source) => source.Target switch
    {
        TableTarget { Table: var table } => [.. table.Columns.Select(c => c.Name)],
        RelationTarget { Relation.Columns: { } columns } => columns,
        RelationTarget or UnresolvedTarget => null,
    };

    /// <summary>Whether a source has a column the collation takes for this name, may take for it, or none.</summary>
    private NameMatch Match(BoundSource source, string name)
    {
        var names = NamesOf(source);
        return ColumnsOf(source)?.Select(c => names.Compare(c, name)).DefaultIfEmpty(NameMatch.Different).Max() ?? NameMatch.Different;
    }

    /// <summary>The column of a source the collation may take for the name, as messages give it: <c>dbo.t's code</c>.</summary>
    private string Spelling(BoundSource source, string name)
    {
        var names = NamesOf(source);
        var spelt = ColumnsOf(source)?.FirstOrDefault(c => names.Compare(c, name) != NameMatch.Different) ?? name;
        return $"{(source.Target is TableTarget { Table.Name: var table } ? table.ToString() : source.Alias ?? "a source")}'s {spelt}";
    }

    /// <summary>Why a name is unknown that the collation may or may not take for each of <paramref name="candidates"/>.</summary>
    private string Unsettled(string name, IEnumerable<string> candidates) =>
        $"{name} may be {string.Join(" or ", candidates)}, or a column of another source, beside it or further out: which depends on how {Model.Names.Describe} compares names, which haruspex doesn't model.";

    /// <summary>
    /// The column of the source a qualifier names. Where that source hasn't it, SQL Server looks for a column by the qualifier instead, in any source in scope, and reads
    /// its property: <c>g.STSrid</c>, where <c>g</c> is a table's alias and a column of another (observed:
    /// <c>A_name_that_is_a_source_and_a_column_is_read_as_the_columns_property</c>). So the name is given no error where such a column may be there.
    /// </summary>
    private Resolution FromNamed(BoundSource source, List<Identifier> qualifier, string name, QueryScope scope, SourceLocation at)
    {
        if (FromSource(source, name, at) is not MissingColumn missing)
            return FromSource(source, name, at);
        var column = qualifier[^1].Value;
        return Further(scope, s => (qualifier.Count == 1 ? s.Sources : SourcesNamedBy([qualifier[0]], s.Sources).Select(n => n.Source)).Any(x => MayHaveProperty(x, column, name)))
            ? new MissingColumn(missing.Problem with { Detail = $"{missing.Problem.Detail.TrimEnd('.')}, but it may be a property of a column named {column}." }) { Owner = source }
            : missing;
    }

    /// <summary>The properties of <c>geometry</c>, <c>geography</c> and <c>hierarchyid</c>, which SQL Server compares by case whatever the collation (observed: <c>The_properties_of_a_system_clr_type</c>).</summary>
    private static readonly HashSet<string> SystemProperties = new(StringComparer.Ordinal) { "STX", "STY", "Lat", "Long", "STSrid", "HasZ", "HasM", "IsNull", "Z", "M" };

    /// <summary>
    /// Whether a source may have a column of a type with properties, by the name <paramref name="column"/>. A column of <c>xml</c> has none, but is refused for that and
    /// not as missing (227). One whose type isn't known may be of such a type. So may one of a source whose columns aren't known, which counts only where a system type
    /// has the property or the project has a CLR type: almost any name would count otherwise.
    /// </summary>
    private bool MayHaveProperty(BoundSource source, string column, string property)
    {
        if (IsUnlisted(source))
            return SystemProperties.Contains(property) || Model.UserTypes.Any(t => t is ClrType);
        if (Match(source, column) == NameMatch.Different)
            return false;
        var table = source.Target switch
        {
            TableTarget { Table: var own } => own,
            RelationTarget { Relation: TableVariable { Declaration: var declared } } => declared,
            RelationTarget { Relation: PseudoTable { Written: var written } } => written,
            _ => null,
        };
        var names = NamesOf(source);
        return table is null || table.Columns.Any(c => names.Compare(c.Name, column) != NameMatch.Different && SchemaRules.ResolveType(Model, c.Type) is not { BuiltIn.Kind: SqlTypeKind.BuiltIn });
    }

    private Resolution FromSource(BoundSource source, string name, SourceLocation at)
    {
        var names = NamesOf(source);
        if (source.Target is UnresolvedTarget { Problem: var problem })
        {
            // The source's own problem, moved to the column, so that each reference is reported where it is.
            return new UnboundSource(source, problem with { At = at });
        }

        if (source.Target is RelationTarget { Relation: { Columns: null } unlisted })
            return new UnlistedColumn(source, unlisted);

        // One column the collation takes for the name, or else one it may take for it: if that one isn't, the reference fails.
        // Two it takes for it (Code and code where case is ignored) can be made only where it doesn't, or not at all, and two it
        // may take for it can't be told apart (decision 0107).
        var columns = ColumnsOf(source) ?? [];
        var matched = columns.Select((c, i) => (Name: c, Index: i, Match: names.Compare(c, name))).Where(c => c.Match != NameMatch.Different).ToList();
        var sure = matched.Where(c => c.Match == NameMatch.Same).ToList();

        // OPENJSON may give two columns of one name, and the first the collation takes for the name is read (observed:
        // Openjson_gives_two_columns_of_one_name_and_a_name_reads_the_first). One before it that it only may take leaves that unknown.
        if (source.Target is RelationTarget { Relation: OpenJsonCall openJson } && matched is [{ Match: NameMatch.Same } first, ..])
            return new RelationColumn(source, openJson, first.Index);
        if (source.Target is RelationTarget { Relation: OpenJsonCall } && sure.Count > 0)
            sure = matched;
        var chosen = sure.Count > 0 ? sure : matched;
        var owner = source.Target is TableTarget { Table.Name: var tableName } ? tableName.ToString() : ((RelationTarget)source.Target).Relation.Name;
        if (chosen.Count > 1)
            return InCase(owner, [.. chosen.Select(c => c.Name)], at, names);
        if (chosen is [var one])
        {
            return source.Target is TableTarget { Table: var table }
                ? new TableColumn(source, table, table.Columns[one.Index])
                : new RelationColumn(source, ((RelationTarget)source.Target).Relation, one.Index);
        }

        return new MissingColumn(Problem(BindingProblemKind.UnresolvedColumn, source.Target is TableTarget ? $"The table {owner} has no column {name}." : $"{owner} has no column {name}.", at))
        {
            Owner = source,
            Refusal = 207,
        };
    }

    /// <summary>Why a column of <paramref name="relation"/> that more than one column may be is unknown.</summary>
    private static AmbiguousColumn InCase(string relation, List<string> variants, SourceLocation at, NameComparison names) => new(Problem(
        BindingProblemKind.UnresolvedColumn,
        $"{relation} has the columns {string.Join(" and ", variants)}, whose names {names.Describe} may take for one another, which haruspex doesn't model, so which one is read is not known.",
        at));

    /// <summary>
    /// What a variable reference means where <paramref name="names"/> are in force: a parameter of the body, a variable it
    /// declares, or neither, which SQL Server refuses.
    /// </summary>
    /// <param name="variable">The reference.</param>
    /// <param name="names">The names in force, whose declarations are the body's.</param>
    public static VariableResolution Resolve(VariableReference variable, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(names);
        return names.Declarations.Variable(new LocalName(variable.Name));
    }

    /// <summary>
    /// The position, among a write's target's columns, of each column its column list names (<c>INSERT … (a, b)</c>,
    /// <c>OUTPUT … INTO t (a, b)</c>), by its last part, ignoring case and trailing spaces; -1 for one the target doesn't have. A table's columns
    /// differ by more than case (reading refuses a pair that differs only in case, HAR1022, decision 0119), so this finds the one
    /// the collation can take the name for; under a collation that compares by case a list that names it in another case is
    /// refused at CREATE (207), and claims nothing. One that would mean another column there leaves the table unknown (decision 0265).
    /// </summary>
    /// <param name="listed">The column list.</param>
    /// <param name="columns">The target's columns, in order.</param>
    public static IReadOnlyList<int> Written(IEnumerable<ColumnReferenceExpression> listed, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(listed);
        ArgumentNullException.ThrowIfNull(columns);
        return [.. listed.Select(c => IsNamed(c) ? columns.ToList().FindIndex(n => NameComparison.Folds(n, WrittenColumn(c))) : -1)];
    }

    /// <summary>
    /// The name of the column <c>SET c.WRITE(…)</c> changes in place: its call target's last part; null when the target is not
    /// a column, which the parser doesn't make.
    /// </summary>
    /// <param name="clause">The SET clause.</param>
    public static string? MutatedColumn(FunctionCallSetClause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        return clause.MutatorFunction.CallTarget is MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: [.., var last] } ? last.Value : null;
    }

    /// <summary>Whether a column is written as its name alone, with nothing that says which source it is of.</summary>
    /// <param name="column">The reference.</param>
    public static bool IsNameAlone(ColumnReferenceExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.MultiPartIdentifier is { Identifiers.Count: 1 };
    }

    /// <summary>Whether a column a write lists has a name, as a graph table's pseudo column, such as <c>$from_id</c>, doesn't.</summary>
    /// <param name="column">The column as written.</param>
    public static bool IsNamed(ColumnReferenceExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.MultiPartIdentifier is not null;
    }

    /// <summary>The name of a column a write sets (<c>SET t.a = …</c>) or lists: its last part.</summary>
    /// <param name="column">The column as written.</param>
    public static string WrittenColumn(ColumnReferenceExpression column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.MultiPartIdentifier.Identifiers[^1].Value;
    }

    /// <summary>
    /// The name an UPDATE's or a MERGE's scope knows the table it writes by, by which a column it sets without one is read: its
    /// alias, or the name it is written with. Null where it has no other source (an UPDATE without FROM), or for a table variable
    /// without an alias, whose column is read by its own name.
    /// </summary>
    /// <param name="target">The table written, as written.</param>
    /// <param name="alias">A MERGE's alias for it, if it has one.</param>
    /// <param name="alone">Whether the statement reads no other source.</param>
    public static IList<Identifier>? WrittenSource(TableReference target, Identifier? alias, bool alone) => (alone, alias, target) switch
    {
        (true, _, _) => null,
        (_, { } named, _) => [named],
        (_, null, NamedTableReference { SchemaObject: var name }) => [.. name.Identifiers],
        _ => null,
    };

    /// <summary>
    /// A column a compound assignment sets, read as the target's (observed: <c>SET n += 1</c> reads the target's <c>n</c> where
    /// another source has one, and <c>SET n = n + 1</c> is ambiguous, 209): as written when it names its table, or with
    /// <paramref name="target"/> before it, placed where it is written.
    /// </summary>
    /// <param name="column">The column as written.</param>
    /// <param name="target">The name the scope knows the target by (<see cref="WrittenSource"/>), or null to read it as written.</param>
    public static ColumnReferenceExpression TargetsColumn(ColumnReferenceExpression column, IList<Identifier>? target)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (target is null || column.MultiPartIdentifier is not { Identifiers.Count: 1 } written)
            return column;
        var qualified = new MultiPartIdentifier();
        foreach (var part in target.Append(written.Identifiers[0]))
            qualified.Identifiers.Add(part);
        return new ColumnReferenceExpression
        {
            ColumnType = column.ColumnType,
            MultiPartIdentifier = qualified,
            FirstTokenIndex = column.FirstTokenIndex,
            LastTokenIndex = column.LastTokenIndex,
            ScriptTokenStream = column.ScriptTokenStream,
        };
    }

    /// <summary>
    /// The column a reference that is no column may be a property of, placed where it is written: <c>t.place</c> of <c>t.place.Lat</c>, which
    /// the parser gives as a column with a part too many. Null when <paramref name="reference"/> is a column of <paramref name="scope"/>, or has one part.
    /// </summary>
    /// <param name="reference">The reference as written.</param>
    /// <param name="scope">The scope of the query it is read in.</param>
    public ColumnReferenceExpression? ColumnOfProperty(ColumnReferenceExpression reference, QueryScope scope)
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.MultiPartIdentifier is not { Identifiers.Count: > 1 } written || Resolve(reference, scope) is not Unresolved)
            return null;
        var parts = new MultiPartIdentifier();
        foreach (var part in written.Identifiers.SkipLast(1))
            parts.Identifiers.Add(part);
        return new ColumnReferenceExpression
        {
            ColumnType = ColumnType.Regular,
            MultiPartIdentifier = parts,
            FirstTokenIndex = reference.FirstTokenIndex,
            LastTokenIndex = reference.LastTokenIndex,
            ScriptTokenStream = reference.ScriptTokenStream,
        };
    }
}
