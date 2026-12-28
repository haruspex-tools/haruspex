using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The temporary tables that a statement names in a place whose effect on them isn't modelled, so what the walk knew of each may
/// hold no longer. <c>ALTER TABLE #a SWITCH TO #t</c> is one: it alters <c>#a</c>, and fills <c>#t</c> too (observed:
/// A_switch_moves_every_row_of_one_temporary_table_into_another).
/// </summary>
/// <remarks>
/// The places that are modelled are listed, rather than those that aren't, so a new one makes a table unknown until someone reads it:
/// a <c>FROM</c> and a write's target, the table that a statement defines, alters, truncates or drops, that of its index, and three that
/// change no table: <c>SET IDENTITY_INSERT</c>, <c>OPENXML … WITH</c> a table's name, which reads its columns, and a foreign key, which the
/// server doesn't enforce for a temporary table. The statements that write a <c>text</c> column through a pointer name the table
/// inside a column's name (<c>#t.n</c>), which isn't looked at here. Nothing is claimed after one now, and whoever models them has to count it as a write of the table.
/// </remarks>
public static class OtherTemporaryUses
{
    /// <summary>The tables <paramref name="fragment"/> names so, each once.</summary>
    /// <param name="fragment">A statement, or a whole body.</param>
    public static IReadOnlySet<LocalName> In(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var uses = new Finder();
        fragment.Accept(uses);
        return uses.Named.Where(n => !uses.Modelled.Contains(n)).Select(Binder.Temporary).OfType<LocalName>().ToHashSet();
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public HashSet<SchemaObjectName> Modelled { get; } = new(ReferenceEqualityComparer.Instance);

        public List<SchemaObjectName> Named { get; } = [];

        public override void Visit(SchemaObjectName node) => Named.Add(node);

        public override void Visit(NamedTableReference node) => Known(node.SchemaObject);

        public override void Visit(SelectStatement node) => Known(node.Into);

        public override void Visit(CreateTableStatement node) => Known(node.SchemaObjectName);

        public override void Visit(AlterTableStatement node) => Known(node.SchemaObjectName);

        public override void Visit(TruncateTableStatement node) => Known(node.TableName);

        public override void Visit(DropTableStatement node)
        {
            foreach (var name in node.Objects)
                Known(name);
        }

        public override void Visit(CreateIndexStatement node) => Known(node.OnName);

        public override void Visit(AlterIndexStatement node) => Known(node.OnName);

        public override void Visit(DropIndexClause node) => Known(node.Object);

        public override void Visit(BackwardsCompatibleDropIndexClause node) => Known(node.Index);

        public override void Visit(SetIdentityInsertStatement node) => Known(node.Table);

        public override void Visit(OpenXmlTableReference node) => Known(node.TableName);

        public override void Visit(ForeignKeyConstraintDefinition node) => Known(node.ReferenceTableName);

        private void Known(SchemaObjectName? name)
        {
            if (name is not null)
                Modelled.Add(name);
        }
    }
}
