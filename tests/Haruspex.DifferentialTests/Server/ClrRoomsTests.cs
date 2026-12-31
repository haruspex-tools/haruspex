using System.Globalization;
using Xunit.Sdk;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A database of the CLR observations goes from one test to the next only as it was made: emptied of what the test made, and with
/// nothing else changed. The pool here has one room, so the next test is given the last one's unless it was dropped.
/// </summary>
public sealed class ClrRoomsTests(SqlServerFixture server) : IDisposable
{
    private readonly ClrRooms rooms = new(server, limit: 1, TimeSpan.FromMinutes(2));

    public void Dispose() => rooms.Dispose();

    [Fact]
    public async Task A_room_whose_objects_can_be_dropped_is_emptied_and_used_again()
    {
        string first;
        await using (var clr = await rooms.EnterAsync(collation: null))
        {
            first = clr.Name;
            foreach (var batch in new[]
            {
                "CREATE TYPE dbo.code FROM nvarchar(5) NOT NULL;",
                "CREATE FUNCTION dbo.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;",
                "CREATE TABLE dbo.parent (id int NOT NULL PRIMARY KEY, c AS dbo.marked(id), k dbo.code);",
                "CREATE TABLE dbo.child (id int NOT NULL REFERENCES dbo.parent (id));",
                "CREATE VIEW dbo.bound WITH SCHEMABINDING AS SELECT p.id FROM dbo.parent AS p;",
                "CREATE XML SCHEMA COLLECTION dbo.count AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"n\" type=\"xs:int\"/></xs:schema>';",
                "CREATE SEQUENCE dbo.numbers AS int START WITH 1;",
                "CREATE SYNONYM dbo.other FOR dbo.parent;",
                "CREATE PROCEDURE dbo.give AS SELECT id FROM dbo.other;",
                "EXEC sp_addextendedproperty N'note', N'kept', N'SCHEMA', N'dbo', N'TABLE', N'parent';",

                // What a test left of its own session is no matter: the room is emptied in another.
                "BEGIN TRANSACTION; CREATE TABLE dbo.unfinished (id int NOT NULL);",
            })
            {
                await clr.ExecuteAsync(batch);
            }
        }

        await using var next = await rooms.EnterAsync(collation: null);
        Assert.Equal(first, next.Name);
        Assert.Equal("n: 0", (await next.CallAsync("SELECT COUNT(*) AS n FROM sys.objects WHERE is_ms_shipped = 0;")).ToString());
    }

    /// <summary>
    /// A table the sweep of objects can't drop, and a user, which it doesn't look for: either way the next test is given another
    /// database, and the one left dirty is dropped.
    /// </summary>
    [Theory]
    [InlineData("CREATE TABLE dbo.kept (id int NOT NULL PRIMARY KEY, a datetime2 GENERATED ALWAYS AS ROW START NOT NULL, b datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (a, b)) WITH (SYSTEM_VERSIONING = ON);")]
    [InlineData("CREATE USER obs_left WITHOUT LOGIN;")]
    public async Task A_room_left_dirty_is_dropped_and_not_handed_on(string dirt)
    {
        string first;
        await using (var clr = await rooms.EnterAsync(collation: null))
        {
            first = clr.Name;
            await clr.ExecuteAsync(dirt);
        }

        await using var next = await rooms.EnterAsync(collation: null);
        Assert.NotEqual(first, next.Name);
        Assert.Equal("standing: 0", (await next.CallAsync($"SELECT COUNT(*) AS standing FROM sys.databases WHERE name = N'{first}';")).ToString());
    }

    /// <summary>
    /// Everything a test may change in a database that isn't an object in a schema shows as a difference from the room as it was
    /// made, and once it is undone nothing does.
    /// </summary>
    [Fact]
    public async Task A_change_to_a_room_s_options_users_permissions_schemas_or_assemblies_is_seen()
    {
        var token = TestContext.Current.CancellationToken;
        if (ClrAssembly.WhyNotCompiled is { } why)
            Assert.Skip(why);
        var other = ClrAssembly.Compile("Other");
        await using var room = await ClrRoom.MakeAsync(server, collation: null);
        Assert.Null(await room.EmptyAsync());

        foreach (var (change, undo) in new[]
        {
            ("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 150;", string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {server.Version.TopLevel};")),
            ("ALTER DATABASE CURRENT SET RECURSIVE_TRIGGERS ON;", "ALTER DATABASE CURRENT SET RECURSIVE_TRIGGERS OFF;"),
            ("ALTER DATABASE SCOPED CONFIGURATION SET LEGACY_CARDINALITY_ESTIMATION = ON;", "ALTER DATABASE SCOPED CONFIGURATION SET LEGACY_CARDINALITY_ESTIMATION = OFF;"),
            ("CREATE USER obs_user WITHOUT LOGIN;", "DROP USER obs_user;"),
            ("CREATE ROLE obs_role;", "DROP ROLE obs_role;"),
            ("GRANT SELECT TO public;", "REVOKE SELECT TO public;"),
            ("CREATE SCHEMA obs_schema;", "DROP SCHEMA obs_schema;"),
            ("CREATE MASTER KEY ENCRYPTION BY PASSWORD = N'Invented-1x';", "DROP MASTER KEY;"),
            ("CREATE PARTITION FUNCTION obs_parts (int) AS RANGE LEFT FOR VALUES (1);", "DROP PARTITION FUNCTION obs_parts;"),
            ("EXEC sp_addextendedproperty N'note', N'on the database';", "EXEC sp_dropextendedproperty N'note';"),
            ($"EXEC sys.sp_add_trusted_assembly {other.Hash}, N'{room.Name}'; CREATE ASSEMBLY Other FROM {other.Literal} WITH PERMISSION_SET = SAFE;", "DROP ASSEMBLY Other;"),
            ("ALTER ROLE db_datareader ADD MEMBER guest;", "ALTER ROLE db_datareader DROP MEMBER guest;"),
        })
        {
            await RunAsync(change);
            if (await room.EmptyAsync() is null)
                throw new XunitException($"Not seen: {change}");
            await RunAsync(undo);
            Assert.Null(await room.EmptyAsync());
        }

        async Task RunAsync(string batch)
        {
            await using var session = await room.SessionAsync(token);
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(token);
        }
    }
}
