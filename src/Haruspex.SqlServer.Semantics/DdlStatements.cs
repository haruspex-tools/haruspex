using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which DDL event a statement raises, and so which DDL triggers it may fire: the one answer for a body that is walked, for a
/// trigger's body and for a procedure one calls. A statement it doesn't know may raise any, so it is never taken to raise none.
/// </summary>
/// <remarks>
/// <para>
/// <b>Observed</b> (A_statement_raises_the_ddl_event_it_is_said_to_and_one_of_a_temporary_table_raises_none): <c>CREATE</c>,
/// <c>ALTER</c> and <c>DROP</c> of a permanent table or of its index raises the event of that name, every form of
/// <c>ALTER TABLE</c> raising <c>ALTER_TABLE</c>, and <c>SELECT … INTO</c> a permanent table raises <c>CREATE_TABLE</c>. The same of
/// a temporary table, local or global, raises none. Nor does <c>TRUNCATE TABLE</c>, DML, or a statement that only runs others.
/// </para>
/// <para>
/// Only a name that starts with <c>#</c> is a temporary table's, so a table that may be either counts as permanent.
/// </para>
/// </remarks>
public static class DdlStatements
{
    /// <summary>
    /// The events a statement raises itself, apart from those of the statements in it, with the permanent objects it names; no
    /// event for one known to raise none, and null for one that isn't known.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static (DdlEvents Events, IReadOnlyList<SchemaObjectName> Objects)? Raised(TSqlStatement statement) => statement switch
    {
        SelectStatement { Into: null } => None,
        SelectStatement { Into: { } made } => Of(DdlEvents.CreateTable, made),
        CreateTableStatement create => Of(DdlEvents.CreateTable, create.SchemaObjectName),
        AlterTableStatement alter => Of(DdlEvents.AlterTable, alter.SchemaObjectName),
        DropTableStatement drop => Of(DdlEvents.DropTable, [.. drop.Objects]),
        CreateIndexStatement index => Of(DdlEvents.CreateIndex, index.OnName),
        CreateColumnStoreIndexStatement index => Of(DdlEvents.CreateIndex, index.OnName),
        AlterIndexStatement index => Of(DdlEvents.AlterIndex, index.OnName),
        DropIndexStatement drop => Of(DdlEvents.DropIndex, [.. SyntaxReader.DroppedIndexes(drop).Select(d => d.Table)]),
        AlterFullTextIndexStatement index => Of(DdlEvents.AlterFullTextIndex, index.OnName),
        DropLoginStatement => (DdlEvents.DropLogin, []),
        InsertStatement or UpdateStatement or DeleteStatement or MergeStatement or TruncateTableStatement
            or ExecuteStatement
            or BeginEndBlockStatement or IfStatement or WhileStatement or TryCatchStatement
            or BreakStatement or ContinueStatement or ReturnStatement or GoToStatement or LabelStatement
            or DeclareVariableStatement or DeclareTableVariableStatement or SetVariableStatement
            or PrintStatement or RaiseErrorStatement or ThrowStatement or WaitForStatement
            or BeginTransactionStatement or CommitTransactionStatement or RollbackTransactionStatement or SaveTransactionStatement
            or DeclareCursorStatement or OpenCursorStatement or FetchCursorStatement or CloseCursorStatement or DeallocateCursorStatement
            or PredicateSetStatement or SetCommandStatement or SetRowCountStatement or SetTransactionIsolationLevelStatement
            or SetStatisticsStatement or SetIdentityInsertStatement
            or ExecuteAsStatement or RevertStatement
            // An index declared in a table's definition, which ScriptDom makes a statement: CREATE TABLE raises the one event.
            or IndexDefinition => None,
        _ => null,
    };

    /// <summary>
    /// As <see cref="Raised"/>, with the event that a call of one of the server's own procedures raises (<see cref="SystemProcedureNames"/>): <c>sp_rename</c> raises <c>RENAME</c> and
    /// <c>sp_bindefault</c> <c>BIND_DEFAULT</c> (observed), of which <see cref="DdlEvents"/> has neither.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static (DdlEvents Events, IReadOnlyList<SchemaObjectName> Objects)? RaisedWithCalls(TSqlStatement statement) =>
        SystemProcedureNames.MayRaiseEvent(statement) ? null : Raised(statement);

    private static (DdlEvents, IReadOnlyList<SchemaObjectName>) None => (DdlEvents.None, []);

    private static (DdlEvents, IReadOnlyList<SchemaObjectName>) Of(DdlEvents events, params IReadOnlyList<SchemaObjectName> objects)
    {
        List<SchemaObjectName> permanent = [.. objects.Where(Binder.IsPermanent)];
        return permanent.Count == 0 ? None : (events, permanent);
    }
}
