using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What a definition reads that can't be shown to be an object the source holds. It is asked where a mask may be lost (decision 0118), so the rule is to
/// pass only what is known: an object of this database, found for certain; a table of another database the source holds, with no masked column; the
/// system's own; a CTE where its name is in scope; and a method of a column whose type has methods. Anything else is unproven, whatever it is.
/// </summary>
/// <remarks>
/// <see cref="StatementNames.InBindingOrder"/> answers another question, what a statement may be refused for, and may leave a name out.
/// </remarks>
public static class DefinitionReads
{
    /// <summary>
    /// The objects of this database that <paramref name="fragment"/> reads, by their own names, however it writes them; and the first thing it reads
    /// that isn't proven to be here, as written, null when all it reads is.
    /// </summary>
    /// <param name="fragment">A module's body or query, or a computed column's expression.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="schema">The schema of the module or table.</param>
    public static (IReadOnlyCollection<ObjectName> Found, string? Unproven) Of(TSqlFragment fragment, DatabaseModel model, string schema)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        var variables = new VariableFinder();
        fragment.Accept(variables);
        var finder = new Finder(model, SchemaSearch.Within(schema), variables.Tables);
        fragment.Accept(finder);
        return (finder.Found, finder.First);
    }

    /// <summary>
    /// The first table, view or function that <paramref name="fragment"/> reads rows from and that isn't proven to be here, itself or what a synonym of it stands for, as written, with what the synonym stands for;
    /// null when each is. What a write changes isn't read.
    /// </summary>
    /// <param name="fragment">A module's body or query, or a computed column's expression.</param>
    /// <param name="model">The project's model.</param>
    /// <param name="schema">The schema of the module or table.</param>
    public static string? UnprovenSource(TSqlFragment fragment, DatabaseModel model, string schema)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        var variables = new VariableFinder();
        fragment.Accept(variables);
        var finder = new Finder(model, SchemaSearch.Within(schema), variables.Tables);
        fragment.Accept(finder);
        return finder.FirstSource;
    }

    /// <summary>
    /// Whether a synonym stands for something not proven to be here. One for a scalar function of another database is proven: the server masks nothing
    /// for a call through it (observed: <c>What_a_body_reads_in_another_database_masks_what_it_returns</c>).
    /// </summary>
    /// <param name="synonym">The synonym.</param>
    /// <param name="model">The project's model.</param>
    public static bool Unproven(Synonym synonym, DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(synonym);
        ArgumentNullException.ThrowIfNull(model);
        var target = synonym.For;
        if (target.Server is not null)
            return true;
        if (target.Database is { } database)
        {
            return !IsUnmaskedTable(model, database, target.Schema, target.Name)
                && !(target.Schema is { } schema && model.Databases.GetValueOrDefault(database)?.FindFunction(new ObjectName(schema, target.Name)) is ScalarFunction);
        }

        return target.Schema is { } own ? !IsHere(model, new ObjectName(own, target.Name)) : Found(model, target.Name, SchemaSearch.Within(synonym)) is null;
    }

    /// <summary>
    /// Whether a column that a name was resolved to is surely the one the name means. A name in another case is refused where case tells names apart, except
    /// before a call: SQL Server then takes it for a function's schema (observed: <c>A_column_named_in_another_case_does_not_hide_a_function</c>). A column of
    /// another database's table is named by that database's collation (observed: <c>Another_databases_columns_are_told_apart_by_its_own_collation</c>).
    /// So is the source's name before it: beside the source <c>s</c>, <c>S.mis.value()</c> calls a function of the database <c>S</c> (observed:
    /// <c>A_source_named_in_another_case_does_not_hide_another_databases_function</c>).
    /// </summary>
    /// <param name="column">What the name was resolved to.</param>
    /// <param name="written">The name.</param>
    /// <param name="model">The project's model.</param>
    public static bool IsSurely(Resolution column, ColumnReferenceExpression written, DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(model);
        var own = column switch
        {
            TableColumn { Column.Name: var name } => name,
            RelationColumn { Relation.Columns: { } columns, Ordinal: >= 0 and var at } => columns.ElementAtOrDefault(at),
            _ => null,
        };
        var source = column switch
        {
            TableColumn { Source: var from } => from,
            RelationColumn { Source: var from } => from,
            _ => null,
        };
        if (source is null)
            return true;
        IReadOnlyList<Identifier> parts = [.. written.MultiPartIdentifier.Identifiers];
        var named = parts switch
        {
            [_] => NameMatch.Same,
            [var alias, _] => source.Alias is { } exposed ? model.Names.Compare(exposed, alias.Value) : NameMatch.Unsure,
            [var schema, var table, _] => source.Exposed?.Named(schema.Value, table.Value, model.Names) ?? NameMatch.Unsure,
            _ => NameMatch.Unsure,
        };
        return named == NameMatch.Same && (own is null || Binder.NamesOf(source, model).Compare(own, parts[^1].Value) == NameMatch.Same);
    }

    /// <summary>Whether <paramref name="name"/> is an object of this database, one definition of it, that no statement of the source replaces.</summary>
    private static bool IsHere(DatabaseModel model, ObjectName name) =>
        model.Replaced(NameSet.Objects, name) is null && model.FindTableRedefinition(name) is null
        && (model.FindTable(name) is not null || model.FindReadable(name) is not null || model.FindFunction(name) is not null || model.FindProcedure(name) is not null);

    /// <summary>The one object of this database a name without a schema surely means, looked for where <paramref name="search"/> says; null when none is.</summary>
    private static SchemaObject? Found(DatabaseModel model, string name, SchemaSearch search) =>
        SchemaNames.Resolve([.. model.Tables, .. model.Readable], name, search, model.NameChangesIn(NameSet.Objects), model.Names) is OneObject { Named: var found } && IsHere(model, found.Name) ? found : null;

    /// <summary>Whether a name of another database the source holds is a table there, without a masked column.</summary>
    private static bool IsUnmaskedTable(DatabaseModel model, string database, string? schema, string name) =>
        !string.IsNullOrEmpty(schema)
        && (SystemViews.IsSystemSchema(schema, SystemViews.NamesIn(model, database))
            || (model.Databases.TryGetValue(database, out var other) && other.FindTable(new ObjectName(schema, name)) is { } table
                && IsHere(other, table.Name) && !table.Columns.Any(c => c.IsMasked || c.IsComputed)));

    /// <summary>The tables a body declares as variables, by name.</summary>
    private sealed class VariableFinder : TSqlFragmentVisitor
    {
        // Two that differ only in case are refused (HAR1022).
        public Dictionary<string, TableDefinition> Tables { get; } = new(NameComparison.Folded);

        public override void Visit(DeclareTableVariableBody node)
        {
            if (node.VariableName is { Value: var name })
                Tables[name] = node.Definition;
        }
    }

    private sealed class Finder(DatabaseModel model, SchemaSearch search, Dictionary<string, TableDefinition> variables) : TSqlFragmentVisitor
    {
        private readonly HashSet<WithCtesAndXmlNamespaces> read = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<TableReference> applied = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<ObjectName> found = [];
        private readonly Stack<List<TableReference>> scopes = new();
        private List<string> ctes = [];

        public IReadOnlyCollection<ObjectName> Found => found;

        public string? First { get; private set; }

        /// <summary>The first object read for its rows that isn't proven to be here, a synonym's included.</summary>
        public string? FirstSource { get; private set; }

        /// <summary>What a write changes, which may be written by an alias of its FROM's.</summary>
        private readonly HashSet<TableReference> targets = new(ReferenceEqualityComparer.Instance);

        public override void Visit(DataModificationSpecification node) => targets.Add(node.Target);

        // A CTE's name is in scope in its own query, in those after it and in the statement, and nowhere else.
        public override void ExplicitVisit(SelectStatement node) => Statement(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(InsertStatement node) => Statement(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(UpdateStatement node) => Statement(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(DeleteStatement node) => Statement(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(MergeStatement node) => Statement(node, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(WithCtesAndXmlNamespaces node)
        {
            if (!read.Add(node))
                return;
            foreach (var cte in node.CommonTableExpressions)
            {
                ctes.Add(cte.ExpressionName.Value);
                cte.QueryExpression.Accept(this);
            }
        }

        public override void ExplicitVisit(QuerySpecification node) => Scope(node.FromClause, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(UpdateSpecification node) => Scope(node.FromClause, () => base.ExplicitVisit(node));

        public override void ExplicitVisit(DeleteSpecification node) => Scope(node.FromClause, () => base.ExplicitVisit(node));

        // A derived table sees its FROM clause's other sources only where it is applied to them.
        public override void ExplicitVisit(UnqualifiedJoin node)
        {
            if (node.UnqualifiedJoinType is UnqualifiedJoinType.CrossApply or UnqualifiedJoinType.OuterApply)
                applied.UnionWith(Sources(node.SecondTableReference));
            base.ExplicitVisit(node);
        }

        public override void ExplicitVisit(QueryDerivedTable node)
        {
            if (applied.Contains(node) || !scopes.TryPop(out var beside))
            {
                base.ExplicitVisit(node);
                return;
            }

            base.ExplicitVisit(node);
            scopes.Push(beside);
        }

        // Every kind of source but those that read no object of their own, or whose name is read below, is unproven: OPENROWSET, OPENQUERY,
        // CHANGETABLE and any a later version adds.
        public override void Visit(TableReference node)
        {
            switch (node)
            {
                case NamedTableReference named:
                    Object(named.SchemaObject, function: false, isTarget: targets.Contains(named));
                    break;
                case FullTextTableReference { TableName: { } searched }:
                    Object(searched, function: false);
                    break;
                case SchemaObjectFunctionTableReference call:
                    if (!IsNodes(call) && (SystemRowsetCall.Called(call.SchemaObject, model.Names) is null || !SystemRowsetCall.IsSurelySystems(call.SchemaObject, model.Names)))
                        Object(call.SchemaObject, function: true);
                    break;
                case QueryDerivedTable or InlineDerivedTable or JoinTableReference or JoinParenthesisTableReference or OdbcQualifiedJoinTableReference
                    or PivotedTableReference or UnpivotedTableReference or VariableTableReference or VariableMethodCallTableReference
                    or OpenJsonTableReference or OpenXmlTableReference or GlobalFunctionTableReference or AIGenerateFixedChunksTableReference:
                    break;
                default:
                    Note(FragmentText.OneLine(node));

                    // An object of another server, read by its name. A query sent there as text isn't one: its rows come back once (observed:
                    // A_value_from_another_server_is_computed_again_unless_its_query_is_sent_as_text). The rest is left out, for it may hold a password.
                    FirstSource ??= node switch
                    {
                        AdHocTableReference { Object.SchemaObjectName: { } far } => $"OPENDATASOURCE(…).{FragmentText.OneLine(far)}",
                        OpenRowsetTableReference { Object: { } far } => $"OPENROWSET(…, {FragmentText.OneLine(far)})",
                        _ => null,
                    };
                    break;
            }
        }

        public override void Visit(FunctionCall call)
        {
            if (call.CallTarget is not MultiPartIdentifierCallTarget { MultiPartIdentifier.Identifiers: { Count: > 0 } target } || IsMethodsColumn([.. target.Select(i => i.Value)], type => TypeMethods.Has(type, call.FunctionName.Value, call.Parameters.Count)))
                return;
            var schema = target[^1];
            var callee = new ObjectName(schema.Value, call.FunctionName.Value);

            // A scalar function is always called with its schema. One of another database, or of a longer name, is unproven.
            if (target.Count > 1 || !(SystemViews.IsSystemSchema(callee.Schema, model.Names) || Finds(callee)))
                Note(string.Join('.', target.SkipLast(1).Select(i => i.Value).Append(callee.ToString())));
        }

        private void Statement(StatementWithCtesAndXmlNamespaces node, Action visit)
        {
            var outer = ctes;
            ctes = [.. outer];
            node.WithCtesAndXmlNamespaces?.Accept(this);
            visit();
            ctes = outer;
        }

        private void Scope(FromClause? from, Action visit)
        {
            scopes.Push([.. (from?.TableReferences ?? []).SelectMany(Sources)]);
            visit();
            scopes.Pop();
        }

        /// <summary>The sources of a FROM clause's reference, its joins opened.</summary>
        private static IEnumerable<TableReference> Sources(TableReference reference) => reference switch
        {
            JoinTableReference join => Sources(join.FirstTableReference).Concat(Sources(join.SecondTableReference)),
            JoinParenthesisTableReference parenthesis => Sources(parenthesis.Join),
            OdbcQualifiedJoinTableReference odbc => Sources(odbc.TableReference),
            _ => [reference],
        };

        private void Object(SchemaObjectName name, bool function, bool isTarget = false)
        {
            var one = name.BaseIdentifier.Value;
            var here = name switch
            {
                { ServerIdentifier: not null } => false,

                // A temporary table's values are its own (observed: A_masked_column_of_a_temporary_table_is_not_masked_to_the_session_that_made_it).
                _ when one.StartsWith('#') => true,
                { DatabaseIdentifier.Value: var database } => !function && IsUnmaskedTable(model, database, name.SchemaIdentifier?.Value, one),
                { SchemaIdentifier.Value: var schema } => SystemViews.IsSystemSchema(schema, model.Names) || Finds(new ObjectName(schema, one)),
                _ => (!function && ctes.Any(c => model.Names.Compare(c, one) == NameMatch.Same))
                    || (!ctes.Any(c => model.Names.Compare(c, one) == NameMatch.Unsure) && DefinitionReads.Found(model, one, search) is { Name: var own } && Finds(own)),
            };
            if (!here)
                Note(FragmentText.OneLine(name));
            if (isTarget || FirstSource is not null)
                return;
            if (!here)
                FirstSource = FragmentText.OneLine(name);
            else if (Synonyms(name).FirstOrDefault(s => Unproven(s, model)) is { } synonym)
                FirstSource = $"{FragmentText.OneLine(name)}, which stands for {synonym.For}";
        }

        /// <summary>The synonyms a name of this database may mean, by its last part where it has no schema.</summary>
        private IEnumerable<Synonym> Synonyms(SchemaObjectName name) => name switch
        {
            { DatabaseIdentifier: not null } => [],
            { SchemaIdentifier.Value: var schema } => model.FindReadable(new ObjectName(schema, name.BaseIdentifier.Value)) is Synonym synonym ? [synonym] : [],
            _ => DefinitionReads.Found(model, name.BaseIdentifier.Value, search) is Synonym found ? [found] : [],
        };

        /// <summary>Whether a call in FROM is XML's <c>nodes()</c> of a column in scope.</summary>
        private bool IsNodes(SchemaObjectFunctionTableReference call) =>
            call.Columns.Count > 0 && XmlMethods.Named(call.SchemaObject.BaseIdentifier.Value) == XmlMethod.Nodes
            && IsMethodsColumn([.. call.SchemaObject.Identifiers.SkipLast(1).Select(i => i.Value)], type => type == TypeMethods.Xml);

        /// <summary>
        /// Whether the parts before a call's name are surely a column whose type has the method, so that the call is the method's: <c>doc</c>, <c>o.doc</c> or
        /// <c>dbo.orders.doc</c>. SQL Server takes the name for a function's schema where the column's type hasn't (observed:
        /// <c>A_column_whose_type_has_no_methods_does_not_hide_a_function</c>), so a column whose type isn't known doesn't count.
        /// </summary>
        /// <param name="parts">The parts before the call's name.</param>
        /// <param name="has">Whether the type, as <see cref="TypeMethods.Of"/> gives it, has the method.</param>
        private bool IsMethodsColumn(IReadOnlyList<string> parts, Func<string?, bool> has)
        {
            foreach (var sources in scopes)
            {
                var named = sources.Select(s => (Source: s, Match: parts.Count == 1 ? NameMatch.Same : Exposes(s, [.. parts.SkipLast(1)]))).Where(s => s.Match != NameMatch.Different).ToList();
                if (named.Count == 0)
                    continue;

                // The nearest scope that has the column decides; one that may have it leaves the rest unread.
                var having = named.Select(s => s.Match == NameMatch.Same ? HasColumn(s.Source, parts[^1], has) : null).ToList();
                if (having.Any(h => h is true))
                    return true;
                if (having.Any(h => h is null) || parts.Count > 1)
                    return false;
            }

            return false;
        }

        private NameMatch Exposes(TableReference source, IReadOnlyList<string> qualifier) => (source, qualifier) switch
        {
            (TableReferenceWithAlias { Alias.Value: var alias }, [var only]) => model.Names.Compare(alias, only),
            (NamedTableReference { Alias: null, SchemaObject.BaseIdentifier.Value: var name }, [var only]) => model.Names.Compare(name, only),
            (NamedTableReference { Alias: null, SchemaObject: { SchemaIdentifier.Value: var schema, BaseIdentifier.Value: var name } }, [var first, var second]) =>
                (model.Names.Compare(schema, first), model.Names.Compare(name, second)) switch
                {
                    (NameMatch.Same, NameMatch.Same) => NameMatch.Same,
                    (NameMatch.Different, _) or (_, NameMatch.Different) => NameMatch.Different,
                    _ => NameMatch.Unsure,
                },
            _ => NameMatch.Different,
        };

        /// <summary>Whether a source surely has a column of this name whose type has the method; false where it surely has none of the name, null where neither is known.</summary>
        private bool? HasColumn(TableReference source, string column, Func<string?, bool> has) => source switch
        {
            // The one column of nodes() is xml.
            VariableMethodCallTableReference { Columns: var columns } => Among(columns, c => c.Value, _ => has(TypeMethods.Xml), column, model.Names),
            SchemaObjectFunctionTableReference { Columns: { Count: > 0 } columns } call when XmlMethods.Named(call.SchemaObject.BaseIdentifier.Value) == XmlMethod.Nodes =>
                Among(columns, c => c.Value, _ => has(TypeMethods.Xml), column, model.Names),
            NamedTableReference named when Table(named.SchemaObject) is { } table => Among(table.Columns, c => c.Name, c => has(TypeMethods.Of(c.Type)), column, model.Names),

            // The server's collation compares a table variable's columns, which no source records.
            VariableTableReference { Variable.Name: var name } when variables.GetValueOrDefault(name) is { } declared =>
                Among(declared.ColumnDefinitions, c => c.ColumnIdentifier.Value, c => has(c.DataType is XmlDataTypeReference ? TypeMethods.Xml : null), column, NameComparison.Server),
            _ => null,
        };

        private static bool? Among<T>(IEnumerable<T> columns, Func<T, string> name, Func<T, bool> has, string written, NameComparison names)
        {
            var may = columns.Select(c => (Column: c, Match: names.Compare(name(c), written))).Where(c => c.Match != NameMatch.Different).ToList();
            return may switch
            {
                [] => false,
                [(var only, NameMatch.Same)] when has(only) => true,
                _ => null,
            };
        }

        private Table? Table(SchemaObjectName name) =>
            name.DatabaseIdentifier is not null || name.ServerIdentifier is not null ? null
            : name.SchemaIdentifier is { Value: var schema } ? model.FindTable(new ObjectName(schema, name.BaseIdentifier.Value))
            : ctes.Any(c => model.Names.Compare(c, name.BaseIdentifier.Value) != NameMatch.Different) ? null
            : DefinitionReads.Found(model, name.BaseIdentifier.Value, search) as Table;

        /// <summary>Whether this database surely has the object, noted as read when it does.</summary>
        private bool Finds(ObjectName name)
        {
            if (!IsHere(model, name))
                return false;
            found.Add(name);
            return true;
        }

        private void Note(string text) => First ??= text;
    }
}
