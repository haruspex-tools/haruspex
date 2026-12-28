using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// Reads the tables and views that a <c>CREATE SCHEMA</c> makes as statements of its batch, after it, each by the name it gets: <c>CREATE SCHEMA sales CREATE TABLE stock (…)</c>
/// makes <c>sales.stock</c>. ScriptDom keeps them inside the statement, and a name written there without a schema as it is, which elsewhere is one of <c>dbo</c>.
/// </summary>
/// <remarks>
/// <para>
/// Observed (<c>NameClaimObservationTests</c>, SQL Server 2025). The statement makes tables and views, and gives, denies and revokes permissions; any other statement in it is refused.
/// A table or a view written with a schema is made there, <c>dbo</c> too. Where the statement names no schema, but only who owns it, a name without one is of <c>dbo</c>.
/// A foreign key to a name without a schema is to the statement's own table of that name in its schema, written before or after it, and otherwise to one of <c>dbo</c>, which
/// <see cref="ReferencedName"/> settles. Where one part fails, nothing is made.
/// </para>
/// <para>
/// The tree is put right once, where text is parsed (<see cref="ServerReading"/>), so that whatever reads a script's definitions reads these. The permissions stay where they are: nothing
/// here reads one.
/// </para>
/// </remarks>
internal static class SchemaElements
{
    /// <summary>Moves the tables and views of each <c>CREATE SCHEMA</c> of <paramref name="script"/>, which only a batch's own statement can be, in place.</summary>
    /// <param name="script">What a parser gave.</param>
    public static void Move(TSqlScript script)
    {
        foreach (var batch in script.Batches)
        {
            for (var i = batch.Statements.Count - 1; i >= 0; i--)
            {
                if (batch.Statements[i] is CreateSchemaStatement { StatementList.Statements: { Count: > 0 } within } schema)
                    Move(schema.Name, within, batch.Statements, i + 1);
            }
        }
    }

    private static void Move(Identifier? schema, IList<TSqlStatement> within, IList<TSqlStatement> batch, int at)
    {
        List<TSqlStatement> made = [.. within.Where(s => s is CreateTableStatement or ViewStatementBody)];
        if (schema is not null)
        {
            List<SchemaObjectName> tables = [.. made.OfType<CreateTableStatement>().Select(t => t.SchemaObjectName).Where(n => n is { ServerIdentifier: null, DatabaseIdentifier: null })];
            var references = new References();
            foreach (var statement in made)
                statement.Accept(references);
            foreach (var key in references.Found.Where(k => IsBare(k.ReferenceTableName)))
                key.ReferenceTableName = new ReferencedName(key.ReferenceTableName, schema.Value, tables);
            foreach (var name in made.Select(s => s is CreateTableStatement table ? table.SchemaObjectName : ((ViewStatementBody)s).SchemaObjectName).Where(IsBare))
                name.Identifiers.Insert(0, schema);
        }

        foreach (var statement in made)
        {
            within.Remove(statement);
            batch.Insert(at++, statement);
        }
    }

    /// <summary>Whether a name is of an object of the database and written without a schema.</summary>
    private static bool IsBare(SchemaObjectName name) => name.Count == 1 && !name.BaseIdentifier.Value.StartsWith('#');

    /// <summary>The foreign keys.</summary>
    private sealed class References : TSqlFragmentVisitor
    {
        public List<ForeignKeyConstraintDefinition> Found { get; } = [];

        public override void Visit(ForeignKeyConstraintDefinition node) => Found.Add(node);
    }
}
