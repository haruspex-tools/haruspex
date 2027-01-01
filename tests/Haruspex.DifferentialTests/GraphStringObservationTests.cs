using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>What the graph takes for the server's in reading a string: the parameters of its own procedures, the events that they raise, whose text a call runs, and what an event notification sets off.</summary>
public class GraphStringObservationTests(SqlServerFixture server)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_listed_system_procedure_has_the_parameters_it_is_read_by()
    {
        await using var database = await server.ScratchAsync();
        await using var session = await database.SessionAsync(Token);
        foreach (var (name, listed) in SystemProcedureNames.All.Where(l => l.Value.Parameters.Count > 0))
        {
            var has = await Names(session, $"SELECT p.name FROM sys.all_parameters AS p WHERE p.object_id = OBJECT_ID(N'sys.{name}') ORDER BY p.parameter_id;");
            Assert.Equal((name, string.Join(' ', listed.Parameters)), (name, string.Join(' ', has)));
        }
    }

    /// <summary>A trigger on the database for every event writes down each, so a call that is said to raise none writes nothing.</summary>
    [Theory]
    [InlineData("sp_rename N'apiary.hive.n', N'm', N'COLUMN'", "RENAME")]
    [InlineData("sp_addextendedproperty N'note', N'x', N'SCHEMA', N'apiary', N'TABLE', N'hive'", "CREATE_EXTENDED_PROPERTY")]
    [InlineData("sp_bindefault N'apiary.none', N'apiary.hive.n'", "BIND_DEFAULT")]
    [InlineData("sp_bindrule N'apiary.few', N'apiary.hive.n'", "BIND_RULE")]
    [InlineData("sp_tableoption N'apiary.hive', 'large value types out of row', 'on'", "ALTER_TABLE")]
    [InlineData("sp_addtype N'weight', N'int'", "CREATE_TYPE")]
    [InlineData("sp_settriggerorder N'apiary.counted', 'first', 'INSERT'", "ALTER_TRIGGER")]
    [InlineData("sp_recompile N'apiary.hive'", "")]
    [InlineData("sp_refreshview N'apiary.strong'", "")]
    [InlineData("sp_refreshsqlmodule N'apiary.strong'", "")]
    [InlineData("sp_help N'apiary.hive'", "")]
    [InlineData("sp_helptext N'apiary.strong'", "")]
    [InlineData("sp_depends N'apiary.hive'", "")]
    [InlineData("sp_spaceused N'apiary.hive'", "")]
    [InlineData("sp_columns N'hive', N'apiary'", "")]
    public async Task A_call_raises_the_event_it_is_read_by(string call, string raised)
    {
        await using var database = await server.ScratchAsync();
        foreach (var batch in (string[])
        [
            "CREATE SCHEMA apiary;", "CREATE TABLE dbo.events (id int IDENTITY NOT NULL, raised nvarchar(128) NOT NULL);", "CREATE TABLE apiary.hive (id int NOT NULL, n int NULL, note nvarchar(max) NULL);",
            "CREATE VIEW apiary.strong AS SELECT h.id FROM apiary.hive AS h;", "CREATE DEFAULT apiary.none AS 0;", "CREATE RULE apiary.few AS @n < 9;",
            "CREATE TRIGGER apiary.counted ON apiary.hive AFTER INSERT AS RETURN;",
            "CREATE TRIGGER every ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS AS INSERT dbo.events (raised) VALUES (EVENTDATA().value('(/EVENT_INSTANCE/EventType)[1]', 'nvarchar(128)'));",
            $"EXEC {call};",
        ])
        {
            await database.ExecuteAsync(batch, Token);
        }

        await using var session = await database.SessionAsync(Token);
        Assert.Equal(raised, string.Join(' ', await Names(session, "SELECT DISTINCT e.raised FROM dbo.events AS e;")));
        var name = call.Split(' ')[0];
        Assert.Equal(raised.Length > 0, SystemProcedureNames.All[name].RaisesEvent);
    }

    /// <summary>The first argument is the text and the second declares the parameters, whatever they are called.</summary>
    [Theory]
    [InlineData("EXEC sp_executesql @stmt = N'SELECT N''a''';", "a")]
    [InlineData("EXEC sp_executesql @other = N'SELECT N''a''';", "a")]
    [InlineData("EXEC sp_executesql N'SELECT @p', N'@p nvarchar(9)', N'a';", "a")]
    [InlineData("EXEC sp_executesql @stmt = N'SELECT @p', @other = N'@p nvarchar(9)', @p = N'a';", "a")]
    [InlineData("EXEC sp_executesql @params = N'SELECT N''a''', @stmt = N'@p nvarchar(9)', @p = N'b';", "a")]
    public async Task A_call_of_sp_executesql_takes_its_text_by_its_place(string sql, string expected)
    {
        await using var database = await server.ScratchAsync();
        await using var session = await database.SessionAsync(Token);

        Assert.Equal([expected], await Names(session, sql));
    }

    /// <summary>The text that a procedure of another database's <c>sys</c> runs, and one after a <c>USE</c> in it, is in the other database.</summary>
    [Theory]
    [InlineData("EXEC {0}.sys.sp_executesql N'SELECT DB_NAME()';", true)]
    [InlineData("EXEC {0}..sp_executesql N'EXEC (N''SELECT DB_NAME()'')';", true)]
    [InlineData("EXEC (N'USE {0}; SELECT DB_NAME()');", true)]
    [InlineData("EXEC (N'USE {0};'); SELECT DB_NAME();", false)]
    public async Task A_text_runs_in_the_database_that_the_call_names(string sql, bool isOther)
    {
        await using var database = await server.ScratchAsync();
        await using var other = await server.ScratchAsync();
        await using var session = await database.SessionAsync(Token);

        Assert.Equal([isOther ? other.Name : database.Name], await Names(session, sql.Replace("{0}", other.Name, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A disabled index turns off each foreign key that goes by it, and a clustered one the indexes of the views on the table. Turning it on again turns on neither. An index that no key goes by leaves
    /// both on.
    /// </summary>
    [Theory]
    [InlineData("pk", 1, 1)]
    [InlineData("ALL", 1, 1)]
    [InlineData("uq", 0, 0)]
    [InlineData("plain", 0, 0)]
    public async Task A_disabled_index_turns_off_the_keys_to_it_and_the_views_on_it(string index, int key, int view)
    {
        await using var database = await server.ScratchAsync();
        foreach (var batch in (string[])
        [
            "CREATE TABLE dbo.nest (id int NOT NULL CONSTRAINT pk PRIMARY KEY CLUSTERED, n int NOT NULL, tag int NOT NULL);",
            "CREATE UNIQUE INDEX uq ON dbo.nest (n);", "CREATE INDEX plain ON dbo.nest (tag);",
            "CREATE TABLE dbo.egg (nest_id int NOT NULL CONSTRAINT held REFERENCES dbo.nest (id) ON DELETE CASCADE);",
            "CREATE TABLE dbo.shell (n int NOT NULL CONSTRAINT other REFERENCES dbo.nest (n));",
            "CREATE VIEW dbo.nests WITH SCHEMABINDING AS SELECT id FROM dbo.nest;", "CREATE UNIQUE CLUSTERED INDEX ix ON dbo.nests (id);",
            $"ALTER INDEX {index} ON dbo.nest DISABLE;", $"ALTER INDEX {index} ON dbo.nest REBUILD;",
        ])
        {
            await database.ExecuteAsync(batch, Token);
        }

        await using var session = await database.SessionAsync(Token);
        var other = index == "plain" ? 0 : 1;

        Assert.Equal(
            [$"{key} {other} {view}"],
            await Names(session, "SELECT CONCAT((SELECT k.is_disabled FROM sys.foreign_keys AS k WHERE k.name = 'held'), ' ', (SELECT k.is_disabled FROM sys.foreign_keys AS k WHERE k.name = 'other'), ' ', (SELECT i.is_disabled FROM sys.indexes AS i WHERE i.name = 'ix'));"));
    }

    /// <summary>The rename is done though an <c>INSERT</c> takes the rows of the call.</summary>
    [Fact]
    public async Task A_rename_whose_rows_an_insert_takes_is_done()
    {
        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE TABLE dbo.nest (id int NOT NULL);", Token);
        await database.ExecuteAsync("DECLARE @t TABLE (n int); INSERT @t EXEC sp_rename 'dbo.nest', 'nook';", Token);
        await using var session = await database.SessionAsync(Token);

        Assert.Equal(["nook"], await Names(session, "SELECT t.name FROM sys.tables AS t;"));
    }

    /// <summary>
    /// What raises the event does no more than that: the server sends a message to the service's queue, and the queue runs its procedure, which writes a row. No statement of the source
    /// names the procedure but the queue's own.
    /// </summary>
    [Fact]
    public async Task A_notification_of_an_event_runs_the_queues_procedure()
    {
        await using var database = await server.ScratchAsync();
        foreach (var batch in (string[])
        [
            $"ALTER DATABASE {database.Name} SET ENABLE_BROKER WITH ROLLBACK IMMEDIATE;",
            "CREATE TABLE dbo.told (body nvarchar(max) NULL);",
            "CREATE PROCEDURE dbo.heed AS DECLARE @m TABLE (body varbinary(max) NULL); RECEIVE TOP (1) message_body FROM dbo.post INTO @m; INSERT dbo.told (body) SELECT CAST(m.body AS nvarchar(max)) FROM @m AS m;",
            "CREATE QUEUE dbo.post WITH STATUS = ON, ACTIVATION (STATUS = ON, PROCEDURE_NAME = dbo.heed, MAX_QUEUE_READERS = 1, EXECUTE AS OWNER);",
            "CREATE SERVICE watcher ON QUEUE dbo.post ([http://schemas.microsoft.com/SQL/Notifications/PostEventNotification]);",
            "CREATE EVENT NOTIFICATION told ON DATABASE FOR CREATE_TABLE TO SERVICE 'watcher', 'current database';",
            "CREATE PROCEDURE dbo.build AS CREATE TABLE dbo.comb (id int NOT NULL);",
            "EXEC dbo.build;",
        ])
        {
            await database.ExecuteAsync(batch, Token);
        }

        await using var session = await database.SessionAsync(Token);
        IReadOnlyList<string> told = [];
        for (var i = 0; i < 60 && told.Count == 0; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), Token);
            told = await Names(session, "SELECT t.body FROM dbo.told AS t WHERE t.body IS NOT NULL;");
        }

        Assert.Contains("<EventType>CREATE_TABLE</EventType>", Assert.Single(told), StringComparison.Ordinal);
        Assert.Contains("<ObjectName>comb</ObjectName>", told[0], StringComparison.Ordinal);
    }

    private static async Task<IReadOnlyList<string>> Names(DatabaseSession session, string sql)
    {
        await using var command = session.Command(sql);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var names = new List<string>();
        while (await reader.ReadAsync(Token))
            names.Add(reader.GetString(0));
        return names;
    }
}
