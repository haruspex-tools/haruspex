using System.Data.Common;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What the README's "What it assumes" and "Known gaps" say SQL Server does: for each thing haruspex assumes, or doesn't yet
/// take into account, the value or the rows a claim would refuse. Nothing here is a claim of haruspex's; each case shows why one can be wrong.
/// Observed on SQL Server 2025 RTM-CU10. An option a definition keeps from its creation is in <c>ExecObservationTests.Definitions.cs</c>, and
/// a constraint left untrusted in <c>CheckConstraintObservationTests</c>.
/// </summary>
public partial class GuaranteeObservationTests(SqlServerFixture server)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Runs <paramref name="batch"/> on a session, and gives what it returned, as <see cref="ObservedCall"/> writes it.</summary>
    private static async Task<string> Read(DbConnection connection, string batch)
    {
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = (SqlCommand)connection.CreateCommand();
        command.CommandText = batch;
#pragma warning restore CA2100
        return (await ObservedCall.Read(command, errorsAsMessages: false, Token)).ToString();
    }

    /// <summary>
    /// Starts <paramref name="batch"/> in a session of its own, which is closed when the batch ends, and gives the session and what the batch will return.
    /// </summary>
    private static async Task<(short Session, Task<string> Returned)> Start(ScratchDatabase scratch, string batch)
    {
        var connection = await scratch.OpenAsync(Token);
        return (await ScratchDatabase.SessionOfAsync(connection, Token), Finish());

        async Task<string> Finish()
        {
            await using (connection)
                return await Read(connection, batch);
        }
    }

    private async Task<string> Run(string[] setup, string call) => (await ObservedCall.Run(server, setup, call)).ToString();

    // ---- how the definitions were created, and the database's settings -----------------------------------------------

    [Fact]
    public async Task A_table_created_without_its_schema_is_in_the_default_schema_of_who_creates_it()
    {
        string[] setup =
        [
            "CREATE SCHEMA obs_yard;",
            "CREATE USER obs_mason WITHOUT LOGIN WITH DEFAULT_SCHEMA = obs_yard; GRANT CREATE TABLE TO obs_mason; GRANT ALTER ON SCHEMA::obs_yard TO obs_mason;",
            "EXECUTE AS USER = 'obs_mason'; CREATE TABLE obs_brick (id int NOT NULL); REVERT; CREATE TABLE obs_tile (id int NOT NULL);",
        ];

        Assert.Equal(
            "name,schema_name: obs_brick,obs_yard;obs_tile,dbo",
            await Run(setup, "SELECT name, SCHEMA_NAME(schema_id) AS schema_name FROM sys.tables WHERE name IN ('obs_brick', 'obs_tile') ORDER BY name;"));
    }

    [Theory]
    [InlineData("SQL_Latin1_General_CP1_CI_AS", "547")]
    [InlineData("Latin1_General_100_CI_AI", "grade: lów")]
    public async Task A_column_without_a_collation_has_its_check_judged_by_the_database_s(string collation, string stored)
    {
        await using var scratch = await server.ScratchAsync(collation);
        await scratch.ExecuteAsync("CREATE TABLE dbo.weight (grade varchar(10) NOT NULL CHECK (grade IN ('low', 'high')));", Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Contains(stored, await Read(session, "INSERT dbo.weight VALUES ('lów'); SELECT grade FROM dbo.weight;"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Names_compare_by_the_catalog_collation_where_the_database_was_created_with_one()
    {
        // The data's collation tells Code from code, and the catalog's doesn't: the subquery's Code is the column of its own table.
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CS_AS", "SQL_Latin1_General_CP1_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.bin (code int NOT NULL); CREATE TABLE dbo.shelf (Code varchar(20) NOT NULL); INSERT dbo.bin VALUES (7); INSERT dbo.shelf VALUES ('x');", Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal("found: 7", await Read(session, "SELECT (SELECT TOP (1) Code FROM dbo.bin) AS found FROM dbo.shelf;"));
        Assert.Equal(
            "collation_name,catalog_collation_type_desc: Latin1_General_100_CS_AS,SQL_Latin1_General_CP1_CI_AS",
            await Read(session, "SELECT collation_name, catalog_collation_type_desc FROM sys.databases WHERE name = DB_NAME();"));
    }

    // ---- the caller's session ----------------------------------------------------------------------------------------

    // TEXTSIZE counts bytes, so nvarchar text is cut after half as many characters.
    [Theory]
    [InlineData("SET TEXTSIZE 10;", "SET TEXTSIZE -1;", "note,doc: a long not,[{\"n\" | n: 1")]
    [InlineData("SET FMTONLY ON;", "SET FMTONLY OFF;", "note,doc:  | n: ")]
    [InlineData("SET NOEXEC ON;", "SET NOEXEC OFF;", "")]
    [InlineData("", "", "note,doc: a long note,[{\"n\":1,\"text\":\"longer than ten\"}] | n: 1")]
    public async Task A_caller_s_option_cuts_long_values_or_leaves_out_every_row(string before, string after, string returned)
    {
        string[] setup =
        [
            """
            CREATE PROCEDURE dbo.obs_note AS SET NOCOUNT ON;
            SELECT CAST('a long note' AS varchar(max)) AS note, (SELECT 1 AS n, 'longer than ten' AS text FOR JSON PATH) AS doc;
            SELECT 1 AS n;
            """,
        ];

        Assert.Equal(returned, await Run(setup, $"{before} EXEC dbo.obs_note; {after}"));
    }

    [Fact]
    public async Task A_caller_that_asks_for_each_statement_s_plan_is_sent_it_as_another_result_set()
    {
        var outcome = await ObservedCall.Run(server, ["CREATE PROCEDURE dbo.obs_two AS SET NOCOUNT ON; SELECT v.n FROM (VALUES (1), (2)) AS v (n);", "SET STATISTICS XML ON;"], "EXEC dbo.obs_two; SET STATISTICS XML OFF;");

        Assert.Null(outcome.Error);
        Assert.Equal("n: 1;2", outcome.Sets[0]);
        Assert.Contains("ShowPlanXML", outcome.Sets[1], StringComparison.Ordinal);
    }

    // ---- JSON that doesn't parse -------------------------------------------------------------------------------------

    [Fact]
    public async Task For_json_without_its_array_wrapper_over_two_rows_is_two_objects_and_a_comma()
    {
        var outcome = await ObservedCall.Run(server, ["CREATE PROCEDURE dbo.obs_two AS SET NOCOUNT ON; SELECT v.n FROM (VALUES (1), (2)) AS v (n) FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"], "EXEC dbo.obs_two;");

        Assert.EndsWith("""{"n":1},{"n":2}""", Assert.Single(outcome.Sets), StringComparison.Ordinal);
    }

    [Fact]
    public async Task For_json_cut_short_by_an_error_in_try_arrives_as_the_text_written_before_it_and_the_call_succeeds()
    {
        const string table = "CREATE TABLE dbo.obs_share (id int NOT NULL PRIMARY KEY, divisor int NOT NULL, name char(60) NOT NULL); INSERT dbo.obs_share SELECT value, IIF(value = 60, 0, 1), REPLICATE('n', 60) FROM GENERATE_SERIES(1, 80);";
        static string Procedure(string caught) => $"CREATE PROCEDURE dbo.obs_shares AS SET NOCOUNT ON; BEGIN TRY SELECT s.id, s.name, 100 / s.divisor AS share FROM dbo.obs_share AS s ORDER BY s.id FOR JSON PATH; END TRY BEGIN CATCH {caught} END CATCH";

        var swallowed = await ObservedCall.Run(server, [table, Procedure("PRINT 'failed';")], "EXEC dbo.obs_shares;");
        Assert.Null(swallowed.Error);
        var set = Assert.Single(swallowed.Sets);
        Assert.Contains("""[{"id":1,""", set, StringComparison.Ordinal);
        Assert.False(set.EndsWith(']'), set[^80..]);

        // Thrown again, the error reaches the caller.
        Assert.Equal(8134, (await ObservedCall.Run(server, [table, Procedure("THROW;")], "EXEC dbo.obs_shares;")).Error);
    }

    // ---- rows a constraint didn't judge ------------------------------------------------------------------------------

    private const string Accounts = """
        CREATE TABLE dbo.account (id int NOT NULL PRIMARY KEY, state varchar(10) NOT NULL, qty int NOT NULL, code varchar(5) NOT NULL,
            since datetime2 GENERATED ALWAYS AS ROW START NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (since, until))
            WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.account_was));
        """;

    /// <summary>A database whose <c>dbo.account</c> has a history row that breaks both its checks, which are trusted, and shares a unique key.</summary>
    private async Task<ScratchDatabase> WithHistory()
    {
        var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Accounts, Token);
        await scratch.ExecuteAsync("INSERT dbo.account (id, state, qty, code) VALUES (1, 'legacy', 99, 'a'), (2, 'open', 1, 'a');", Token);
        await scratch.ExecuteAsync("WAITFOR DELAY '00:00:00.1'; UPDATE dbo.account SET state = 'shut', qty = 3, code = 'b' WHERE id = 1;", Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.account WITH CHECK ADD CHECK (state IN ('open', 'shut')), CHECK (qty BETWEEN 1 AND 5), UNIQUE (code);", Token);
        return scratch;
    }

    [Theory]
    [InlineData("AS OF @then", "id,state,qty: 1,legacy,99;2,open,1")]
    [InlineData("ALL", "id,state,qty: 1,legacy,99;2,open,1")]
    [InlineData("BETWEEN '2000-01-01' AND @then", "id,state,qty: 1,legacy,99;2,open,1")]
    [InlineData("FROM '2000-01-01' TO '9999-12-31'", "id,state,qty: 1,legacy,99;2,open,1")]
    [InlineData("CONTAINED IN ('2000-01-01', '9999-12-31')", "id,state,qty: 1,legacy,99")]
    public async Task A_history_row_may_break_a_trusted_check_and_share_a_unique_key(string form, string rows)
    {
        await using var scratch = await WithHistory();
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal("untrusted: 0", await Read(session, "SELECT COUNT(*) AS untrusted FROM sys.check_constraints WHERE is_not_trusted = 1;"));
        Assert.Equal(rows, await Read(session, $"DECLARE @then datetime2 = (SELECT MIN(since) FROM dbo.account_was); SELECT id, state, qty FROM dbo.account FOR SYSTEM_TIME {form} WHERE code = 'a' ORDER BY id;"));
    }

    [Fact]
    public async Task For_system_time_reaches_every_table_under_a_view_and_not_a_scalar_functions()
    {
        await using var scratch = await WithHistory();
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.qty_of (@id int) RETURNS int AS BEGIN RETURN (SELECT qty FROM dbo.account WHERE id = @id); END", Token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.plain AS SELECT id, qty, dbo.qty_of(id) AS now FROM dbo.account;", Token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.nested AS SELECT id, qty, now FROM dbo.plain;", Token);
        await using var session = await scratch.OpenAsync(Token);
        // Not tried here: a view over an inline function, for which the server may read the old row, the current one or both, or end the session with an error of its own.
        foreach (var view in new[] { "plain", "nested" })
            Assert.Equal("qty,now: 99,3", await Read(session, $"DECLARE @then datetime2 = (SELECT MIN(since) FROM dbo.account_was); SELECT qty, now FROM dbo.{view} FOR SYSTEM_TIME AS OF @then WHERE id = 1;"));

        // A lookup by a whole key in the view's select list gives an object for each version; the same lookup in a function gives the row of now.
        const string lookup = "(SELECT a.qty FROM dbo.account AS a WHERE a.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";
        await scratch.ExecuteAsync($"CREATE FUNCTION dbo.object_of () RETURNS nvarchar(max) AS BEGIN RETURN {lookup}; END", Token);
        await scratch.ExecuteAsync($"CREATE VIEW dbo.looked AS SELECT id, {lookup} AS held, dbo.object_of() AS called FROM dbo.account;", Token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.looked_again AS SELECT id, held, called FROM dbo.looked;", Token);
        foreach (var view in new[] { "looked", "looked_again" })
        {
            const string counts = "SELECT DISTINCT LEN(held) - LEN(REPLACE(held, '{', '')) AS held, LEN(called) - LEN(REPLACE(called, '{', '')) AS called FROM dbo.";
            Assert.Equal("held,called: 1,1", await Read(session, $"{counts}{view};"));
            Assert.Equal("held,called: 2,1", await Read(session, $"{counts}{view} FOR SYSTEM_TIME ALL;"));
            Assert.Equal("held,called: 2,1", await Read(session, $"{counts}{view} FOR SYSTEM_TIME ALL AS v WITH (NOLOCK);"));
        }
    }

    [Fact]
    public async Task A_row_read_as_of_a_time_by_its_primary_key_can_be_returned_twice()
    {
        // The read finds row 11 in the table, and waits in the history for the version of row 10 that the writer has yet to commit. Row 11 moves there meanwhile.
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Accounts, Token);
        await scratch.ExecuteAsync("INSERT dbo.account (id, state, qty, code) VALUES (10, 'open', 1, 'a');", Token);
        await scratch.ExecuteAsync("WAITFOR DELAY '00:00:00.1'; INSERT dbo.account (id, state, qty, code) VALUES (11, 'open', 1, 'b');", Token);
        await scratch.ExecuteAsync("WAITFOR DELAY '00:00:00.1'; CREATE TABLE dbo.at (moment datetime2 NOT NULL); INSERT dbo.at VALUES (SYSUTCDATETIME()); WAITFOR DELAY '00:00:00.1';", Token);
        await using var writer = await scratch.OpenAsync(Token);
        await using var watcher = await scratch.OpenAsync(Token);
        await Read(writer, "BEGIN TRAN; UPDATE dbo.account SET qty = 2 WHERE id = 10;");

        var (reading, read) = await Start(scratch, "DECLARE @then datetime2 = (SELECT moment FROM dbo.at); SELECT id, qty FROM dbo.account FOR SYSTEM_TIME AS OF @then WHERE id = 11;");
        await ScratchDatabase.BlockedByAsync(watcher, reading, await ScratchDatabase.SessionOfAsync(writer, Token), read, Token);
        await Read(writer, "UPDATE dbo.account SET qty = 3 WHERE id = 11; COMMIT;");

        Assert.Equal("id,qty: 11,1;11,1", await read);
    }

    [Fact]
    public async Task A_history_row_s_computed_column_and_foreign_key_are_of_its_own_time()
    {
        const string period = "since datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL, PERIOD FOR SYSTEM_TIME (since, until)";
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.shelf (id int NOT NULL PRIMARY KEY); INSERT dbo.shelf VALUES (1), (2);", Token);
        await scratch.ExecuteAsync($"CREATE TABLE dbo.crate (id int NOT NULL PRIMARY KEY, qty int NOT NULL, shelf_id int NOT NULL REFERENCES dbo.shelf (id), {period}, size AS (NULLIF(qty, 9))) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.crate_was));", Token);
        await scratch.ExecuteAsync("INSERT dbo.crate (id, qty, shelf_id) VALUES (1, 9, 1);", Token);
        await scratch.ExecuteAsync("WAITFOR DELAY '00:00:00.1'; UPDATE dbo.crate SET qty = 1, shelf_id = 2; DELETE dbo.shelf WHERE id = 1;", Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.crate SET (SYSTEM_VERSIONING = OFF);", Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.crate DROP COLUMN size; ALTER TABLE dbo.crate ADD size AS (qty + 1);", Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.crate SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.crate_was));", Token);
        await using var session = await scratch.OpenAsync(Token);

        // qty + 1 is never null, and the foreign key is trusted; the old row has NULL, and no shelf.
        Assert.Equal("is_not_trusted: False", await Read(session, "SELECT is_not_trusted FROM sys.foreign_keys;"));
        Assert.Equal("qty,size,shelf: 1,2,2;9,null,null", await Read(session, "SELECT c.qty, c.size, s.id AS shelf FROM dbo.crate FOR SYSTEM_TIME ALL AS c LEFT JOIN dbo.shelf AS s ON s.id = c.shelf_id ORDER BY c.qty;"));
    }

    [Theory]
    [InlineData("ALTER TABLE dbo.account ALTER COLUMN state varchar(5) NOT NULL;", "2628")]
    [InlineData("ALTER TABLE dbo.account ALTER COLUMN qty tinyint NOT NULL;", "220")]
    [InlineData("ALTER TABLE dbo.account ALTER COLUMN note int NOT NULL;", "515")]
    public async Task A_change_that_a_history_row_does_not_fit_is_refused(string change, string error)
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Accounts, Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.account ADD note int NULL;", Token);
        await scratch.ExecuteAsync("INSERT dbo.account (id, state, qty, code) VALUES (1, 'legacy', 999, 'a');", Token);
        await scratch.ExecuteAsync("WAITFOR DELAY '00:00:00.1'; UPDATE dbo.account SET state = 'open', qty = 1, note = 1;", Token);
        await using var session = await scratch.OpenAsync(Token);
        Assert.Contains(error, await Read(session, change), StringComparison.Ordinal);

        // Without versioning the table takes the change, and then can't have its history back.
        await scratch.ExecuteAsync("ALTER TABLE dbo.account SET (SYSTEM_VERSIONING = OFF);", Token);
        await scratch.ExecuteAsync(change, Token);
        Assert.Contains(error == "515" ? "13531" : "13525", await Read(session, "ALTER TABLE dbo.account SET (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.account_was, DATA_CONSISTENCY_CHECK = OFF));"), StringComparison.Ordinal);
    }

    private const string Dirty = "SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;";

    /// <summary>
    /// A database whose <c>dbo.crate</c> has a first <c>CHECK</c> that calls a function, which waits on another session's lock on <c>dbo.gate</c>. That holds a write between
    /// writing the row and judging it by the second <c>CHECK</c>.
    /// </summary>
    private async Task<ScratchDatabase> WithSlowCheck()
    {
        var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.gate (id int NOT NULL PRIMARY KEY); INSERT dbo.gate VALUES (1);", Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.passes(@id int, @qty int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.gate WITH (READCOMMITTEDLOCK) WHERE id = 1); END", Token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.crate (id int NOT NULL PRIMARY KEY, qty int NOT NULL, CONSTRAINT ck_a CHECK (dbo.passes(id, qty) = 1)); ALTER TABLE dbo.crate ADD CONSTRAINT ck_b CHECK (qty BETWEEN 1 AND 5);", Token);
        return scratch;
    }

    [Theory]
    [InlineData("SELECT c.id, c.qty FROM dbo.crate AS c WITH (NOLOCK) WHERE c.id = 2;", "id,qty: 2,77")]
    [InlineData(Dirty + "SELECT c.id, c.qty FROM dbo.crate AS c WHERE c.id = 2;", "id,qty: 2,77")]
    [InlineData(Dirty + "SELECT c.id, c.qty FROM dbo.crate AS c WITH (ROWLOCK) WHERE c.id = 2;", "id,qty: 2,77")]
    [InlineData("SELECT c.id, c.qty FROM dbo.crate AS c WITH (READPAST) WHERE c.id = 2;", "id,qty: ")]
    [InlineData("SELECT v.qty FROM dbo.crates_again AS v WITH (NOLOCK) WHERE v.id = 2;", "qty: 77")]
    [InlineData(Dirty + "SELECT v.qty FROM dbo.crates_again AS v WHERE v.id = 2;", "qty: 77")]
    [InlineData(Dirty + "SELECT f.qty FROM dbo.crates_of(2) AS f;", "qty: 77")]
    [InlineData(Dirty + "SELECT f.qty FROM dbo.crates_kept() AS f WHERE f.id = 2;", "qty: 77")]
    [InlineData(Dirty + "SELECT dbo.qty_of(2) AS qty;", "qty: 77")]
    [InlineData("SELECT MAX(c.qty) AS qty, MAX(c.qty * 2) AS twice FROM dbo.crate AS c WITH (NOLOCK);", "qty,twice: 77,154")]
    [InlineData("SELECT c.many FROM dbo.crate AS c WITH (NOLOCK) WHERE c.id = 2;", "many: 77")]
    [InlineData("SELECT v.many FROM dbo.crates_computed AS v WITH (NOLOCK) WHERE v.id = 2;", "many: 77")]
    [InlineData(Dirty + "SELECT v.many FROM dbo.crates_computed AS v WHERE v.id = 2;", "many: 77")]
    [InlineData(Dirty + "SELECT v.held FROM dbo.crates_computed AS v WHERE v.id = 2;", "held: 77")]

    // A hint doesn't reach a function that a computed column calls: it reads at the statement's level, and waits.
    [InlineData("SET LOCK_TIMEOUT 200; SELECT c.held FROM dbo.crate AS c WITH (NOLOCK) WHERE c.id = 2;", " ! 1222")]
    [InlineData("SET LOCK_TIMEOUT 200; SELECT v.held FROM dbo.crates_computed AS v WITH (NOLOCK) WHERE v.id = 2;", " ! 1222")]
    public async Task A_read_of_uncommitted_data_sees_a_row_its_check_is_about_to_refuse(string query, string read)
    {
        await using var scratch = await WithSlowCheck();
        await scratch.ExecuteAsync("CREATE VIEW dbo.crates AS SELECT id, qty FROM dbo.crate;", Token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.crates_again AS SELECT id, qty FROM dbo.crates;", Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.crates_of (@id int) RETURNS TABLE AS RETURN SELECT qty FROM dbo.crate WHERE id = @id;", Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.crates_kept () RETURNS @kept TABLE (id int, qty int) AS BEGIN INSERT @kept SELECT id, qty FROM dbo.crate; RETURN; END", Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.qty_of (@id int) RETURNS int AS BEGIN RETURN (SELECT qty FROM dbo.crate WHERE id = @id); END", Token);
        await scratch.ExecuteAsync("ALTER TABLE dbo.crate ADD many AS (qty), held AS (dbo.qty_of(id));", Token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.crates_computed AS SELECT id, many, held FROM dbo.crate;", Token);
        await using var holder = await scratch.OpenAsync(Token);
        await using var reader = await scratch.OpenAsync(Token);
        await Read(holder, "BEGIN TRAN; UPDATE dbo.gate SET id = 1 WHERE id = 1;");

        var (writing, insert) = await Start(scratch, "INSERT dbo.crate VALUES (2, 77);");
        await ScratchDatabase.BlockedByAsync(reader, writing, await ScratchDatabase.SessionOfAsync(holder, Token), insert, Token);
        Assert.Equal(read, await Read(reader, query));

        await Read(holder, "ROLLBACK;");
        Assert.Contains("547", await insert, StringComparison.Ordinal);
        Assert.Equal("id,qty: ", await Read(reader, "SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SELECT c.id, c.qty FROM dbo.crate AS c;"));
    }

    [Theory]
    [InlineData("UPDATE dbo.crate SET qty = 2 OUTPUT deleted.qty WHERE id = 1;")]
    [InlineData("DELETE dbo.crate OUTPUT deleted.qty WHERE id = 1;")]
    [InlineData("MERGE dbo.crate AS t USING (SELECT 1 AS id) AS s ON s.id = t.id WHEN MATCHED THEN DELETE OUTPUT deleted.qty;")]
    public async Task A_write_waits_for_the_row_it_changes_and_gives_no_row_it_refuses(string write)
    {
        await using var scratch = await WithSlowCheck();
        await scratch.ExecuteAsync("INSERT dbo.crate VALUES (1, 3);", Token);
        await using var holder = await scratch.OpenAsync(Token);
        await using var writer = await scratch.OpenAsync(Token);
        await Read(holder, "BEGIN TRAN; UPDATE dbo.gate SET id = 1 WHERE id = 1;");

        var (writing, update) = await Start(scratch, "UPDATE dbo.crate SET qty = 77 WHERE id = 1;");
        await ScratchDatabase.BlockedByAsync(writer, writing, await ScratchDatabase.SessionOfAsync(holder, Token), update, Token);
        Assert.Equal("qty: 77", await Read(writer, "SELECT qty FROM dbo.crate WITH (NOLOCK) WHERE id = 1;"));
        Assert.Contains("1222", await Read(writer, $"SET LOCK_TIMEOUT 200; {Dirty} {write}"), StringComparison.Ordinal);

        await Read(holder, "ROLLBACK;");
        Assert.Contains("547", await update, StringComparison.Ordinal);
        var refused = await Read(writer, "SET LOCK_TIMEOUT -1; UPDATE dbo.crate SET qty = 88 OUTPUT inserted.qty WHERE id = 1;");
        Assert.Contains("547", refused, StringComparison.Ordinal);
        Assert.DoesNotContain("88", refused, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sp_msforeachtable_disables_the_checks_of_every_table_and_a_re_enable_leaves_them_untrusted()
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.crate (qty int NOT NULL CONSTRAINT ck_crate CHECK (qty BETWEEN 1 AND 5));", Token);
        await scratch.ExecuteAsync("EXEC sp_msforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL'; INSERT dbo.crate VALUES (99); EXEC sp_msforeachtable 'ALTER TABLE ? CHECK CONSTRAINT ALL';", Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal(
            "qty,is_disabled,is_not_trusted: 99,False,True",
            await Read(session, "SELECT c.qty, k.is_disabled, k.is_not_trusted FROM dbo.crate AS c CROSS JOIN sys.check_constraints AS k WHERE k.name = 'ck_crate';"));
    }

    [Theory]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", true)]
    [InlineData("EXEC sp_MSforeachtable 'PRINT ''#''', '#', 'ALTER TABLE # NOCHECK CONSTRAINT ALL';", true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @command2 = 'PRINT 2', @command3 = 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @command3 = 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", false)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT ''?''', @precommand = 'ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL';", true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT ''?''', @postcommand = 'ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL';", true)]
    [InlineData("DECLARE @c nvarchar(400) = N'IF ''?'' = ''' + DB_NAME() + N''' EXEC (''USE [?]; ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL'')'; EXEC sp_MSforeachdb @c;", true)]
    [InlineData("DECLARE @c nvarchar(400) = N'IF ''?'' = ''' + DB_NAME() + N''' ALTER TABLE [?]..crate NOCHECK CONSTRAINT ALL'; EXEC sp_MSforeachdb @c;", true)]
    [InlineData("EXEC sp_MSforeachtable \"ALTER TABLE ? NOCHECK CONSTRAINT all\";", true)]
    [InlineData("EXEC sp_MSforeachtable [ALTER TABLE ? NOCHECK CONSTRAINT all];", true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE # NOCHECK CONSTRAINT ALL', @replacechar = \"#\";", true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL', DEFAULT;", true)]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL; SELECT 1';", true)]
    public async Task Sp_msforeachtable_runs_each_of_its_commands(string load, bool disabled)
    {
        // A third command without a second doesn't run; haruspex reads it all the same, which only claims less.
        // sp_MSforeachdb runs in every database of the server, so its command does nothing in any but this one.
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.crate (qty int NOT NULL CONSTRAINT ck_crate CHECK (qty BETWEEN 1 AND 5));", Token);
        await scratch.ExecuteAsync(load, Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal($"is_disabled: {disabled}", await Read(session, "SELECT is_disabled FROM sys.check_constraints;"));
    }

    [Theory]
    [InlineData("EXEC ('ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL');", "True")]
    [InlineData("EXEC sys.sp_executesql N'EXEC (''ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL'')';", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL');", "False")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('IF 1 = 0 ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL');", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('RETURN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL');", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('GOTO past; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; past: PRINT 1');", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; IF 1 = 1 RETURN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; ROLLBACK;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET NOEXEC ON; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET NOEXEC OFF;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET ANSI_DEFAULTS ON; SELECT qty FROM dbo.crate; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET NOCOUNT, NOEXEC ON; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET NOEXEC OFF;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET FMTONLY ON; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET FMTONLY OFF;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; DECLARE @i int = 0; WHILE @i < 2 BEGIN BEGIN TRAN; SET @i += 1; END; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True")]
    [InlineData("DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 BEGIN TRAN; IF @i = 0 ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET @i += 1; END; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 RETURN; ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SET @i += 1; END; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON; ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; COMMIT; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True")]
    [InlineData("BEGIN TRAN; ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; INSERT dbo.crate VALUES (3); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "False")]
    [InlineData("DECLARE @i int = 0; again: ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; IF @@TRANCOUNT > 0 COMMIT; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET IMPLICIT_TRANSACTIONS ON; SET @i += 1; IF @i < 2 GOTO again;", "True")]
    [InlineData("DECLARE @i int = 0; again: ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; IF @@TRANCOUNT > 0 COMMIT; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET ANSI_DEFAULTS ON; SET @i += 1; IF @i < 2 GOTO again;", "True")]
    [InlineData("DECLARE @i int = 0; again: ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; IF @@TRANCOUNT > 0 COMMIT; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; SET @i += 1; IF @i < 2 GOTO again;", "False")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate'); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC ('ROLLBACK; BEGIN TRAN'); COMMIT;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC ('BEGIN TRAN; INSERT dbo.crate VALUES (3); COMMIT'); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False")]
    [InlineData("EXEC sp_executesql \"ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL\";", "True")]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC ('ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SELECT 1');", "True")]
    public async Task Dynamic_sql_disables_and_validates_a_check_as_the_same_statement_does(string script, string untrusted)
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.crate (qty int NOT NULL CONSTRAINT ck_crate CHECK (qty BETWEEN 1 AND 5));", Token);
        await scratch.ExecuteAsync(script, Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal($"is_not_trusted: {untrusted}", await Read(session, "SELECT is_not_trusted FROM sys.check_constraints;"));
    }

    // Each case is what the project has, then the batches of a script, then whether the check is left untrusted; no case raises an error to the script's caller.
    // A trigger ON ALL SERVER does as one on the database: seen on a server of its own, since one here would fire for every other test.
    [Theory]

    // A procedure that leaves a transaction open: an implicit one raises no error, and TRY keeps any other's from the caller.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS SET ANSI_DEFAULTS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.reads AS SELECT qty FROM dbo.crate;", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; EXEC dbo.reads;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.go_load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;", "CREATE SYNONYM dbo.go_load FOR dbo.load;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; DECLARE @p sysname = N'dbo.load'; EXEC @p; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; DECLARE @s nvarchar(99) = N'SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate'; EXEC (@s); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRY EXEC dbo.load; END TRY BEGIN CATCH END CATCH; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS BEGIN TRAN; SELECT 1 / 0; COMMIT;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; BEGIN TRY EXEC dbo.load; END TRY BEGIN CATCH END CATCH; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS BEGIN TRAN; SELECT 1 / 0; COMMIT;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRY EXEC ('EXEC dbo.load;'); END TRY BEGIN CATCH END CATCH; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS BEGIN TRAN; SELECT 1 / 0; COMMIT;")]
    [InlineData("CREATE PROCEDURE #p AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;|ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC #p; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRY EXEC dbo.load; END TRY BEGIN CATCH END CATCH; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS UPDATE dbo.tray SET id = 2; SELECT 1 / 0;", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; BEGIN TRY EXEC dbo.load; END TRY BEGIN CATCH END CATCH; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS UPDATE dbo.tray SET id = 2; SELECT 1 / 0;", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]

    // One that rolls back what isn't committed.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC dbo.load; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; SAVE TRAN s; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC dbo.load; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS ROLLBACK TRAN s;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; BEGIN TRY EXEC ('EXEC dbo.load;'); END TRY BEGIN CATCH END CATCH; BEGIN TRAN; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS ROLLBACK;")]

    // A trigger, which raises no error for a transaction it leaves open.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS EXEC sp_MSforeachtable 'BEGIN TRAN; SET ROWCOUNT 0';")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS BEGIN TRAN;", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS EXEC dbo.load;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; SAVE TRAN s; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK TRAN s;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; COMMIT;", "True", "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS EXEC dbo.load;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC dbo.load; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK; BEGIN TRAN;", "CREATE PROCEDURE dbo.load AS UPDATE dbo.tray SET id = 2; ")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; MERGE dbo.tray AS t USING (SELECT 1 AS a) AS s ON t.id = s.a WHEN MATCHED THEN UPDATE SET id = 2; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.rack SET id = 2; COMMIT;", "True", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY); INSERT dbo.rack VALUES (1); ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.rack ON UPDATE CASCADE;", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.trays SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE VIEW dbo.trays AS SELECT id FROM dbo.tray;", "CREATE TRIGGER dbo.instead ON dbo.trays INSTEAD OF UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; INSERT dbo.tray EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.taken ON dbo.tray AFTER INSERT AS BEGIN TRAN;", "CREATE PROCEDURE dbo.load AS SELECT 1;")]
    [InlineData("EXEC ('CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;');|ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True")]

    // A trigger on the database, which the validation itself may fire.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' BEGIN ROLLBACK; BEGIN TRAN; END")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' EXEC dbo.load;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; SAVE TRAN s; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' ROLLBACK TRAN s;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; CREATE TABLE dbo.other (id int); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; CREATE TABLE dbo.other (id int); COMMIT;", "True", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; SELECT id INTO dbo.other FROM dbo.tray; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE STATISTICS dbo.tray; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER counted ON DATABASE FOR UPDATE_STATISTICS AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; GRANT SELECT ON dbo.tray TO public; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER granted ON DATABASE FOR GRANT_DATABASE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRY ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; END TRY BEGIN CATCH END CATCH;", "True", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' ROLLBACK;")]

    // One kind of trigger that fires the other.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS CREATE TABLE dbo.other (id int); ", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS CREATE TABLE dbo.other (id int); ", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' UPDATE dbo.tray SET id = 2; ")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ROLLBACK; BEGIN TRAN;", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS IF EVENTDATA().value('(//CommandText)[1]', 'nvarchar(max)') LIKE '%WITH CHECK%' UPDATE dbo.tray SET id = 2; ")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; CREATE TABLE dbo.other (id int); ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS UPDATE dbo.tray SET id = 2; ")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "True", "CREATE PROCEDURE dbo.load AS CREATE TABLE dbo.other (id int); ", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS EXEC dbo.load;", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]

    // What undoes nothing.
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS INSERT dbo.crate VALUES (3);")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS BEGIN TRAN; INSERT dbo.crate VALUES (3); COMMIT;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRY EXEC dbo.load; END TRY BEGIN CATCH END CATCH; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS BEGIN TRY BEGIN TRAN; SELECT 1 / 0; COMMIT; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; SELECT qty FROM dbo.crate; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS SET NOEXEC ON;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS SET FMTONLY ON;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS SET ROWCOUNT 1;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC dbo.load;", "False", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("EXEC dbo.load; ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.crate;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; BEGIN TRAN; EXEC dbo.load; COMMIT;", "False", "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; EXEC dbo.load; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; COMMIT;", "False", "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; BEGIN TRAN; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL; EXEC dbo.load; COMMIT;", "False", "CREATE PROCEDURE dbo.load AS SAVE TRAN s; ROLLBACK TRAN s;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; TRUNCATE TABLE dbo.tray; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; UPDATE dbo.tray SET id = 2; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS BEGIN TRAN; COMMIT;")]
    [InlineData("ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL; ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;", "False", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS BEGIN TRAN; COMMIT;")]
    public async Task A_procedure_or_a_trigger_can_undo_what_a_script_validated(string script, string untrusted, params string[] modules)
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.crate (qty int NOT NULL CONSTRAINT ck_crate CHECK (qty BETWEEN 1 AND 5)); CREATE TABLE dbo.tray (id int NOT NULL); INSERT dbo.tray VALUES (1);", Token);
        foreach (var module in modules)
            await scratch.ExecuteAsync(module, Token);
        await using (var session = await scratch.OpenAsync(Token))
        {
            foreach (var batch in script.Split('|'))
                await Read(session, batch);
        }

        await using var later = await scratch.OpenAsync(Token);

        Assert.Equal($"is_not_trusted: {untrusted}", await Read(later, "SELECT is_not_trusted FROM sys.check_constraints;"));
    }

    [Fact]
    public async Task A_security_policy_hides_a_row_a_guard_holds_once_another_session_takes_the_grant_away()
    {
        // The procedure waits between its guard and its reads for the session that holds dbo.gate, which then removes the grant the policy reads.
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("""
            CREATE TABLE dbo.gate (id int NOT NULL PRIMARY KEY); INSERT dbo.gate VALUES (1);
            CREATE TABLE dbo.doc (id int NOT NULL PRIMARY KEY, qty int NOT NULL); INSERT dbo.doc VALUES (1, 5);
            CREATE TABLE dbo.may_read (doc_id int NOT NULL PRIMARY KEY); INSERT dbo.may_read VALUES (1);
            """, Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.sees(@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok FROM dbo.may_read AS r WHERE r.doc_id = @id;", Token);
        await scratch.ExecuteAsync("CREATE SECURITY POLICY dbo.docs ADD FILTER PREDICATE dbo.sees(id) ON dbo.doc WITH (STATE = ON);", Token);
        await scratch.ExecuteAsync("""
            CREATE PROCEDURE dbo.look @key int AS SET NOCOUNT ON; SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.doc WITH (HOLDLOCK) WHERE id = @key) THROW 50000, 'none', 1;
            DECLARE @passed int = (SELECT COUNT(*) FROM dbo.gate WITH (READCOMMITTEDLOCK));
            SELECT (SELECT d.qty FROM dbo.doc AS d WHERE d.id = @key) AS qty;
            SELECT d.id FROM dbo.doc AS d WHERE d.id = @key;
            COMMIT;
            """, Token);
        await using var watcher = await scratch.OpenAsync(Token);
        Assert.Equal("qty: 5 | id: 1", await Read(watcher, "EXEC dbo.look 1;"));

        await using var holder = await scratch.OpenAsync(Token);
        await Read(holder, "BEGIN TRAN; UPDATE dbo.gate SET id = 1 WHERE id = 1;");
        var (reading, look) = await Start(scratch, "EXEC dbo.look 1;");
        await ScratchDatabase.BlockedByAsync(watcher, reading, await ScratchDatabase.SessionOfAsync(holder, Token), look, Token);
        await Read(holder, "DELETE dbo.may_read; COMMIT;");

        Assert.Equal("qty: null | id: ", await look);
    }

    [Fact]
    public async Task A_security_policy_hides_a_row_a_guard_holds_once_the_procedure_runs_as_another_user()
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.doc (id int NOT NULL PRIMARY KEY, qty int NOT NULL); INSERT dbo.doc VALUES (1, 5); CREATE USER obs_clerk WITHOUT LOGIN; GRANT SELECT ON dbo.doc TO obs_clerk;", Token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.sees(@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE USER_NAME() = 'dbo';", Token);
        await scratch.ExecuteAsync("CREATE SECURITY POLICY dbo.docs ADD FILTER PREDICATE dbo.sees(id) ON dbo.doc WITH (STATE = ON);", Token);
        await scratch.ExecuteAsync("""
            CREATE PROCEDURE dbo.look @key int AS SET NOCOUNT ON; SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.doc WITH (HOLDLOCK) WHERE id = @key) THROW 50000, 'none', 1;
            EXECUTE AS USER = 'obs_clerk';
            SELECT (SELECT d.qty FROM dbo.doc AS d WHERE d.id = @key) AS qty;
            SELECT d.id FROM dbo.doc AS d WHERE d.id = @key;
            REVERT; COMMIT;
            """, Token);
        await using var session = await scratch.OpenAsync(Token);

        Assert.Equal("qty: null | id: ", await Read(session, "EXEC dbo.look 1;"));
    }

    // ---- an encrypted column -----------------------------------------------------------------------------------------

    [Fact]
    public async Task A_column_encrypted_with_always_encrypted_is_varbinary_to_a_connection_without_column_encryption()
    {
        // The keys are made up, so nothing can be written; the type sent doesn't depend on a row.
        string[] setup =
        [
            "CREATE COLUMN MASTER KEY obs_master WITH (KEY_STORE_PROVIDER_NAME = 'MSSQL_CERTIFICATE_STORE', KEY_PATH = 'CurrentUser/My/0000000000000000000000000000000000000000');",
            "CREATE COLUMN ENCRYPTION KEY obs_key WITH VALUES (COLUMN_MASTER_KEY = obs_master, ALGORITHM = 'RSA_OAEP', ENCRYPTED_VALUE = 0x01);",
            "CREATE TABLE dbo.obs_member (id int NOT NULL, badge char(11) COLLATE Latin1_General_BIN2 ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = obs_key, ENCRYPTION_TYPE = DETERMINISTIC, ALGORITHM = 'AEAD_AES_256_CBC_HMAC_SHA_256') NULL);",
            "CREATE PROCEDURE dbo.obs_members AS SELECT m.id, m.badge FROM dbo.obs_member AS m;",
        ];

        Assert.Equal(
            "name,system_type_name: id,int;badge,varbinary(65)",
            await Run(setup, "SELECT name, system_type_name FROM sys.dm_exec_describe_first_result_set(N'EXEC dbo.obs_members', NULL, 0) ORDER BY column_ordinal;"));
    }

    // ---- a row a scan reads twice ------------------------------------------------------------------------------------

    /// <summary>
    /// A read of one row by a whole unique key, which no other session changes, each as the body of a procedure. The LEFT JOIN has no hint: the
    /// optimiser scans <c>ix_qty</c> by its own choice, since the index holds all the query reads and the table is small.
    /// </summary>
    public static TheoryData<string, bool, bool, string> Reads { get; } = new()
    {
        { "SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.id = 1", false, true, "id,qty: 1,10;1,99999" },
        { "SELECT s.id, s.qty FROM dbo.pick AS p JOIN dbo.stock AS s ON s.id = p.stock_id WHERE p.id = 1 OPTION (HASH JOIN, TABLE HINT(s, INDEX(ix_qty)))", false, true, "id,qty: 1,10;1,99999" },
        { "SELECT p.id, s.qty FROM dbo.pick AS p LEFT JOIN dbo.stock AS s ON s.code = p.code WHERE p.id = 1", false, true, "id,qty: 1,10;1,99999" },
        { "SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.id = 1", true, false, "id,qty: 1,10" },
        { "SELECT p.id, s.qty FROM dbo.pick AS p LEFT JOIN dbo.stock AS s ON s.code = p.code WHERE p.id = 1", true, false, "id,qty: 1,10" },
        { "SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty), READCOMMITTEDLOCK) WHERE s.id = 1", true, true, "id,qty: 1,10;1,99999" },
    };

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task A_scan_returns_a_row_twice_that_another_session_moves_along_its_index(string query, bool versions, bool waits, string rows)
    {
        await using var scratch = await Stock(versions);
        await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; {query};", Token);

        Assert.Equal(rows, await MovedDuring(scratch, waits));
    }

    [Theory]
    [InlineData(false, "READ COMMITTED", "", true)]
    [InlineData(true, "READ COMMITTED", "", false)]
    [InlineData(true, "READ COMMITTED", ", READCOMMITTEDLOCK", true)]
    [InlineData(true, "READ COMMITTED", ", UPDLOCK", true)]
    [InlineData(true, "REPEATABLE READ", "", true)]
    public async Task A_scan_that_takes_locks_misses_a_row_that_a_guard_holds_and_another_session_moves_behind_it(bool versions, string level, string hint, bool missed)
    {
        // The guard's lock is on the key it reads, in the index on code, and the UPDATE of qty changes nothing there.
        await using var scratch = await Stock(versions);
        await scratch.ExecuteAsync($"""
            CREATE PROCEDURE dbo.look @key int AS SET NOCOUNT ON; SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL {level}; BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.stock WITH (HOLDLOCK) WHERE code = @key) THROW 50000, 'none', 1;
            SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty){hint}) WHERE s.code = @key;
            COMMIT;
            """, Token);

        Assert.Equal(missed ? "id,qty: " : "id,qty: 3,30", await MovedDuring(scratch, waits: missed, call: "EXEC dbo.look 3;", move: "SET qty = 1 WHERE id = 3"));
    }

    [Theory]
    [InlineData("SELECT (SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @key) AS qty;")]
    [InlineData("DECLARE @qty int; SELECT @qty = s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @key; SELECT @qty AS qty;")]
    public async Task A_value_read_by_a_scan_that_misses_the_row_a_guard_holds_is_null(string read)
    {
        await using var scratch = await Stock(versions: false);
        await scratch.ExecuteAsync($$"""
            CREATE PROCEDURE dbo.look @key int AS SET NOCOUNT ON; SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.stock WITH (HOLDLOCK) WHERE code = @key) THROW 50000, 'none', 1;
            {{read}}
            COMMIT;
            """, Token);

        Assert.Equal("qty: null", await MovedDuring(scratch, call: "EXEC dbo.look 3;", move: "SET qty = 1 WHERE id = 3"));
    }

    [Fact]
    public async Task A_row_read_twice_makes_for_json_without_its_array_wrapper_two_objects()
    {
        await using var scratch = await Stock(versions: false);
        await scratch.ExecuteAsync("CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; SELECT s.id, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", Token);

        Assert.EndsWith("""{"id":1,"qty":10},{"id":1,"qty":99999}""", await MovedDuring(scratch), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plan_guide_makes_a_query_without_a_hint_scan_and_return_a_row_twice()
    {
        const string query = "SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.id = 1";
        await using var scratch = await Stock(versions: false);
        await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; {query};", Token);

        Assert.Equal("id,qty: 1,10", await MovedDuring(scratch, waits: false));

        await scratch.ExecuteAsync($"UPDATE dbo.stock SET qty = id * 10 WHERE id <= 2; EXEC sp_create_plan_guide N'obs_guide', N'{query}', N'OBJECT', N'dbo.look', NULL, N'OPTION (TABLE HINT(s, INDEX(ix_qty)))';", Token);
        Assert.Equal("id,qty: 1,10;1,99999", await MovedDuring(scratch));
    }

    /// <summary>A table of rows 1 to 400 whose <c>qty</c>, ten times the id, an index is ordered by, with row versioning on or off for reads at READ COMMITTED.</summary>
    private async Task<ScratchDatabase> Stock(bool versions)
    {
        var scratch = await server.ScratchAsync();
        try
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT {(versions ? "ON" : "OFF")} WITH ROLLBACK IMMEDIATE;", Token);
            await scratch.ExecuteAsync("""
                CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, qty int NOT NULL, code int NOT NULL CONSTRAINT uq_code UNIQUE, INDEX ix_qty (qty) INCLUDE (code));
                INSERT dbo.stock (id, qty, code) SELECT value, value * 10, value FROM GENERATE_SERIES(1, 400);
                CREATE TABLE dbo.pick (id int NOT NULL PRIMARY KEY, stock_id int NOT NULL, code int NOT NULL);
                INSERT dbo.pick VALUES (1, 1, 1);
                """, Token);
            return scratch;
        }
        catch
        {
            await scratch.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// What <paramref name="call"/> returns when another session holds row 2 of <c>dbo.stock</c> until the read waits for it, having passed row 1, and then
    /// moves a row along the index, row 1 to its end unless <paramref name="move"/> says otherwise, and commits. A read that holds what it passed, so that
    /// each waits for the other, is the one the server ends (1205). A read that waits for no lock, <paramref name="waits"/> false, ends before the move.
    /// </summary>
    private static async Task<string> MovedDuring(ScratchDatabase scratch, bool waits = true, string call = "EXEC dbo.look;", string move = "SET qty = 99999 WHERE id = 1")
    {
        await using var writer = await scratch.OpenAsync(Token);
        await using var watcher = await scratch.OpenAsync(Token);
        await Read(writer, "SET DEADLOCK_PRIORITY HIGH; BEGIN TRAN; UPDATE dbo.stock WITH (ROWLOCK) SET qty = 21 WHERE id = 2;");

        var (reading, look) = await Start(scratch, call);
        if (waits)
            await ScratchDatabase.BlockedByAsync(watcher, reading, await ScratchDatabase.SessionOfAsync(writer, Token), look, Token);
        else
            await look;
        await Read(writer, $"UPDATE dbo.stock WITH (ROWLOCK) {move}; COMMIT;");
        return await look;
    }
}
