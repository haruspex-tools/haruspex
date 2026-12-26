using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The foreign keys of a table definition (of <c>CREATE TABLE</c> or <c>ALTER TABLE … ADD</c>) that have an <c>ON DELETE</c>
/// or <c>ON UPDATE</c> action: a change to the referenced table's rows changes this table's, and fires its triggers.
/// </summary>
internal static class CascadingKeys
{
    /// <summary>The keys that a statement gives a permanent table; none for any other statement.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="file">Its file.</param>
    /// <param name="caller">Whether a name without a schema is the caller's, and so may be a table of any schema.</param>
    public static IEnumerable<CascadingKey> Of(TSqlStatement statement, string file, bool caller)
    {
        var (table, definition) = statement switch
        {
            CreateTableStatement create => (create.SchemaObjectName, create.Definition),
            AlterTableAddTableElementStatement add => (add.SchemaObjectName, add.Definition),
            _ => (null, null),
        };
        if (table is null || definition is null || table.BaseIdentifier.Value.StartsWith('#'))
            return [];

        return definition.TableConstraints.OfType<ForeignKeyConstraintDefinition>()
            .Concat(definition.ColumnDefinitions.SelectMany(c => c.Constraints.OfType<ForeignKeyConstraintDefinition>()))
            .Where(k => Acts(k.DeleteAction) || Acts(k.UpdateAction))
            .Select(k => new CascadingKey(Name(table), Name(k.ReferenceTableName), SyntaxReader.Span(file, k).Start));

        ObjectName Name(SchemaObjectName name) =>
            caller && name.SchemaIdentifier is null ? SyntaxReader.Name(name) with { Schema = WrittenName.AnySchema } : SyntaxReader.Name(name);
    }

    private static bool Acts(DeleteUpdateAction action) => action is not (DeleteUpdateAction.NotSpecified or DeleteUpdateAction.NoAction);
}
