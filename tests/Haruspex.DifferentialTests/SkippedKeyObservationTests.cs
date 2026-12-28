using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which of a script's keys the server has afterwards, where the script runs without an error and may still not add them: an exit stands before the statement in its batch,
/// a transaction is rolled back, or a <c>SET</c> stops what follows. What haruspex reads as a table's key rests on it (<c>ScriptProgress</c> in Haruspex.SqlServer.Sources).
/// Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class SkippedKeyObservationTests(SqlServerFixture server)
{
    private const string Key = "ALTER TABLE dbo.g ADD CONSTRAINT k PRIMARY KEY (id);";
    private const string Unique = "ALTER TABLE dbo.g ADD CONSTRAINT k UNIQUE (id);";
    private const string Index = "CREATE UNIQUE INDEX k ON dbo.g (id);";

    /// <summary>Whether the table has a unique index once each batch of <paramref name="script"/>, separated by <c>GO</c>, has run in one session.</summary>
    private async Task<bool> HasKey(string script)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.g (id int NOT NULL);", token);
        await using (var session = await scratch.SessionAsync(token))
        {
            foreach (var batch in Separator().Split(script))
            {
                await using var command = session.Command(batch);
                await command.ExecuteNonQueryAsync(token);
            }

            // The session ends here, which rolls back what it leaves open.
        }

        await using var later = await scratch.SessionAsync(token);
        await using var count = later.Command("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.g') AND is_unique = 1;");
        return await count.ExecuteScalarAsync(token) is 1;
    }

    private const string Tables = "CREATE TABLE dbo.g (id int NOT NULL);\nGO\nCREATE TABLE dbo.tray (id int NOT NULL);\nGO\n";
    private const string Fire = "INSERT INTO dbo.tray VALUES (1);\nGO\n";
    private const string Run = "IF OBJECT_ID('dbo.load') IS NOT NULL EXEC dbo.load;\nGO\n";
    private const string LeavesOpen = "CREATE PROCEDURE dbo.load AS SET IMPLICIT_TRANSACTIONS ON; SELECT id FROM dbo.tray;";
    private const string RollsBack = "CREATE PROCEDURE dbo.load AS ROLLBACK; BEGIN TRAN;";
    private const string TriggerLeavesOpen = "CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;";

    /// <summary>
    /// A script whose module is created after the key it could undo, run on a database that <paramref name="before"/> made, and run again. An error of a batch doesn't stop the
    /// batches after it, as <c>sqlcmd</c> runs them.
    /// </summary>
    [Theory]
    [InlineData("", $"{Tables}{Fire}{Key}\nGO\n{TriggerLeavesOpen}", true, true)]
    [InlineData("", $"{Tables}{Run}{Key}\nGO\n{LeavesOpen}", true, true)]
    [InlineData("", $"{Tables}BEGIN TRAN;\nGO\n{Key}\nGO\n{Run}COMMIT;\nGO\n{RollsBack}", true, true)]
    [InlineData("", $"DROP TABLE IF EXISTS dbo.g;\nGO\n{Tables}{Fire}{Key}\nGO\n{TriggerLeavesOpen}", true, false)]
    [InlineData("", $"DROP TABLE IF EXISTS dbo.g;\nGO\n{Tables}{Run}{Key}\nGO\n{LeavesOpen}", true, false)]
    [InlineData("", $"DROP TABLE IF EXISTS dbo.g;\nGO\n{Tables}BEGIN TRAN;\nGO\n{Key}\nGO\n{Run}COMMIT;\nGO\n{RollsBack}", true, false)]
    [InlineData("", $"{Tables}ALTER TABLE dbo.g DROP CONSTRAINT IF EXISTS k;\nGO\n{Run}{Key}\nGO\n{LeavesOpen}", true, false)]
    [InlineData($"{Tables}{LeavesOpen}", $"{Tables}{Run}{Key}\nGO\n{LeavesOpen}", false, false)]
    [InlineData($"{Tables}{TriggerLeavesOpen}", $"{Fire}{Key}\nGO\nIF OBJECT_ID('dbo.fired') IS NOT NULL SET NOEXEC ON;\nGO\n{TriggerLeavesOpen}\nGO\nSET NOEXEC OFF;", false, false)]
    [InlineData($"{Tables}{TriggerLeavesOpen}\nGO\nCREATE PROCEDURE dbo.clean AS DROP TRIGGER dbo.fired;", $"{Fire}{Key}\nGO\nEXEC dbo.clean;\nGO\n{TriggerLeavesOpen}", false, false)]
    [InlineData($"{Tables}{LeavesOpen}", $"EXEC dbo.load;\nGO\n{Key}\nGO\nUSE elsewhere;\nGO\n{LeavesOpen}", false, false)]
    [InlineData($"{Tables}{TriggerLeavesOpen}", $"{Fire}IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'k') SET NOEXEC ON; {Key}\nGO\nIF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'k') SET NOEXEC ON; {Key}\nGO\n{TriggerLeavesOpen}\nGO\nSET NOEXEC OFF;", false, false)]
    public async Task A_script_run_again_with_a_module_it_creates_after_the_key(string before, string script, bool first, bool second)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var elsewhere = await server.ScratchAsync();
        await RunAsync(before);
        await RunAsync(script);
        var afterFirst = await KeyAsync();
        await RunAsync(script);

        Assert.Equal((first, second), (afterFirst, await KeyAsync()));

        async Task RunAsync(string text)
        {
            await using var session = await scratch.SessionAsync(token);
            foreach (var batch in Separator().Split(text.Replace("USE elsewhere", $"USE [{elsewhere.Name}]", StringComparison.Ordinal)).Where(b => !string.IsNullOrWhiteSpace(b)))
            {
                try
                {
                    await using var command = session.Command(batch);
                    await command.ExecuteNonQueryAsync(token);
                }
                catch (SqlException)
                {
                }
            }
        }

        async Task<bool> KeyAsync()
        {
            await using var later = await scratch.SessionAsync(token);
            await using var count = later.Command("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.g') AND is_unique = 1;");
            return await count.ExecuteScalarAsync(token) is 1;
        }
    }

    [Theory]
    [InlineData(Key)]
    [InlineData(Unique)]
    [InlineData(Index)]
    public async Task A_key_after_an_exit_or_in_a_transaction_rolled_back_is_not_there(string add)
    {
        Assert.True(await HasKey(add));
        Assert.False(await HasKey($"IF 1 = 1 RETURN; {add}"));
        Assert.False(await HasKey($"IF 1 = 1 GOTO done; {add} done:"));
        Assert.False(await HasKey($"BEGIN TRY THROW 50000, 'x', 1; END TRY BEGIN CATCH RETURN; END CATCH; {add}"));
        Assert.False(await HasKey($"BEGIN TRAN; {add} ROLLBACK;"));
        Assert.False(await HasKey($"BEGIN TRAN;\nGO\n{add}\nGO\nROLLBACK;"));
        Assert.False(await HasKey($"BEGIN TRAN; {add}"));

        // An exit ends its own batch alone, and what is committed stays.
        Assert.True(await HasKey($"RETURN;\nGO\n{add}"));
        Assert.True(await HasKey($"BEGIN TRAN; {add} COMMIT;"));
        Assert.True(await HasKey($"BEGIN TRAN;\nGO\n{add}\nGO\nCOMMIT;"));
        Assert.True(await HasKey($"{add} BEGIN TRAN; ROLLBACK;"));
        Assert.True(await HasKey($"BEGIN TRAN; ROLLBACK; {add}"));
    }

    [Theory]
    [InlineData("NOEXEC")]
    [InlineData("PARSEONLY")]
    [InlineData("FMTONLY")]
    [InlineData("SHOWPLAN_ALL")]
    [InlineData("SHOWPLAN_TEXT")]
    [InlineData("SHOWPLAN_XML")]
    public async Task A_key_after_a_set_that_stops_the_script_is_not_there(string option)
    {
        Assert.False(await HasKey($"SET {option} ON;\nGO\n{Key}"));
        Assert.True(await HasKey($"SET {option} ON;\nGO\nSET {option} OFF;\nGO\n{Key}"));
    }

    [Theory]
    [InlineData($"SET NOEXEC ON; {Key}", false)]
    [InlineData($"{Key} SET NOEXEC ON;", true)]
    [InlineData($"IF 1 = 0 SET NOEXEC ON;\nGO\n{Key}", true)]
    [InlineData($"SET NOEXEC ON;\nGO\nIF 1 = 1 SET NOEXEC OFF;\nGO\n{Key}", true)]
    [InlineData($"SET NOEXEC ON;\nGO\nIF 1 = 0 SET NOEXEC OFF;\nGO\n{Key}", true)]
    [InlineData($"BEGIN TRAN; {Key} SET NOEXEC ON; COMMIT;", false)]
    [InlineData($"SET PARSEONLY ON; {Key}", false)]
    [InlineData($"{Key} SET PARSEONLY ON;", false)]
    [InlineData($"{Key} SET PARSEONLY ON; SET PARSEONLY OFF;", true)]
    [InlineData($"IF 1 = 0 SET PARSEONLY ON;\nGO\n{Key}", false)]
    [InlineData($"RETURN; SET PARSEONLY ON;\nGO\n{Key}", false)]
    [InlineData($"SET PARSEONLY ON;\nGO\nIF 1 = 0 SET PARSEONLY OFF;\nGO\n{Key}", true)]
    [InlineData($"{Key}\nGO\nSET PARSEONLY ON;", true)]
    [InlineData($"{Key} IF 1 = 0 SET PARSEONLY ON;", false)]
    [InlineData($"SET PARSEONLY ON;\nGO\nSET PARSEONLY OFF; {Key}", true)]
    [InlineData($"SET PARSEONLY ON;\nGO\n{Key} SET PARSEONLY OFF;", true)]
    [InlineData($"IF 1 = 0 SET PARSEONLY OFF; SET PARSEONLY ON; {Key}", false)]
    [InlineData($"SET PARSEONLY ON; IF 1 = 0 SET PARSEONLY OFF; {Key}", true)]
    [InlineData($"SET PARSEONLY ON;\nGO\nRETURN; SET PARSEONLY OFF;\nGO\n{Key}", true)]
    [InlineData($"EXEC ('SET PARSEONLY ON'); {Key}", true)]
    [InlineData($"EXEC ('SET PARSEONLY ON');\nGO\n{Key}", true)]
    [InlineData($"BEGIN SET NOEXEC ON; END\nGO\n{Key}", false)]
    [InlineData($"BEGIN TRY SET NOEXEC ON; END TRY BEGIN CATCH END CATCH\nGO\n{Key}", false)]
    [InlineData($"SET NOEXEC ON;\nGO\nSET NOEXEC OFF; SET PARSEONLY ON;\nGO\nSET PARSEONLY OFF;\nGO\n{Key}", false)]
    [InlineData($"IF 1 = 1 RETURN; SET NOEXEC ON;\nGO\nBEGIN TRAN;\nGO\nSET NOEXEC OFF;\nGO\n{Key}", false)]
    [InlineData($"SET FMTONLY ON; {Key}", false)]
    [InlineData($"IF 1 = 0 SET FMTONLY ON;\nGO\n{Key}", true)]
    [InlineData($"IF 1 = 0 SET FMTONLY ON; {Key}", true)]
    [InlineData($"SET FMTONLY ON;\nGO\nIF 1 = 0 SET FMTONLY OFF;\nGO\n{Key}", true)]
    [InlineData($"SET NOEXEC, NOCOUNT ON;\nGO\n{Key}", false)]
    public async Task Where_a_set_that_stops_the_script_begins_and_ends(string script, bool there) => Assert.Equal(there, await HasKey(script));

    /// <summary>So a statement that takes a key away names the key's table, or one that a variable or an unread string may.</summary>
    [Theory]
    [InlineData("DROP TABLE dbo.other;")]
    [InlineData("ALTER TABLE dbo.other DROP CONSTRAINT k;")]
    [InlineData("DROP INDEX i ON dbo.other;")]
    public async Task A_synonym_takes_nothing_from_the_table_it_stands_for(string statement)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.g (id int NOT NULL CONSTRAINT k PRIMARY KEY, n int NOT NULL INDEX i UNIQUE);", token);
        await scratch.ExecuteAsync("CREATE SYNONYM dbo.other FOR dbo.g;", token);

        await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync(statement, token));
    }

    [GeneratedRegex("\nGO\n")]
    private static partial Regex Separator();
}
