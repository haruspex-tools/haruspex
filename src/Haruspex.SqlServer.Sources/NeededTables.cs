using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The tables and views that a statement fails without: one it alters, puts an index or a trigger on, or references by a foreign key, and
/// one that a view or an inline function it creates reads. Where the source defines
/// none of the name, the statement still says that the database has it
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>).
/// </summary>
/// <remarks>
/// A <c>DROP</c> says nothing of the kind: with <c>IF EXISTS</c> it runs without the table, and after it there is none. Nor does the body of any other module, which is created
/// without the tables it reads. Other statements that fail without the table, such as <c>TRUNCATE TABLE</c> or a script's own <c>INSERT</c>, aren't counted, which the README says.
/// </remarks>
internal static class NeededTables
{
    /// <summary>Each such name of this database.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="caller">Whether a name without a schema is the caller's, so that it doesn't say which schema has the table: such a name is left out.</param>
    /// <param name="names">How the database compares names: a foreign key that may be to either of two tables doesn't say that it has either.</param>
    public static IEnumerable<ObjectName> Of(TSqlStatement statement, bool caller, NameComparison names)
    {
        var written = statement switch
        {
            CreateTableStatement create => References(create.Definition),
            AlterTableAddTableElementStatement add => [add.SchemaObjectName, .. References(add.Definition)],
            AlterTableStatement alter => [alter.SchemaObjectName],
            CreateIndexStatement index => [index.OnName],
            CreateColumnStoreIndexStatement index => [index.OnName],
            TriggerStatementBody { TriggerObject.Name: { } on } => [on],
            ViewStatementBody view => ReadBy(view.SelectStatement),
            FunctionStatementBody { ReturnType: SelectFunctionReturnType { SelectStatement: var select } } => ReadBy(select),
            _ => [],
        };
        return from name in written
               where name is { ServerIdentifier: null, DatabaseIdentifier: null }
               let meant = ReferencedName.Meant(name, names)
               where meant.Count == 1 && !(caller && name.SchemaIdentifier is null && meant[0] == SyntaxReader.Name(name))
               select meant[0];
    }

    /// <summary>
    /// The tables that a query names with their schemas. A name without one may be a common table expression's, or <c>dbo</c>'s. A system view is in every database.
    /// </summary>
    private static IEnumerable<SchemaObjectName> ReadBy(SelectStatement? select)
    {
        var tables = new Tables();
        select?.Accept(tables);
        return tables.Found.Where(n => n.SchemaIdentifier is { Value: var schema } && !NameComparison.Folds(schema, "sys") && !NameComparison.Folds(schema, "INFORMATION_SCHEMA"));
    }

    private static IEnumerable<SchemaObjectName> References(TableDefinition? definition) => definition is null
        ? []
        : definition.TableConstraints.Concat(definition.ColumnDefinitions.SelectMany(c => c.Constraints)).OfType<ForeignKeyConstraintDefinition>().Select(k => k.ReferenceTableName);

    private sealed class Tables : TSqlFragmentVisitor
    {
        public List<SchemaObjectName> Found { get; } = [];

        public override void Visit(NamedTableReference node) => Found.Add(node.SchemaObject);
    }
}
