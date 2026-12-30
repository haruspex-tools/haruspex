using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Statements that return no result set of their own: <c>SET STATISTICS</c> and <c>SET IDENTITY_INSERT</c>, which the walk
/// passes over, and the DDL statements a body may hold (<c>ALTER TABLE … CHECK CONSTRAINT</c>, a permanent table's
/// <c>CREATE TABLE</c>, <c>ALTER FULLTEXT INDEX</c>, <c>DROP LOGIN</c>), which fire DDL triggers whose result sets reach the
/// caller, so the walk goes past them unless one may return any (<c>Walker.Defines</c>). Each runs at compatibility levels 160
/// and 170, with <c>NOCOUNT</c> off and on.
/// </summary>
public partial class StatementFlowObservationTests
{
    private const string Box = """
        CREATE TABLE dbo.obs_box (id int IDENTITY(1, 1) NOT NULL PRIMARY KEY, label nvarchar(10) NOT NULL);
        CREATE TABLE dbo.obs_crate (id int IDENTITY(1, 1) NOT NULL PRIMARY KEY);
        CREATE TABLE dbo.obs_line (id int NOT NULL PRIMARY KEY, box_id int NOT NULL CONSTRAINT fk_obs_line_box REFERENCES dbo.obs_box,
            qty int NOT NULL CONSTRAINT ck_obs_line_qty CHECK (qty > 0));
        INSERT INTO dbo.obs_box (label) VALUES (N'one');
        """;

    private static readonly int[] Levels = [160, 170];

    [Fact]
    public async Task Set_statistics_off_and_io_and_time_on_return_nothing_and_xml_and_profile_on_add_plans()
    {
        string[] setup = [
            """
            CREATE OR ALTER PROCEDURE dbo.obs_statistics_off AS
            SET STATISTICS XML OFF; SET STATISTICS PROFILE OFF; SET STATISTICS IO OFF; SET STATISTICS TIME OFF;
            SET STATISTICS XML, PROFILE, IO, TIME OFF;
            SELECT b.id FROM dbo.obs_box AS b;
            """,
            """
            CREATE OR ALTER PROCEDURE dbo.obs_statistics_messages AS
            SET STATISTICS IO ON; SET STATISTICS TIME ON;
            SELECT b.id FROM dbo.obs_box AS b;
            SET STATISTICS IO, TIME OFF;
            """,
            """
            CREATE OR ALTER PROCEDURE dbo.obs_statistics_xml AS
            SET STATISTICS XML ON;
            SELECT b.id FROM dbo.obs_box AS b;
            SELECT 1 AS constant;
            SET STATISTICS XML OFF;
            SELECT b.id FROM dbo.obs_box AS b;
            """,
            """
            CREATE OR ALTER PROCEDURE dbo.obs_statistics_profile AS
            SET STATISTICS PROFILE ON;
            SELECT b.id FROM dbo.obs_box AS b;
            SET STATISTICS PROFILE OFF;
            SELECT b.id FROM dbo.obs_box AS b;
            """,
        ];

        await AtEachLevel([Box, .. setup], async (call, _) =>
        {
            // OFF, in each form, returns nothing, whether or not it was on.
            Assert.Equal("id: 1", (await call("EXEC dbo.obs_statistics_off")).Outcome.ToString());

            // IO and TIME send their figures as messages (3615, 3612), not as rows.
            var (messages, sent) = await call("EXEC dbo.obs_statistics_messages");
            Assert.Equal("id: 1", messages.ToString());
            Assert.Contains(3615, sent);
            Assert.Contains(3612, sent);

            // XML ON adds a result set of the plan after a statement that has one, and none after a constant; PROFILE ON adds
            // its own. So how many result sets a call returns under either depends on the plans, and OFF ends it.
            var xml = (await call("EXEC dbo.obs_statistics_xml")).Outcome.Sets;
            Assert.Equal(4, xml.Count);
            Assert.Equal("id: 1", xml[0]);
            Assert.StartsWith("Microsoft SQL Server 2005 XML Showplan: ", xml[1], StringComparison.Ordinal);
            Assert.Equal(["constant: 1", "id: 1"], xml.Skip(2));

            var profile = (await call("EXEC dbo.obs_statistics_profile")).Outcome.Sets;
            Assert.Equal(3, profile.Count);
            Assert.StartsWith("Rows,Executes,StmtText,", profile[1], StringComparison.Ordinal);
            Assert.Equal("id: 1", profile[2]);
        });
    }

    [Fact]
    public async Task Set_identity_insert_returns_nothing_lasts_until_the_procedure_returns_and_a_failure_ends_the_batch()
    {
        string[] setup = [
            "CREATE OR ALTER PROCEDURE dbo.obs_identity_on AS SET IDENTITY_INSERT dbo.obs_box ON;",
            """
            CREATE OR ALTER PROCEDURE dbo.obs_identity AS
            SET IDENTITY_INSERT dbo.obs_box ON;
            INSERT INTO dbo.obs_box (id, label) VALUES (-5, N'given');
            SELECT SCOPE_IDENTITY() AS given;
            SET IDENTITY_INSERT dbo.obs_box OFF;
            EXEC dbo.obs_identity_on;
            INSERT INTO dbo.obs_box (label) VALUES (N'next');
            SELECT COUNT(*) AS n FROM dbo.obs_box;
            DELETE FROM dbo.obs_box WHERE label <> N'one';
            """,
            """
            CREATE OR ALTER PROCEDURE dbo.obs_identity_twice AS
            SET IDENTITY_INSERT dbo.obs_box ON;
            SET IDENTITY_INSERT dbo.obs_crate ON;
            SELECT 'after' AS a;
            """,
            """
            CREATE OR ALTER PROCEDURE dbo.obs_identity_caught AS
            BEGIN TRY SET IDENTITY_INSERT dbo.obs_nothing ON; SELECT 'not reached' AS a; END TRY
            BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH
            SELECT 'after' AS a;
            """,
        ];

        await AtEachLevel([Box, .. setup], async (call, _) =>
        {
            // Nothing returned by either. SCOPE_IDENTITY gives the value written, and a callee's ON ends when it returns: the
            // caller's insert without the identity column would otherwise fail (545).
            Assert.Equal("given: -5 | n: 3", (await call("EXEC dbo.obs_identity")).Outcome.ToString());

            // ON for a second table (8107) ends the batch, the caller's statements after the call too; TRY catches one, such as
            // a table that isn't there (1088).
            var twice = (await call("EXEC dbo.obs_identity_twice; SELECT 'caller' AS c;")).Outcome;
            Assert.Empty(twice.Sets);
            Assert.Equal([8107], twice.Messages);
            Assert.Equal("caught: 1088 | a: after", (await call("EXEC dbo.obs_identity_caught")).Outcome.ToString());
        });
    }

    [Fact]
    public async Task A_ddl_statement_of_a_body_fires_a_ddl_trigger_whose_results_reach_the_caller()
    {
        // A database DDL trigger for every database event, created after the procedure, returns a row for each event that fires
        // it. ALTER TABLE … NOCHECK and CHECK CONSTRAINT fire ALTER_TABLE, and a permanent table's CREATE TABLE fires
        // CREATE_TABLE (and its DROP TABLE, DROP_TABLE); a temporary table's fires nothing, nor do SET STATISTICS and SET IDENTITY_INSERT.
        string[] setup = [
            """
            CREATE OR ALTER PROCEDURE dbo.obs_ddl AS
            SET STATISTICS XML OFF; SET STATISTICS IO ON; SET STATISTICS IO OFF;
            SET IDENTITY_INSERT dbo.obs_box ON; SET IDENTITY_INSERT dbo.obs_box OFF;
            ALTER TABLE dbo.obs_line NOCHECK CONSTRAINT ck_obs_line_qty;
            ALTER TABLE dbo.obs_line CHECK CONSTRAINT ALL;
            CREATE TABLE #made (id int);
            CREATE TABLE dbo.obs_made (id int);
            DROP TABLE dbo.obs_made;
            SELECT 'end' AS e;
            """,
        ];

        await AtEachLevel([Box, .. setup], async (call, once) =>
        {
            await once("CREATE TRIGGER obs_ddl ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS AS SELECT EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'nvarchar(100)') AS fired;");
            var fired = (await call("EXEC dbo.obs_ddl")).Outcome.ToString();
            await once("DROP TRIGGER obs_ddl ON DATABASE;");
            Assert.Equal("fired: ALTER_TABLE | fired: ALTER_TABLE | fired: CREATE_TABLE | fired: DROP_TABLE | e: end", fired);

            // ALTER FULLTEXT INDEX fires a database event of its own, and DROP LOGIN a server event, which only a trigger ON ALL
            // SERVER sees. Neither needs full-text search installed to say so.
            var events = (await call("""
                WITH up AS (
                    SELECT e.type_name AS event, e.parent_type, CAST(e.type_name AS nvarchar(4000)) AS path FROM sys.trigger_event_types AS e
                    WHERE e.type_name IN (N'ALTER_FULLTEXT_INDEX', N'DROP_LOGIN', N'ALTER_TABLE', N'CREATE_TABLE')
                    UNION ALL
                    SELECT u.event, p.parent_type, CAST(u.path + N'<' + p.type_name AS nvarchar(4000)) FROM up AS u JOIN sys.trigger_event_types AS p ON p.type = u.parent_type)
                SELECT up.path FROM up WHERE up.parent_type IS NULL ORDER BY up.event;
                """)).Outcome.ToString();
            Assert.Equal(
                "path: ALTER_FULLTEXT_INDEX<DDL_INDEX_EVENTS<DDL_TABLE_VIEW_EVENTS<DDL_DATABASE_LEVEL_EVENTS<DDL_EVENTS;"
                + "ALTER_TABLE<DDL_TABLE_EVENTS<DDL_TABLE_VIEW_EVENTS<DDL_DATABASE_LEVEL_EVENTS<DDL_EVENTS;"
                + "CREATE_TABLE<DDL_TABLE_EVENTS<DDL_TABLE_VIEW_EVENTS<DDL_DATABASE_LEVEL_EVENTS<DDL_EVENTS;"
                + "DROP_LOGIN<DDL_LOGIN_EVENTS<DDL_SERVER_SECURITY_EVENTS<DDL_SERVER_LEVEL_EVENTS<DDL_EVENTS",
                events);
        });
    }

    /// <summary>
    /// Runs <paramref name="setup"/> in a scratch database at each of <see cref="Levels"/>, then <paramref name="check"/>, whose
    /// calls each run on a connection of their own, once with <c>NOCOUNT</c> off and once on, and must agree: what each returns,
    /// by the columns of each result set, with the numbers of the informational messages the first sent. Its last argument runs a
    /// batch once, on the scratch database.
    /// </summary>
    private async Task AtEachLevel(string[] setup, Func<Func<string, Task<(CallOutcome Outcome, IReadOnlyList<int> Sent)>>, Func<string, Task>, Task> check)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);
        foreach (var level in server.Levels([.. Levels]))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            foreach (var batch in setup.Where(b => b.StartsWith("CREATE OR ALTER", StringComparison.Ordinal)))
                await scratch.ExecuteAsync(batch, token);
            await check(Call, batch => scratch.ExecuteAsync(batch, token));

            async Task<(CallOutcome Outcome, IReadOnlyList<int> Sent)> Call(string text)
            {
                (CallOutcome Outcome, IReadOnlyList<int> Sent)? first = null;
                foreach (var nocount in new[] { "OFF", "ON" })
                {
                    await using var connection = await scratch.OpenAsync(token);
                    var sent = new List<int>();
                    connection.InfoMessage += (_, e) => sent.AddRange(e.Errors.Cast<SqlError>().Where(x => x.Class <= 10).Select(x => x.Number));
#pragma warning disable CA2100 // Observation tests' own batches.
                    await using var command = new SqlCommand($"SET NOCOUNT {nocount};\n{text}", connection);
#pragma warning restore CA2100
                    var outcome = await ObservedCall.Read(command, errorsAsMessages: true, token);
                    if (first is { } before)
                    {
                        // A plan holds the run's own timings, so only the result sets' columns are compared.
                        Assert.Equal(before.Outcome.Sets.Select(Columns), outcome.Sets.Select(Columns));
                        Assert.Equal(before.Outcome.Error, outcome.Error);
                        Assert.Equal(before.Outcome.Messages, outcome.Messages);
                    }
                    else
                    {
                        first = (outcome, sent);
                    }
                }

                return first!.Value;
            }
        }

        static string Columns(string set) => set.Split(": ", 2)[0];
    }
}
