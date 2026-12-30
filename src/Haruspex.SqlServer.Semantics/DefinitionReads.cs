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
        var finder = new Finder(model, SchemaSearch.Within(schema), ScopedFinder.TableVariables(fragment));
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
        var finder = new Finder(model, SchemaSearch.Within(schema), ScopedFinder.TableVariables(fragment));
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
                && !(target.Schema is { } schema && model.Databases.GetValueOrDefault(database)?.FindCalled(new ObjectName(schema, target.Name)) is ScalarFunction);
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
        model.ServerNames.Taking(name) is null && model.Replaced(NameSet.Objects, name) is null && model.FindTableRedefinition(name) is null
        && (model.FindTable(name) is not null || model.FindReadable(name) is not null || model.FindFunction(name) is not null || model.FindProcedure(name) is not null);

    /// <summary>The one object of this database a name without a schema surely means, looked for where <paramref name="search"/> says; null when none is.</summary>
    internal static SchemaObject? Found(DatabaseModel model, string name, SchemaSearch search) =>
        model.ServerNames.Taking(null, name) is null && SchemaNames.Resolve([.. model.Tables, .. model.Readable], name, search, model.NameChangesIn(NameSet.Objects), model.Names) is OneObject { Named: var found } && IsHere(model, found.Name) ? found : null;

    /// <summary>Whether a name of another database the source holds is a table there, without a masked column.</summary>
    private static bool IsUnmaskedTable(DatabaseModel model, string database, string? schema, string name) =>
        !string.IsNullOrEmpty(schema)
        && (SystemViews.IsSystemSchema(schema, SystemViews.NamesIn(model, database))
            || (model.Databases.TryGetValue(database, out var other) && other.ServerNames.Taking(schema, name) is null && other.FindTable(new ObjectName(schema, name)) is { } table
                && IsHere(other, table.Name) && !table.Columns.Any(c => c.IsMasked || c.IsComputed)));

    private sealed class Finder(DatabaseModel model, SchemaSearch search, Dictionary<string, TableDefinition> variables) : ScopedFinder(model, search, variables)
    {
        private readonly HashSet<ObjectName> found = [];

        public IReadOnlyCollection<ObjectName> Found => found;

        public string? First { get; private set; }

        /// <summary>The first object read for its rows that isn't proven to be here, a synonym's included.</summary>
        public string? FirstSource { get; private set; }

        /// <summary>What a write changes, which may be written by an alias of its FROM's.</summary>
        private readonly HashSet<TableReference> targets = new(ReferenceEqualityComparer.Instance);

        public override void Visit(DataModificationSpecification node) => targets.Add(node.Target);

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
                    if (!IsNodes(call) && (SystemRowsetCall.Called(call.SchemaObject, Model.Names) is null || !SystemRowsetCall.IsSurelySystems(call.SchemaObject, Model.Names)))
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
            if (target.Count > 1 || !(SystemViews.IsSystemSchema(callee.Schema, Model.Names) || Finds(callee)))
                Note(string.Join('.', target.SkipLast(1).Select(i => i.Value).Append(callee.ToString())));
        }

        private void Object(SchemaObjectName name, bool function, bool isTarget = false)
        {
            var one = name.BaseIdentifier.Value;
            var here = name switch
            {
                { ServerIdentifier: not null } => false,

                // A temporary table's values are its own (observed: A_masked_column_of_a_temporary_table_is_not_masked_to_the_session_that_made_it).
                _ when one.StartsWith('#') => true,
                { DatabaseIdentifier.Value: var database } => !function && IsUnmaskedTable(Model, database, name.SchemaIdentifier?.Value, one),
                { SchemaIdentifier.Value: var schema } => SystemViews.IsSystemSchema(schema, Model.Names) || Finds(new ObjectName(schema, one)),
                _ => (!function && Ctes.Any(c => Model.Names.Compare(c, one) == NameMatch.Same))
                    || (!Ctes.Any(c => Model.Names.Compare(c, one) == NameMatch.Unsure) && DefinitionReads.Found(Model, one, Search) is { Name: var own } && Finds(own)),
            };
            if (!here)
                Note(FragmentText.OneLine(name));
            if (isTarget || FirstSource is not null)
                return;
            if (!here)
                FirstSource = FragmentText.OneLine(name);
            else if (Synonyms(name).FirstOrDefault(s => Unproven(s, Model)) is { } synonym)
                FirstSource = $"{FragmentText.OneLine(name)}, which stands for {synonym.For}";
        }

        /// <summary>The synonyms a name of this database may mean, by its last part where it has no schema.</summary>
        private IEnumerable<Synonym> Synonyms(SchemaObjectName name) => name switch
        {
            { DatabaseIdentifier: not null } => [],
            { SchemaIdentifier.Value: var schema } => Model.FindReadable(new ObjectName(schema, name.BaseIdentifier.Value)) is Synonym synonym ? [synonym] : [],
            _ => DefinitionReads.Found(Model, name.BaseIdentifier.Value, Search) is Synonym found ? [found] : [],
        };

        /// <summary>Whether this database surely has the object, noted as read when it does.</summary>
        private bool Finds(ObjectName name)
        {
            if (!IsHere(Model, name))
                return false;
            found.Add(name);
            return true;
        }

        private void Note(string text) => First ??= text;
    }
}
