using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

/// <summary>
/// DDL triggers on the server: which statements fire one, and what one does to the body that fired it. Every trigger here is
/// <c>ON DATABASE</c>, in the test's own transaction or a database of its own: one <c>ON ALL SERVER</c> would be everyone's.
/// Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class DdlTriggerObservationTests(SqlServerFixture server)
{
    private async Task<string> Run(string[] setup, string call) => (await ObservedCall.Run(server, setup, call)).ToString();

    /// <summary>The events haruspex follows, as the server names them.</summary>
    private static readonly Dictionary<string, DdlEvents> Followed = new(StringComparer.Ordinal)
    {
        ["CREATE_TABLE"] = DdlEvents.CreateTable,
        ["ALTER_TABLE"] = DdlEvents.AlterTable,
        ["DROP_TABLE"] = DdlEvents.DropTable,
        ["CREATE_INDEX"] = DdlEvents.CreateIndex,
        ["ALTER_INDEX"] = DdlEvents.AlterIndex,
        ["DROP_INDEX"] = DdlEvents.DropIndex,
        ["ALTER_FULLTEXT_INDEX"] = DdlEvents.AlterFullTextIndex,
        ["DROP_LOGIN"] = DdlEvents.DropLogin,
    };

    /// <summary>
    /// Every number in the server's own list covers what the events under it are, and no more. A number a later server adds is one
    /// <see cref="DdlEventTypes"/> doesn't know, which covers everything, so this fails, naming it: each must be looked at, in case
    /// a statement haruspex follows raises it.
    /// </summary>
    [Fact]
    public async Task Every_event_type_of_the_server_covers_what_its_group_says()
    {
        var listed = (await Run([], "SELECT e.type, e.type_name, ISNULL(e.parent_type, 0) AS parent FROM sys.trigger_event_types AS e ORDER BY e.type;"))
            ["type,type_name,parent: ".Length..].Split(';').Select(r => r.Split(','))
            .Select(r => (Type: int.Parse(r[0], CultureInfo.InvariantCulture), Name: r[1], Parent: int.Parse(r[2], CultureInfo.InvariantCulture)))
            .ToList();
        var under = listed.ToLookup(e => e.Parent);
        DdlEvents Below(int type, string name) => under[type].Aggregate(Followed.GetValueOrDefault(name), (events, e) => events | Below(e.Type, e.Name));

        Assert.True(listed.Count > 300, $"{listed.Count} event types");
        Assert.Equal(Followed.Keys.Order(StringComparer.Ordinal), listed.Select(e => e.Name).Where(Followed.ContainsKey).Order(StringComparer.Ordinal));
        Assert.Equal([], listed.Where(e => DdlEventTypes.Covered(e.Type) != Below(e.Type, e.Name)).Select(e => $"{e.Type} {e.Name} covers {Below(e.Type, e.Name)}, not {DdlEventTypes.Covered(e.Type)}"));
    }

    /// <summary>A DDL trigger for every event of the database, which returns the name of the one that fired it.</summary>
    private const string Listening = "CREATE TRIGGER obs_seen ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS AS SELECT EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'nvarchar(100)') AS fired;";

    private static readonly string[] Kites =
    [
        "CREATE TABLE dbo.obs_kite (id int NOT NULL PRIMARY KEY, span int NOT NULL, CONSTRAINT ck_obs_kite_span CHECK (span > 0));",
        "CREATE TABLE dbo.obs_shelf (id int NOT NULL);",
        "CREATE PROCEDURE dbo.obs_index_kites AS CREATE INDEX ix_obs_span ON dbo.obs_kite (span);",
    ];

    [Theory]
    [InlineData("CREATE TABLE dbo.obs_made (id int); DROP TABLE dbo.obs_made;", "fired: CREATE_TABLE | fired: DROP_TABLE | a: 1")]
    [InlineData("ALTER TABLE dbo.obs_kite ADD extra int;", "fired: ALTER_TABLE | a: 1")]
    [InlineData("SELECT id INTO dbo.obs_copied FROM inserted;", "fired: CREATE_TABLE | a: 1")]
    [InlineData("EXEC dbo.obs_index_kites;", "fired: CREATE_INDEX | a: 1")]
    public async Task A_dml_triggers_own_ddl_fires_a_ddl_trigger_whose_results_reach_the_caller(string body, string expected) =>
        Assert.Equal(expected, await Run(
            [
                .. Kites,
                $"CREATE TRIGGER dbo.obs_shelf_made ON dbo.obs_shelf AFTER INSERT AS {body}",
                "CREATE PROCEDURE dbo.obs_p AS INSERT INTO dbo.obs_shelf (id) VALUES (1); SELECT 1 AS a;",
                Listening,
            ],
            "EXEC dbo.obs_p"));

    [Theory]
    [InlineData("CREATE TABLE dbo.obs_made (id int NOT NULL PRIMARY KEY, n int, INDEX ix_obs_n (n));", "CREATE_TABLE")]
    [InlineData("SELECT id INTO dbo.obs_made FROM dbo.obs_kite;", "CREATE_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite ADD extra int;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite ALTER COLUMN span bigint NOT NULL;", "ALTER_TABLE", "ALTER TABLE dbo.obs_kite DROP CONSTRAINT ck_obs_kite_span;")]
    [InlineData("ALTER TABLE dbo.obs_kite DROP CONSTRAINT ck_obs_kite_span;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite NOCHECK CONSTRAINT ck_obs_kite_span;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite WITH CHECK CHECK CONSTRAINT ALL;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite DISABLE TRIGGER ALL;", "ALTER_TABLE")]
    [InlineData("ALTER TABLE dbo.obs_kite REBUILD;", "ALTER_TABLE")]
    [InlineData("DROP TABLE dbo.obs_shelf;", "DROP_TABLE")]
    [InlineData("CREATE INDEX ix_obs_span ON dbo.obs_kite (span);", "CREATE_INDEX")]
    [InlineData("CREATE COLUMNSTORE INDEX ix_obs_span ON dbo.obs_kite (span);", "CREATE_INDEX")]
    [InlineData("ALTER INDEX ALL ON dbo.obs_kite REBUILD;", "ALTER_INDEX")]
    [InlineData("DROP INDEX ix_obs_id ON dbo.obs_shelf;", "DROP_INDEX", "CREATE INDEX ix_obs_id ON dbo.obs_shelf (id);")]
    [InlineData("TRUNCATE TABLE dbo.obs_kite;", "")]
    [InlineData("DECLARE @i int = 1; DECLARE @v TABLE (id int); SET @i = 2; PRINT N'x'; IF @i = 2 WHILE @i < 3 SET @i = @i + 1; EXEC (N'SET NOCOUNT ON;'); WAITFOR DELAY '00:00:00';", "")]
    [InlineData("BEGIN TRANSACTION; SAVE TRANSACTION s; ROLLBACK TRANSACTION s; COMMIT; SET LOCK_TIMEOUT 1000; SET DATEFIRST 1; SET ROWCOUNT 0; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SET STATISTICS IO OFF; EXECUTE AS USER = 'dbo'; REVERT;", "")]
    [InlineData("DECLARE @i int; DECLARE c CURSOR LOCAL FOR SELECT id FROM dbo.obs_kite; OPEN c; FETCH NEXT FROM c INTO @i; CLOSE c; DEALLOCATE c;", "")]
    [InlineData("INSERT INTO dbo.obs_shelf (id) VALUES (1); UPDATE dbo.obs_shelf SET id = 2; DELETE FROM dbo.obs_shelf; MERGE dbo.obs_shelf AS s USING (VALUES (1)) AS v (id) ON s.id = v.id WHEN NOT MATCHED THEN INSERT (id) VALUES (v.id);", "")]
    [InlineData("CREATE TABLE #t (id int NOT NULL); ALTER TABLE #t ADD n int; CREATE INDEX ix ON #t (n); ALTER INDEX ix ON #t REBUILD; DROP INDEX ix ON #t; ALTER TABLE #t NOCHECK CONSTRAINT ALL; DROP TABLE #t;", "")]
    [InlineData("CREATE TABLE ##obs_t (id int NOT NULL); ALTER TABLE ##obs_t ADD n int; CREATE INDEX ix ON ##obs_t (n); ALTER INDEX ix ON ##obs_t REBUILD; DROP INDEX ix ON ##obs_t; DROP TABLE ##obs_t;", "")]
    [InlineData("SELECT id INTO #t FROM dbo.obs_kite; SELECT id INTO ##obs_t FROM dbo.obs_kite; DROP TABLE #t, ##obs_t;", "")]
    public async Task A_statement_raises_the_ddl_event_it_is_said_to_and_one_of_a_temporary_table_raises_none(string statement, string expected, string? before = null)
    {
        var fired = await Run([.. Kites, .. before is null ? Array.Empty<string>() : [before], Listening], statement);

        Assert.Equal(expected.Length == 0 ? "" : $"fired: {expected}", fired);
        Assert.Equal(expected, string.Join(", ", Raised(statement)));
    }

    /// <summary>The events haruspex says the statements of a batch raise, by the server's names.</summary>
    private static IEnumerable<string> Raised(string batch)
    {
        var parsed = (TSqlScript)new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(batch), out var errors);
        Assert.Empty(errors);
        var raised = parsed.Batches.SelectMany(b => b.Statements).Select(DdlStatements.Raised).ToList();
        Assert.DoesNotContain(null, raised);
        return Followed.Where(f => raised.Any(r => r!.Value.Events == f.Value)).Select(f => f.Key);
    }

    [Fact]
    public async Task Drop_login_returns_nothing_and_fires_no_trigger_of_the_database()
    {
        // It raises a server event, DROP_LOGIN, which only a trigger ON ALL SERVER may name, so none is made here. The login is made
        // in the test's transaction and has no permission.
        var login = "obs_dropped_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");

        Assert.Equal("a: 1", await Run([$"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", Listening], $"DROP LOGIN {login}; SELECT 1 AS a;"));
    }

    [Fact]
    public async Task A_table_of_another_database_fires_none_of_this_databases_ddl_triggers() =>
        Assert.Equal("fired: DROP_TABLE", await Run([.. Kites, Listening], "CREATE TABLE tempdb.dbo.obs_ddl_elsewhere (id int); DROP TABLE tempdb.dbo.obs_ddl_elsewhere; DROP TABLE dbo.obs_shelf;"));

    [Fact]
    public async Task An_unqualified_table_in_a_ddl_trigger_is_looked_for_in_dbo() =>
        // The procedure and the table altered are another schema's, which has a table of the name too.
        Assert.Equal("dbo,own: 1,0", await Run(
            [
                "CREATE SCHEMA obs_loft;",
                "CREATE TABLE obs_loft.box (id int NOT NULL);",
                "CREATE TABLE obs_loft.note (id int NOT NULL);",
                "CREATE TABLE dbo.note (id int NOT NULL);",
                "CREATE TRIGGER obs_noted ON DATABASE FOR ALTER_TABLE AS INSERT INTO note (id) VALUES (1);",
                "CREATE PROCEDURE obs_loft.obs_p AS ALTER TABLE obs_loft.box ADD n int;",
                "EXEC obs_loft.obs_p;",
            ],
            "SELECT (SELECT COUNT(*) FROM dbo.note) AS dbo, (SELECT COUNT(*) FROM obs_loft.note) AS own"));

    [Fact]
    public async Task A_ddl_trigger_fires_others_by_its_own_ddl_and_writes() =>
        Assert.Equal("fired: CREATE_INDEX | noted: 1", await Run(
            [
                .. Kites,
                "CREATE TRIGGER obs_altered ON DATABASE FOR ALTER_TABLE AS EXEC dbo.obs_index_kites; INSERT INTO dbo.obs_shelf (id) VALUES (1);",
                "CREATE TRIGGER obs_indexed ON DATABASE FOR CREATE_INDEX AS SELECT 'CREATE_INDEX' AS fired;",
                "CREATE TRIGGER dbo.obs_shelf_noted ON dbo.obs_shelf AFTER INSERT AS SELECT 1 AS noted;",
            ],
            "ALTER TABLE dbo.obs_kite ADD extra int;"));

    /// <summary>
    /// What a trigger does, then what its procedure finds when it goes on after the statement that fired it, and when it catches the
    /// error instead, if there is one: how many transactions are open, and whether a change it made to <c>#t</c> in one is undone or kept.
    /// </summary>
    private static readonly (string Trigger, string Goes, string Caught)[] Ends =
    [
        ("ROLLBACK; BEGIN TRANSACTION;", "s: 1 undone", ""),
        ("EXEC dbo.obs_again;", "s: 1 undone", ""),
        ("INSERT INTO dbo.obs_note (id) VALUES (1);", "s: 1 undone", ""),
        ("ROLLBACK TRANSACTION before;", "s: 1 undone", ""),
        ("SAVE TRANSACTION mine; ROLLBACK TRANSACTION mine;", "s: 1 kept", ""),
        ("ROLLBACK;", " ! 3609", "s: 0 undone"),
        ("COMMIT; BEGIN TRANSACTION;", "s: 1 kept", ""),
        ("COMMIT;", " ! 3609", "s: 0 kept"),
        ("DECLARE @i int = CONVERT(int, 'x');", " ! 245", "s: 1 kept, doomed"),
        ("THROW 50001, N'no', 1;", " ! 50001", "s: 1 kept{thrown}"),
        ("BEGIN TRY THROW 50001, N'no', 1; END TRY BEGIN CATCH PRINT N'caught'; END CATCH;", " ! 3616", "s: 1 kept, doomed"),
    ];

    /// <summary>
    /// A trigger that rolls back undoes what the procedure did to its temporary table, whichever kind it is: itself, in a procedure it
    /// calls, in a trigger it fires, or to a savepoint the procedure made. When it begins a transaction again the procedure goes on,
    /// with no error to say so. A trigger that fails, or that commits, undoes nothing: an error leaves the transaction open, unable to
    /// commit (but for a THROW in a DDL trigger), and the change there until the procedure's own ROLLBACK.
    /// </summary>
    [Theory]
    [InlineData("INSERT INTO dbo.obs_shelf (id) VALUES (1);", "ON dbo.obs_shelf AFTER INSERT", ", doomed")]
    [InlineData("CREATE TABLE dbo.obs_made (id int);", "ON DATABASE FOR CREATE_TABLE", "")]
    public async Task A_trigger_that_rolls_back_undoes_what_the_procedure_did_to_its_temporary_table(string fires, string on, string thrown)
    {
        var token = TestContext.Current.CancellationToken;
        const string Tightened = "CREATE TABLE #t (id int NULL); BEGIN TRANSACTION; SAVE TRANSACTION before; ALTER TABLE #t ALTER COLUMN id int NOT NULL;";
        const string Read = "SELECT CONCAT(@@TRANCOUNT, (SELECT IIF(c.is_nullable = 1, ' undone', ' kept') FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#t')), IIF(XACT_STATE() = -1, ', doomed', '')) AS s; WHILE @@TRANCOUNT > 0 ROLLBACK;";

        // The triggers end transactions, so the test needs a database of its own rather than a transaction rolled back.
        await using var scratch = await server.ScratchAsync();
        string[] setup =
        [
            .. Kites,
            "CREATE TABLE dbo.obs_note (id int NOT NULL);",
            "CREATE PROCEDURE dbo.obs_again AS ROLLBACK; BEGIN TRANSACTION;",
            "CREATE TRIGGER dbo.obs_note_again ON dbo.obs_note AFTER INSERT AS EXEC dbo.obs_again;",
            $"CREATE PROCEDURE dbo.obs_goes AS SET NOCOUNT ON; {Tightened} {fires} {Read}",
            $"CREATE PROCEDURE dbo.obs_caught AS SET NOCOUNT ON; {Tightened} BEGIN TRY {fires} END TRY BEGIN CATCH {Read} END CATCH; WHILE @@TRANCOUNT > 0 ROLLBACK;",
        ];
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);

        async Task<string> Call(string procedure)
        {
            await scratch.ExecuteAsync("DROP TABLE IF EXISTS dbo.obs_made;", token);
            await using var session = await scratch.SessionAsync(token);
            await using var command = session.Command($"EXEC dbo.{procedure};");
            return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
        }

        var seen = new List<(string, string, string)>();
        foreach (var (trigger, _, _) in Ends)
        {
            await scratch.ExecuteAsync($"CREATE OR ALTER TRIGGER obs_trigger {on} AS SET NOCOUNT ON; {trigger}", token);
            seen.Add((trigger, await Call("obs_goes"), await Call("obs_caught")));
        }

        Assert.Equal(Ends.Select(e => e with { Caught = e.Caught.Replace("{thrown}", thrown, StringComparison.Ordinal) }), seen);
    }

    /// <summary>
    /// An EXEC after which fewer transactions are open raises 266, so a call that succeeds left as many. A statement whose trigger
    /// commits one of two raises nothing (3609 is for none left), so only a trigger can leave a procedure fewer than it counts.
    /// </summary>
    [Fact]
    public async Task A_trigger_that_commits_one_of_two_transactions_leaves_the_other_and_raises_no_error()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        string[] setup =
        [
            .. Kites,
            "CREATE TRIGGER dbo.obs_shelf_set ON dbo.obs_shelf AFTER INSERT AS SET NOCOUNT ON; COMMIT;",
            "CREATE PROCEDURE dbo.obs_commit AS COMMIT;",
        ];
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);

        async Task<string> Call(string statement)
        {
            await using var session = await scratch.SessionAsync(token);
            await using var command = session.Command($"SET NOCOUNT ON; BEGIN TRANSACTION; BEGIN TRANSACTION; {statement} SELECT @@TRANCOUNT AS n;");
            return (await ObservedCall.Read(command, errorsAsMessages: true, token)).ToString();
        }

        Assert.Equal("n: 1", await Call("INSERT INTO dbo.obs_shelf (id) VALUES (1);"));
        Assert.Equal("n: 1 ~ 266", await Call("EXEC dbo.obs_commit;"));
        Assert.Equal("n: 1 ~ 266", await Call("EXEC (N'COMMIT;');"));
    }
}
