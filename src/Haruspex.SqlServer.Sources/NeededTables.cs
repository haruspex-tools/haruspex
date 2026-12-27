using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The tables and views that a statement fails without: one it alters, puts an index or a trigger on, or references by a foreign key. Where the source defines
/// none of the name, the statement still says that the database has it
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>).
/// </summary>
/// <remarks>A <c>DROP</c> says nothing of the kind: with <c>IF EXISTS</c> it runs without the table, and after it there is none.</remarks>
internal static class NeededTables
{
    /// <summary>Each such name of this database.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="caller">Whether a name without a schema is the caller's, so that it doesn't say which schema has the table: such a name is left out.</param>
    public static IEnumerable<ObjectName> Of(TSqlStatement statement, bool caller)
    {
        var written = statement switch
        {
            CreateTableStatement create => References(create.Definition),
            AlterTableAddTableElementStatement add => [add.SchemaObjectName, .. References(add.Definition)],
            AlterTableStatement alter => [alter.SchemaObjectName],
            CreateIndexStatement index => [index.OnName],
            CreateColumnStoreIndexStatement index => [index.OnName],
            TriggerStatementBody { TriggerObject.Name: { } on } => [on],
            _ => [],
        };
        return written.Where(n => n is { ServerIdentifier: null, DatabaseIdentifier: null } && !(caller && n.SchemaIdentifier is null)).Select(SyntaxReader.Name);
    }

    private static IEnumerable<SchemaObjectName> References(TableDefinition? definition) => definition is null
        ? []
        : definition.TableConstraints.Concat(definition.ColumnDefinitions.SelectMany(c => c.Constraints)).OfType<ForeignKeyConstraintDefinition>().Select(k => k.ReferenceTableName);
}
