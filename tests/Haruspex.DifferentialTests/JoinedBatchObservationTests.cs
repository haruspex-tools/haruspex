using System.Data.Common;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What the server makes of batches that a client joins at a <c>GO;</c>, which sqlcmd and SqlPackage send on as text
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>). sqlcmd can't run here, so each test sends the joined text. That the clients do so was
/// observed on 27 Dec 2026 with the ODBC sqlcmd 18.7.1, the Go sqlcmd and SqlPackage 170.5.96.
/// </summary>
public class JoinedBatchObservationTests(SqlServerFixture server)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string Setup = "CREATE TABLE dbo.gadget (id int NOT NULL); INSERT dbo.gadget VALUES (7); CREATE TABLE dbo.k (id int); EXEC ('CREATE PROCEDURE dbo.h @a nvarchar(9) = N''none'' AS SELECT @a AS a');";
    private const string P = "CREATE PROCEDURE dbo.p AS ";
    private const string Reads = P + "SELECT id FROM dbo.gadget";

    /// <summary>The errors <paramref name="joined"/> raises, sent as one batch, and what <c>dbo.p</c> then returns, after its own errors.</summary>
    private async Task<(string Errors, string Returned)> Run(string joined, string query = "EXEC dbo.p;")
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Setup, Token);
        await using var session = await scratch.OpenAsync(Token);
        var sent = await Read(session, joined);
        await using var later = await scratch.OpenAsync(Token);
        var returned = await Read(later, query);
        return (string.Join(",", sent.Messages), string.Join("|", [.. returned.Messages.Select(m => $"{m}"), .. returned.Sets]));
    }

    private static async Task<CallOutcome> Read(DbConnection connection, string batch)
    {
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = (SqlCommand)connection.CreateCommand();
        command.CommandText = batch;
#pragma warning restore CA2100
        return await ObservedCall.Read(command, errorsAsMessages: true, Token);
    }

    [Theory]
    [InlineData(Reads + "\nGO;\nSELECT 2 AS two", "id: 7|two: 2")]
    [InlineData(P + "EXEC dbo.h\nGO;", "a: GO")]
    [InlineData(P + "SELECT 1\nGO;", "GO: 1")]
    [InlineData(Reads + ";\n\nSELECT 2 AS two", "id: 7|two: 2")]
    public async Task A_joined_batch_that_parses_may_make_another_procedure(string joined, string returned) => Assert.Equal(("", returned), await Run(joined));

    [Fact]
    public async Task A_transaction_rolled_back_by_the_name_is_not_there() =>
        Assert.StartsWith("6401", (await Run(P + "BEGIN TRAN; ROLLBACK TRAN\nGO;")).Returned, StringComparison.Ordinal);

    [Theory]
    [InlineData(Reads + "\nGO;", "id: 7")]
    [InlineData(P + "BEGIN TRAN; SELECT id FROM dbo.gadget; COMMIT TRAN\nGO;", "id: 7")]
    [InlineData(P + "INSERT dbo.k SELECT 1\nGO;", "")]
    public async Task An_alias_a_committed_transaction_s_name_and_an_inserted_column_s_change_nothing(string joined, string returned) => Assert.Equal(("", returned), await Run(joined));

    [Theory]
    [InlineData(P + "SELECT id FROM dbo.gadget; RETURN\nGO;", "207")]
    [InlineData(P + "SELECT id FROM dbo.gadget; RETURN\nGO;\nSELECT 2 AS two", "207")]
    [InlineData(P + "BEGIN SELECT id FROM dbo.gadget END\nGO;\nSELECT 2 AS two", "102,102")]
    [InlineData(Reads + " WHERE id = 7\nGO;", "102")]
    public async Task A_joined_batch_with_no_place_for_a_name_makes_nothing(string joined, string error)
    {
        var (errors, returned) = await Run(joined);

        Assert.Equal((error, "2812"), (errors, returned));
    }

    [Theory]
    [InlineData("GO;\nALTER TABLE dbo.k ADD b int", "2812")]
    [InlineData("SELECT id FROM dbo.gadget\nGO;\nALTER TABLE dbo.k ADD b int", "")]
    [InlineData("SELECT 1\nGO;\nALTER TABLE dbo.k ADD b int", "")]
    public async Task What_follows_in_a_joined_batch_that_defines_no_module_runs_as_it_would_alone(string joined, string errors) =>
        Assert.Equal((errors, "name: b"), await Run(joined, "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.k') AND name = N'b';"));

    [Theory]
    [InlineData("IF 1 = 1 RETURN;\n\nALTER TABLE dbo.k ADD b int", "")]
    [InlineData("IF 1 = 1 GOTO done; SELECT id FROM dbo.gadget\nGO;\nALTER TABLE dbo.k ADD b int;\ndone:", "")]
    [InlineData("IF 1 = 1 THROW 50000, 'x', 1; SELECT id FROM dbo.gadget\nGO;\nALTER TABLE dbo.k ADD b int", "50000")]
    public async Task What_a_return_a_goto_or_a_throw_skips_in_a_joined_batch_does_not_run(string joined, string errors) =>
        Assert.Equal((errors, "name: "), await Run(joined, "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.k') AND name = N'b';"));

    /// <summary>
    /// haruspex takes a joined batch that ScriptDom refuses for one the server refuses. The other way round, where ScriptDom takes what the server doesn't, costs a refusal only.
    /// </summary>
    [Fact]
    public async Task The_server_takes_no_joined_batch_that_ScriptDom_refuses()
    {
        string[] endings =
        [
            "SELECT id FROM dbo.gadget", "SELECT id FROM dbo.gadget AS g", "SELECT id FROM dbo.gadget WHERE id = 1", "SELECT id FROM dbo.gadget ORDER BY id", "SELECT id FROM dbo.gadget GROUP BY id",
            "SELECT id FROM dbo.gadget FOR JSON PATH", "SELECT id FROM dbo.gadget WITH (NOLOCK)", "SELECT id FROM dbo.gadget OPTION (RECOMPILE)", "SELECT 1", "SELECT 1 AS a", "SELECT a = 1", "SELECT *",
            "SELECT value FROM STRING_SPLIT('a', ',')", "SELECT * FROM (VALUES (1)) AS v(a)", "SELECT 1 UNION ALL SELECT id FROM dbo.gadget", "INSERT dbo.k VALUES (1)", "INSERT dbo.k SELECT 1", "INSERT dbo.k DEFAULT VALUES",
            "INSERT dbo.k EXEC dbo.h", "UPDATE dbo.k SET id = 1", "UPDATE dbo.k SET id = 1 FROM dbo.k", "DELETE dbo.k", "DELETE FROM dbo.k", "TRUNCATE TABLE dbo.k", "EXEC dbo.h", "EXEC dbo.h 1", "EXEC dbo.h @a = 1",
            "EXEC ('x')", "RETURN", "RETURN 0", "RETURN (0)", "THROW", "THROW 50000, 'x', 1", "RAISERROR('x', 1, 1)", "PRINT 'x'", "BEGIN SELECT 1 END", "BEGIN TRY SELECT 1 END TRY BEGIN CATCH THROW; END CATCH",
            "IF 1 = 1 SELECT 1", "WHILE 1 = 0 BREAK", "BEGIN TRAN", "BEGIN TRAN a", "COMMIT", "COMMIT TRAN", "ROLLBACK", "ROLLBACK TRAN", "SAVE TRAN a", "DECLARE @x int", "DECLARE @x int = 1", "DECLARE @x TABLE (a int)",
            "DECLARE c CURSOR FOR SELECT id FROM dbo.gadget", "OPEN c", "CLOSE c", "DEALLOCATE c", "FETCH NEXT FROM c", "SET NOCOUNT ON", "SET ROWCOUNT 0", "SET TRANSACTION ISOLATION LEVEL SNAPSHOT", "USE master",
            "CREATE TABLE dbo.a (b int)", "CREATE TABLE dbo.a (b int) ON [PRIMARY]", "CREATE INDEX i ON dbo.k (id)", "CREATE INDEX i ON dbo.k (id) WHERE id = 1", "CREATE TYPE dbo.a FROM int", "CREATE TYPE dbo.a FROM int NOT NULL",
            "CREATE SYNONYM dbo.a FOR dbo.b", "CREATE SEQUENCE dbo.a", "CREATE SCHEMA a", "CREATE SCHEMA a AUTHORIZATION dbo", "CREATE ROLE a", "CREATE USER a WITHOUT LOGIN", "DROP TABLE dbo.a", "DROP PROCEDURE dbo.a",
            "ALTER TABLE dbo.k ADD a int", "ALTER TABLE dbo.k ADD a int NOT NULL", "ALTER TABLE dbo.k ADD a dbo.t", "ALTER TABLE dbo.k ALTER COLUMN id bigint", "ALTER TABLE dbo.k DROP COLUMN id", "ALTER TABLE dbo.k CHECK CONSTRAINT ALL",
            "ALTER TABLE dbo.k ADD CONSTRAINT c DEFAULT 1 FOR id", "ALTER TABLE dbo.k ADD CONSTRAINT c PRIMARY KEY (id)", "ALTER TABLE dbo.k ADD CONSTRAINT c FOREIGN KEY (id) REFERENCES dbo.gadget", "ALTER ROLE a ADD MEMBER b",
            "GRANT SELECT ON dbo.k TO a", "GRANT EXECUTE TO PUBLIC", "DENY SELECT ON dbo.k TO a", "REVOKE SELECT ON dbo.k FROM a", "ALTER INDEX ALL ON dbo.k REBUILD", "ALTER DATABASE CURRENT SET RECOVERY SIMPLE",
        ];
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("SELECT 1;", Token);
        await using var session = await scratch.OpenAsync(Token);
        await Read(session, "SET PARSEONLY ON;");
        var taken = 0;
        foreach (var ending in endings)
        {
            string[] texts = [$"{ending}\nGO;", $"{ending}\nGO;\nSELECT 2 AS two", $"CREATE PROCEDURE dbo.p AS {ending}\nGO;", $"CREATE PROCEDURE dbo.p AS {ending}\nGO;\nSELECT 2 AS two"];
            foreach (var text in texts)
            {
                if ((await Read(session, text)).Messages.Any())
                    continue;
                taken++;
                new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(text.Replace("GO;", "G_;", StringComparison.Ordinal)), out var errors);
                Assert.True(errors.Count == 0, $"The server takes what ScriptDom refuses: {text}");
            }
        }

        Assert.InRange(taken, 40, 200);
    }
}
