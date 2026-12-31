using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>What SQL Server says of an <c>UPDATE</c> or <c>MERGE</c> that sets a column by the name of another source than its target (4104) is what haruspex warns of (docs/decisions/0296).</summary>
public class SetOfAnotherSourceObservationTests(SqlServerFixture server)
{
    private const string Date = "CAST('2020-01-01' AS date)";

    private const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, v int NULL);
        GO
        CREATE TABLE dbo.held (id int NOT NULL PRIMARY KEY, x xml NULL, g geometry NULL, v int NULL, w int NULL);
        GO
        CREATE VIEW dbo.kv AS SELECT id, v, w FROM dbo.k;
        GO
        CREATE SYNONYM dbo.sk FOR dbo.k;
        GO
        CREATE VIEW dbo.kd AS SELECT DISTINCT id, v, w FROM dbo.k;
        GO
        CREATE FUNCTION dbo.kf (@a int) RETURNS TABLE AS RETURN (SELECT id, v, w FROM dbo.k WHERE id > @a);
        """;

    /// <summary>What each <c>SET</c>, <c>{0}</c>, is written through.</summary>
    private static readonly string[] Writes =
    [
        "UPDATE dbo.k SET {0}", "UPDATE dbo.k SET {0} FROM dbo.k", "UPDATE dbo.k SET {0} FROM dbo.k AS q", "UPDATE k SET {0} FROM dbo.k JOIN dbo.o AS o ON o.id = k.id", "UPDATE dbo.kv SET {0}", "UPDATE dbo.kf(1) SET {0}",
        "UPDATE q SET {0} FROM dbo.k AS q JOIN dbo.o AS o ON o.id = q.id", "UPDATE q SET {0} FROM dbo.kv AS q JOIN dbo.o AS o ON o.id = q.id", "WITH q AS (SELECT * FROM dbo.k) UPDATE q SET {0}",
        "WITH q AS (SELECT * FROM dbo.k) UPDATE z SET {0} FROM q AS z", "UPDATE q SET {0} FROM (SELECT * FROM dbo.k) AS q", "DECLARE @t TABLE (id int, v int, w int); UPDATE @t SET {0}",
        "DECLARE @t TABLE (id int, v int, w int); UPDATE q SET {0} FROM @t AS q", "MERGE dbo.k USING dbo.o AS o ON o.id = k.id WHEN MATCHED THEN UPDATE SET {0};",
        "MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET {0};", "MERGE dbo.kv AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET {0};",
    ];

    private static readonly string[] Sets =
    [
        .. new[] { "k.v", "dbo.k.v", "q.v", "dbo.q.v", "o.v", "dbo.o.v", "x.v", "other.k.v", "[@t].v", ".v", "..v", ".k.v", ".[k].v", ".q.v", ".o.v", ".kv.v" }.SelectMany(c => new[] { $"{c} = 1", $"{c} += {Date}", $"w = {Date}, {c} = 1" }),
        "o.v = 1, o.v = 2", "w = 1, w = 2, o.v = 1", $"o.v = (SELECT {Date} + 1)",
    ];

    /// <summary>Beside the rest of the statement, and over what isn't there.</summary>
    private static readonly string[] Beside =
    [
        $"UPDATE dbo.k SET o.v = 1 WHERE v = {Date}", $"UPDATE dbo.k SET o.v = 1 OUTPUT inserted.v + {Date} AS z", $"UPDATE dbo.kd SET v = {Date}, o.v = 1", "UPDATE q SET o.v = 1 FROM (SELECT DISTINCT id, v FROM dbo.k) AS q",
        "DECLARE @d date; UPDATE dbo.k SET o.v = 1, @d = v = 1", "DECLARE @d date; UPDATE dbo.k SET @d = v = 1, o.v = 1",
        "UPDATE dbo.k SET o.v = 1; SELECT dbo.gone(1) AS z",
        "UPDATE dbo.k SET o.v = 1 WHERE v IN (SELECT 1 FROM dbo.gone)", "UPDATE dbo.gone SET o.v = 1", "CREATE TABLE #t (id int, v int); UPDATE #t SET o.v = 1",
        .. new[]
        {
            "WHEN MATCHED THEN UPDATE SET o.v = 1 WHEN NOT MATCHED THEN INSERT (v, v) VALUES (1, 1)", $"WHEN MATCHED THEN UPDATE SET o.v = 1 WHEN NOT MATCHED THEN INSERT (id) VALUES ({Date})",
            $"WHEN NOT MATCHED THEN INSERT (id) VALUES ({Date}) WHEN MATCHED THEN UPDATE SET o.v = 1", $"WHEN MATCHED AND q.v = {Date} THEN UPDATE SET o.v = 1",
            $"WHEN MATCHED THEN UPDATE SET o.v = 1 WHEN NOT MATCHED BY SOURCE AND q.v = {Date} THEN DELETE", "WHEN MATCHED THEN UPDATE SET v = 1, v = 2 WHEN NOT MATCHED BY SOURCE THEN UPDATE SET o.v = 1",
            $"WHEN MATCHED THEN UPDATE SET v = {Date} WHEN NOT MATCHED BY SOURCE THEN UPDATE SET o.v = 1", $"WHEN MATCHED THEN UPDATE SET o.v = 1 OUTPUT inserted.v + {Date} AS z",
        }.Select(w => $"MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {w};"),
        $"MERGE dbo.k AS q USING dbo.o AS o ON o.id = {Date} WHEN MATCHED THEN UPDATE SET o.v = 1;", "MERGE dbo.k AS q USING dbo.gone AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET o.v = 1;",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_column_of_another_source_than_the_target_is_refused_before_what_the_set_stores(int level) =>
        await RefusedModules.Compared(server, Schema, [.. Writes.SelectMany(w => Sets.Select(s => w.Replace("{0}", s, StringComparison.Ordinal))), .. Beside], level, least: 20);

    [Theory]
    // By the first of its names, a column of any type, whose property the last would be.
    [InlineData("UPDATE dbo.held SET g.STSrid = 1", null)]
    [InlineData("UPDATE dbo.held SET x.v = 1", "227")]
    [InlineData("UPDATE dbo.held SET g.v = 1", "6592")]
    [InlineData("UPDATE dbo.held SET w.v = 1", "4104")]
    // By a name of four parts, where the first isn't the database's, and one in full width.
    [InlineData("UPDATE dbo.k SET other.dbo.k.v = 1", "4104")]
    [InlineData("UPDATE dbo.k SET [\uFF4B].v = 1", null)]
    // After a column that isn't there, and before one.
    [InlineData("UPDATE dbo.k SET nope = 1, o.v = 1", "207")]
    [InlineData("UPDATE dbo.k SET o.v = 1, nope = 1", "4104")]
    [InlineData("MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET o.v = 1 WHEN NOT MATCHED THEN INSERT (nope) VALUES (1);", "207")]
    [InlineData("UPDATE k SET dbo.k.v = 1", null)]
    [InlineData("UPDATE dbo.kf(1) SET kf.v = 1", null)]
    // An empty name before the target's own.
    [InlineData("UPDATE dbo.k SET .k.v = 1", null)]
    [InlineData("UPDATE dbo.kv SET .kv.v = 1", null)]
    [InlineData("UPDATE dbo.k SET ..k.v = 1", null)]
    [InlineData("UPDATE dbo.k SET .dbo.k.v = 1", null)]
    [InlineData("UPDATE dbo.sk SET .sk.v = 1", null)]
    [InlineData("MERGE dbo.k USING dbo.o AS o ON o.id = k.id WHEN MATCHED THEN UPDATE SET .k.v = 1;", null)]
    // Beside a table that has no history, read for another time.
    [InlineData("UPDATE q SET o.v = 1 FROM dbo.k AS q JOIN dbo.o FOR SYSTEM_TIME ALL AS o ON o.id = q.id", "13544")]
    [InlineData("UPDATE q SET o.v = 1 FROM dbo.k AS q WHERE EXISTS (SELECT 1 FROM dbo.o FOR SYSTEM_TIME ALL)", "13544")]
    [InlineData("MERGE dbo.k AS q USING (SELECT id FROM dbo.o FOR SYSTEM_TIME ALL) AS o ON o.id = q.id WHEN MATCHED THEN UPDATE SET o.v = 1;", "13544")]
    // Beside a function that isn't there.
    [InlineData("UPDATE dbo.k SET o.v = dbo.gone(1)", "4104")]
    [InlineData("UPDATE k SET dbo.k.v = 1 FROM dbo.k AS k", "4104")]
    public async Task Where_haruspex_says_nothing_of_a_name_or_has_a_doubt_the_server_may_take_it_or_give_another_error(string update, string? error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {update}", token));
    }

    [Fact]
    public async Task A_name_of_four_parts_that_starts_with_the_database_s_own_is_taken()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        Assert.Null(await RefusedModules.FirstError(session, "DECLARE @s nvarchar(400) = N'CREATE PROCEDURE dbo.p AS UPDATE dbo.k SET ' + QUOTENAME(DB_NAME()) + N'.dbo.k.v = 1'; EXEC (@s);", token));
    }
}
