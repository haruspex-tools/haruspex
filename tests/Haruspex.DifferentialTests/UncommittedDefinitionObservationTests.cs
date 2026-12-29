using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a script leaves of a definition it makes in a transaction: the definition where it commits, and what stood before it, or nothing, where the connection ends first
/// (decision 0264). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class UncommittedDefinitionObservationTests(SqlServerFixture server)
{
    private const string Collection = "CREATE XML SCHEMA COLLECTION dbo.x AS N'<xsd:schema xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><xsd:element name=\"r\" type=\"xsd:int\"/></xsd:schema>';";
    private const string OfModule = "SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.x'));";

    private static async Task RunAsync(ScratchDatabase scratch, string script, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Separator().Split(script))
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(token);
        }
    }

    private static async Task<object?> ScalarAsync(ScratchDatabase scratch, string query, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command(query);
        var value = await command.ExecuteScalarAsync(token);
        return value is DBNull ? null : value;
    }

    /// <summary>What a query gives after each script that runs once the first has, in a database of its own.</summary>
    private async Task<object?> AfterAsync(string before, string script, string query)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        if (before.Length > 0)
            await RunAsync(scratch, before, token);
        await RunAsync(scratch, script, token);
        return await ScalarAsync(scratch, query, token);
    }

    private const string RolledBack = "BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;\nGO\n";

    /// <summary>What each script leaves of <c>dbo.X</c> and <c>dbo.x</c> where case counts: the names there are, and where both are, <c>dbo.x</c> as its own statement made it.</summary>
    [Theory]
    [InlineData("", RolledBack + "CREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;", "CREATE VIEW dbo.X AS SELECT 0 AS a;", "X x")]
    [InlineData("CREATE VIEW dbo.X AS SELECT 0 AS a;", RolledBack + "CREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;", "DROP VIEW dbo.X;", "X x")]
    [InlineData("CREATE VIEW dbo.X AS SELECT 0 AS a;", RolledBack + "CREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER VIEW dbo.X AS SELECT 2 AS a;", "DROP VIEW IF EXISTS dbo.x;", "X x")]
    [InlineData("", RolledBack + "CREATE VIEW dbo.x AS SELECT 1 AS a;\nGO\nDROP VIEW IF EXISTS dbo.X;\nGO\nCREATE VIEW dbo.X AS SELECT 2 AS a;", "CREATE VIEW dbo.X AS SELECT 0 AS a;", "X x")]
    [InlineData("CREATE PROCEDURE dbo.X AS SELECT 9 AS a;", "+\nGO\nCREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.X AS SELECT 2 AS a;", "ALTER PROCEDURE dbo.X AS SELECT 0 AS a;", "X x")]
    [InlineData("", RolledBack + "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;", "CREATE PROCEDURE dbo.X AS SELECT 0 AS a;", "x")]
    [InlineData("", RolledBack + "CREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;", "CREATE PROCEDURE dbo.X AS SELECT 0 AS a;", "x")]
    [InlineData("", RolledBack + "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nDROP PROCEDURE IF EXISTS dbo.x;\nGO\nCREATE PROCEDURE dbo.X AS SELECT 2 AS a;", "CREATE PROCEDURE dbo.X AS SELECT 0 AS a;", "X")]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 9 AS a;", RolledBack + "ALTER PROCEDURE dbo.x AS SELECT 1 AS a;", "CREATE PROCEDURE dbo.X AS SELECT 0 AS a;", "x")]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 9 AS a;", RolledBack + "ALTER PROCEDURE dbo.x AS SELECT 1 AS a;\nGO\nCREATE OR ALTER PROCEDURE dbo.X AS SELECT 2 AS a;", "CREATE PROCEDURE dbo.X AS SELECT 0 AS a;", "X x")]
    public async Task A_name_in_another_case_than_one_rolled_back_is_one_object_or_two_with_no_error_where_case_counts(string before, string script, string first, string left)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CS_AS");
        if (before.Length > 0)
            await RunAsync(scratch, before, token);
        await RunAsync(scratch, script.Replace("+", first, StringComparison.Ordinal), token);

        Assert.Equal(left, await ScalarAsync(scratch, "SELECT STRING_AGG(name, ' ') WITHIN GROUP (ORDER BY ASCII(name)) FROM sys.objects WHERE name IN ('x', 'X');", token));
        if (left == "X x")
            Assert.Equal("1", Regex.Match((string)(await ScalarAsync(scratch, "SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.x'));", token))!, "SELECT ([0-9])").Groups[1].Value);
    }

    [Theory]
    [InlineData("", "CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", OfModule)]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "ALTER PROCEDURE dbo.x AS SELECT 2 AS a;", OfModule)]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "CREATE OR ALTER PROCEDURE dbo.x AS SELECT 2 AS a;", OfModule)]
    [InlineData("CREATE PROCEDURE dbo.x AS SELECT 1 AS a;", "DROP PROCEDURE dbo.x;\nGO\nCREATE PROCEDURE dbo.x AS SELECT 2 AS a;", OfModule)]
    [InlineData("CREATE FUNCTION dbo.x() RETURNS int AS BEGIN RETURN 1; END;", "ALTER FUNCTION dbo.x() RETURNS date AS BEGIN RETURN GETDATE(); END;", OfModule)]
    [InlineData("CREATE FUNCTION dbo.x() RETURNS int AS BEGIN RETURN 1; END;", "DROP FUNCTION dbo.x;\nGO\nCREATE FUNCTION dbo.x() RETURNS date AS BEGIN RETURN GETDATE(); END;", OfModule)]
    [InlineData("CREATE VIEW dbo.x AS SELECT 1 AS a;", "ALTER VIEW dbo.x AS SELECT N'x' AS a;", OfModule)]
    [InlineData("CREATE VIEW dbo.x AS SELECT 1 AS a;", "DROP VIEW dbo.x;\nGO\nCREATE VIEW dbo.x AS SELECT N'x' AS a;", OfModule)]
    [InlineData("", "CREATE TABLE dbo.x (a int NOT NULL);", "SELECT OBJECT_ID('dbo.x');")]
    [InlineData("", "CREATE SEQUENCE dbo.x AS int;", "SELECT OBJECT_ID('dbo.x');")]
    [InlineData("CREATE SYNONYM dbo.x FOR dbo.first;", "DROP SYNONYM dbo.x; CREATE SYNONYM dbo.x FOR dbo.other;", "SELECT base_object_name FROM sys.synonyms WHERE name = 'x';")]
    [InlineData("", "CREATE TYPE dbo.x FROM int NOT NULL;", "SELECT name FROM sys.types WHERE name = 'x';")]
    [InlineData("", "CREATE TYPE dbo.x AS TABLE (a int NOT NULL);", "SELECT name FROM sys.types WHERE name = 'x';")]
    [InlineData("", Collection, "SELECT name FROM sys.xml_schema_collections WHERE name = 'x';")]
    public async Task A_definition_left_open_or_rolled_back_leaves_what_stood_before_it(string before, string change, string query)
    {
        var stood = await AfterAsync(before, "SELECT 1;", query);
        var stands = await AfterAsync(before, change, query);

        Assert.NotNull(stands);
        Assert.NotEqual(stood, stands);
        Assert.Equal(stood, await AfterAsync(before, $"BEGIN TRAN;\nGO\n{change}", query));
        Assert.Equal(stood, await AfterAsync(before, $"BEGIN TRAN;\nGO\n{change}\nGO\nROLLBACK;", query));
        if (stands is not int)
            Assert.Equal(stands, await AfterAsync(before, $"BEGIN TRAN;\nGO\n{change}\nGO\nCOMMIT;", query));
        else
            Assert.NotNull(await AfterAsync(before, $"BEGIN TRAN;\nGO\n{change}\nGO\nCOMMIT;", query));
    }

    /// <summary>Whether the <c>ALTER</c> at <c>+</c> stands once its session has ended.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC sp_addextendedproperty N'MS_Description', N'Reads.', N'SCHEMA', N'dbo', N'PROCEDURE', N'p';\nGO\nCOMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nDECLARE @ok bit = 0; IF @ok = 1 COMMIT;", false)]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nCOMMIT;", false)]
    [InlineData("BEGIN TRAN; SAVE TRAN s;\nGO\n+\nGO\nROLLBACK TRAN s; COMMIT;", false)]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON;\nGO\n+", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF 1 = 1 RETURN; COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\nBEGIN TRAN;\nGO\n+\nGO\nCOMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF @@ERROR <> 0 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() = -1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() <> 1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('again', 16, 1); END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; IF @i = 2 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; END SET @i -= 1; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 0; again: IF XACT_STATE() = -1 ROLLBACK; IF @i = 0 BEGIN SET @i = 1; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO again; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 3; a: IF XACT_STATE() = -1 ROLLBACK; b: SET @i -= 1; IF @i = 0 GOTO a; IF @i > 0 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO b; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; BEGIN GOTO done; END END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nWHILE 1 = 1 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH BREAK; END CATCH; END IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;'); IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF 1 = 0 PRINT 'none'; GOTO done; END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = -1 ROLLBACK; BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; SET @i -= 1; END BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("EXEC dbo.leave_open;\nGO\n+", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;\nGO\nALTER PROCEDURE dbo.p AS SELECT 2 AS a;", true)]
    public async Task An_alter_stands_where_its_transaction_is_committed(string script, bool stands)
    {
        const string alter = "ALTER PROCEDURE dbo.p AS SELECT 2 AS a;";
        const string before = "CREATE PROCEDURE dbo.p AS SELECT 1 AS a;\nGO\nCREATE TABLE dbo.t (a int);\nGO\nCREATE PROCEDURE dbo.leave_open AS BEGIN SET IMPLICIT_TRANSACTIONS ON; SELECT a FROM dbo.t; END;";

        var definition = await AfterAsync(before, script.Replace("+", alter, StringComparison.Ordinal), "SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.p'));");

        Assert.Equal(stands, Assert.IsType<string>(definition).Contains("SELECT 2", StringComparison.Ordinal));
    }

    /// <summary>A name without a schema finds <c>dbo</c>'s object where the module's own schema has one only in a transaction that is rolled back.</summary>
    [Theory]
    [InlineData("COMMIT;", "nvarchar")]
    [InlineData("ROLLBACK;", "int")]
    [InlineData("SELECT 1;", "int")]
    public async Task A_name_finds_dbos_object_where_the_nearer_one_is_rolled_back(string end, string type)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await RunAsync(scratch, "CREATE SCHEMA arch;\nGO\nCREATE TABLE dbo.t (a int NOT NULL);", token);
        await RunAsync(scratch, $"BEGIN TRAN;\nGO\nCREATE TABLE arch.t (a nvarchar(9) NULL);\nGO\n{end}", token);
        await RunAsync(scratch, "CREATE PROCEDURE arch.q AS SELECT a FROM t;", token);

        var found = await ScalarAsync(scratch, "SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(N'EXEC arch.q', NULL, 0);", token);
        Assert.StartsWith(type, Assert.IsType<string>(found), StringComparison.Ordinal);
    }

    /// <summary>A caller without <c>UNMASK</c> reads the mask's value, which the column's <c>CHECK</c> doesn't allow, where the drop of the mask is rolled back.</summary>
    [Theory]
    [InlineData("ALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;", "red")]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;\nGO\nCOMMIT;", "red")]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;", "xxxx")]
    [InlineData("BEGIN TRAN;\nGO\nALTER TABLE dbo.m ALTER COLUMN a DROP MASKED;\nGO\nROLLBACK;", "xxxx")]
    public async Task A_mask_whose_drop_is_rolled_back_still_masks(string script, string read)
    {
        const string before = "CREATE TABLE dbo.m (a varchar(20) MASKED WITH (FUNCTION = 'default()') NOT NULL CHECK (a IN ('red', 'blue')));\nGO\nINSERT INTO dbo.m VALUES ('red');\nGO\nCREATE USER viewer WITHOUT LOGIN;\nGO\nGRANT SELECT ON dbo.m TO viewer;";

        Assert.Equal(read, await AfterAsync(before, script, "EXECUTE AS USER = 'viewer'; SELECT a FROM dbo.m; REVERT;"));
    }

    [GeneratedRegex("\nGO\n")]
    private static partial Regex Separator();
}
