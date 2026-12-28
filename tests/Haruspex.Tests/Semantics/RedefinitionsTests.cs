using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Semantics;

/// <summary>The words a redefinition's reason gives its statement, which reach the IR's details: the statement as T-SQL writes it.</summary>
public class RedefinitionsTests
{
    private static readonly Dictionary<RedefiningStatement, string> Words = new()
    {
        [RedefiningStatement.AlterTable] = "ALTER TABLE",
        [RedefiningStatement.DropTable] = "DROP TABLE",
        [RedefiningStatement.AlterProcedure] = "ALTER PROCEDURE",
        [RedefiningStatement.DropProcedure] = "DROP PROCEDURE",
        [RedefiningStatement.AlterFunction] = "ALTER FUNCTION",
        [RedefiningStatement.DropFunction] = "DROP FUNCTION",
        [RedefiningStatement.CreateView] = "CREATE VIEW",
        [RedefiningStatement.AlterView] = "ALTER VIEW",
        [RedefiningStatement.CreateOrAlterView] = "CREATE OR ALTER VIEW",
        [RedefiningStatement.DropView] = "DROP VIEW",
        [RedefiningStatement.CreateTable] = "CREATE TABLE",
        [RedefiningStatement.SelectInto] = "SELECT … INTO",
        [RedefiningStatement.CreateProcedure] = "CREATE PROCEDURE",
        [RedefiningStatement.CreateOrAlterProcedure] = "CREATE OR ALTER PROCEDURE",
        [RedefiningStatement.CreateFunction] = "CREATE FUNCTION",
        [RedefiningStatement.CreateOrAlterFunction] = "CREATE OR ALTER FUNCTION",
        [RedefiningStatement.UnreadScript] = "a deployment script that can't be read",
        [RedefiningStatement.UnreadString] = "a string that can't be read",
        [RedefiningStatement.DropSynonym] = "DROP SYNONYM",
        [RedefiningStatement.OtherSpelling] = "a statement that may make it again by another spelling of its name",
        [RedefiningStatement.Rename] = "sp_rename",
        [RedefiningStatement.Transfer] = "ALTER SCHEMA … TRANSFER",
        [RedefiningStatement.ChangeOwner] = "sp_changeobjectowner",
        [RedefiningStatement.Transaction] = "BEGIN TRANSACTION",
    };

    public static TheoryData<RedefiningStatement> Statements { get; } = [.. Enum.GetValues<RedefiningStatement>()];

    [Theory]
    [MemberData(nameof(Statements))]
    public void Each_statement_is_named_as_t_sql_writes_it(RedefiningStatement statement) =>
        Assert.Equal(Words[statement], Redefinitions.Statement(statement));
}
