using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a procedure for because of a value it writes through a view, a synonym, an inline function, a CTE or a derived table is what haruspex
/// warns of (docs/decisions/0234), and which writes to a temporary table fail each call that reaches them.
/// </summary>
public class RefusedWriteObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.k (id int IDENTITY PRIMARY KEY, a int NULL, c AS a + 1, rv rowversion, bb varbinary(8) NULL, n int NULL);
        CREATE TABLE dbo.k2 (id int NOT NULL PRIMARY KEY, z int NULL, y varbinary(8) NULL);
        CREATE TABLE dbo.ver (id int NOT NULL PRIMARY KEY, a int NULL, s datetime2 GENERATED ALWAYS AS ROW START NOT NULL, e datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (s, e)) WITH (SYSTEM_VERSIONING = ON);
        GO
        CREATE VIEW dbo.plain AS SELECT id, a, c, rv, bb, n FROM dbo.k;
        GO
        CREATE VIEW dbo.starred AS SELECT * FROM dbo.k;
        GO
        CREATE VIEW dbo.part AS SELECT a, bb FROM dbo.k;
        GO
        CREATE VIEW dbo.nested AS SELECT v.a, v.bb FROM dbo.part AS v WHERE EXISTS (SELECT 1 FROM dbo.k2 AS k2);
        GO
        CREATE VIEW dbo.named (b, a) AS SELECT k.n, k.a FROM dbo.k AS k;
        GO
        CREATE VIEW dbo.beside AS SELECT a, bb, a + 1 AS e, ROW_NUMBER() OVER (ORDER BY id) AS r FROM dbo.k;
        GO
        CREATE VIEW dbo.topped AS SELECT TOP (5) id, a, bb FROM dbo.k ORDER BY id;
        GO
        CREATE VIEW dbo.paged AS SELECT id, a, bb FROM dbo.k ORDER BY id OFFSET 0 ROWS;
        GO
        CREATE VIEW dbo.joined AS SELECT k.a, k.bb, k2.z, k2.y FROM dbo.k AS k LEFT JOIN dbo.k2 AS k2 ON k2.id = k.id;
        GO
        CREATE VIEW dbo.applied AS SELECT k.a, k.bb, q.z, q.y FROM dbo.k AS k CROSS APPLY (SELECT i.z, i.y FROM dbo.k2 AS i WHERE i.id = k.id) AS q;
        GO
        CREATE VIEW dbo.paired AS SELECT k.a, k.bb, o.a AS a2, o.bb AS bb2 FROM dbo.k AS k JOIN dbo.k AS o ON o.id = k.n;
        GO
        CREATE VIEW dbo.checked AS SELECT a, bb FROM dbo.k WHERE a > 0 WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_top AS SELECT TOP (5) id, a, bb FROM dbo.k ORDER BY id WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_page AS SELECT id, a, bb FROM dbo.k ORDER BY id OFFSET 0 ROWS WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.checked_over_top AS SELECT id, a, bb FROM dbo.topped WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.over_checked_top AS SELECT id, a, bb FROM dbo.checked_over_top;
        GO
        CREATE VIEW dbo.checked_beside_top AS SELECT id, a, bb FROM dbo.k WHERE id IN (SELECT t.id FROM dbo.topped AS t) WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.top_over_checked AS SELECT TOP (5) a, bb FROM dbo.checked ORDER BY a;
        GO
        CREATE VIEW dbo.instead AS SELECT a, bb FROM dbo.k;
        GO
        CREATE TRIGGER dbo.instead_write ON dbo.instead INSTEAD OF INSERT, UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.versioned AS SELECT id, a FROM dbo.ver;
        GO
        CREATE VIEW dbo.history AS SELECT id, a FROM dbo.ver FOR SYSTEM_TIME ALL;
        GO
        CREATE VIEW dbo.once AS SELECT DISTINCT a, bb FROM dbo.k;
        GO
        CREATE VIEW dbo.over_once_first AS SELECT k.a, k.bb FROM dbo.once AS o JOIN dbo.k AS k ON k.a = o.a;
        GO
        CREATE VIEW dbo.grouped AS SELECT a, bb FROM dbo.k GROUP BY a, bb;
        GO
        CREATE VIEW dbo.computed AS SELECT a + 0 AS a, bb FROM dbo.k;
        GO
        CREATE VIEW dbo.united AS SELECT a, n FROM dbo.k UNION ALL SELECT z, id FROM dbo.k2;
        GO
        CREATE VIEW dbo.united_binary AS SELECT a, bb FROM dbo.k UNION ALL SELECT z, y FROM dbo.k2;
        GO
        CREATE SYNONYM dbo.to_table FOR dbo.k;
        GO
        CREATE SYNONYM dbo.to_view FOR dbo.part;
        GO
        CREATE FUNCTION dbo.of_n (@n int) RETURNS TABLE AS RETURN (SELECT a, bb FROM dbo.k WHERE n = @n);
        """;

    /// <summary>What each write is through; the last ten are created whatever is written, and fail when they run.</summary>
    private static readonly string[] Targets =
    [
        "dbo.plain", "dbo.starred", "dbo.part", "dbo.nested", "dbo.named", "dbo.beside", "dbo.topped", "dbo.paged", "dbo.checked", "dbo.top_over_checked", "dbo.joined", "dbo.applied", "dbo.paired", "dbo.instead", "dbo.versioned",
        "dbo.history", "dbo.once", "dbo.grouped", "dbo.computed", "dbo.united",
        "dbo.checked_top", "dbo.checked_page", "dbo.checked_over_top", "dbo.over_checked_top", "dbo.checked_beside_top",
    ];

    private const string Date = "CAST('2020-01-01' AS date)";

    /// <summary>A value an <c>int</c> column can't take, and one it can.</summary>
    private static readonly string[] Values = [Date, "1"];

    /// <summary>Errors of a write that haruspex doesn't look for: of two tables, an expression's column, a view an OUTPUT writes, an identity or computed column, and a number of values.</summary>
    private static readonly string[] Unchecked = ["4405", "4418", "4420", "4421", "270", "330", "8101", "8102", "271", "273", "213"];

    [Fact]
    public async Task A_value_written_through_another_source_is_checked_against_the_table_s_column() =>
        await Compared([.. Targets.SelectMany(t => Values.SelectMany(v => new[]
        {
            $"UPDATE {t} SET a = {v}", $"INSERT {t} (a) VALUES ({v})", $"INSERT {t} (a) SELECT {v}", $"UPDATE q SET a = {v} FROM {t} AS q", $"DELETE dbo.k2 OUTPUT {v} INTO {t} (a)",
            $"MERGE {t} AS w USING dbo.k2 AS s ON s.id = w.a WHEN MATCHED THEN UPDATE SET a = {v} WHEN NOT MATCHED THEN INSERT (a) VALUES (1);", $"MERGE {t} AS w USING dbo.k2 AS s ON s.id = w.a WHEN NOT MATCHED THEN INSERT (a) VALUES ({v});",
        }))], least: 131);

    [Fact]
    public async Task Nothing_is_said_of_a_write_through_a_view_that_may_not_be_created()
    {
        // The server creates it, but of a form that isn't on the list of those surely created (docs/decisions/0260).
        const string Doubted = "dbo.united_binary";
        string[] writes =
        [
            // The server doesn't read what an UPDATE sets through a view of a UNION.
            $"UPDATE {Doubted} SET a = 1 WHERE a = CAST(1 AS date)", $"UPDATE TOP (CAST(1 AS date)) {Doubted} SET a = 1", $"INSERT {Doubted} (a) VALUES (CAST(1 AS date))", $"DELETE {Doubted} WHERE a = CAST(1 AS date)",
            $"MERGE {Doubted} AS q USING dbo.k2 AS s ON s.id = CAST(1 AS date) WHEN MATCHED THEN DELETE;",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        string[] definitions = [.. writes.Select((w, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {w}"))];
        foreach (var definition in definitions)
            Assert.Equal((definition, "529"), (definition, await RefusedModules.FirstError(session, definition, token)));
        Assert.Empty(RefusedModules.Warned(Schema, definitions, 170));
    }

    [Fact]
    public async Task A_value_written_through_a_cte_or_derived_table_is_checked_against_the_table_s_column()
    {
        string[] queries =
        [
            "SELECT k.a, k.bb FROM dbo.k AS k", "SELECT * FROM dbo.k AS k", "SELECT (k.a) AS a FROM dbo.k AS k", "SELECT TOP (1) k.a FROM dbo.k AS k ORDER BY k.id", "SELECT k.a, k2.z FROM dbo.k AS k JOIN dbo.k2 AS k2 ON k2.id = k.id", "SELECT i.n AS a FROM (SELECT * FROM dbo.k) AS i",
            "SELECT s.a FROM dbo.part AS s", "SELECT f.a FROM dbo.of_n(1) AS f", "SELECT t.a FROM @t AS t",
            "SELECT DISTINCT k.a FROM dbo.k AS k", "SELECT MAX(k.a) AS a FROM dbo.k AS k GROUP BY k.n", "SELECT k.a FROM dbo.k AS k GROUP BY k.a", "SELECT v.a FROM dbo.ver AS v", "SELECT v.a FROM dbo.ver FOR SYSTEM_TIME ALL AS v", "SELECT k.a FROM dbo.nowhere AS k",
        ];
        await Compared(
            [
                .. queries.SelectMany(q => Values.SelectMany(v => new[]
                {
                    $"DECLARE @t TABLE (a int); WITH q AS ({q}) UPDATE q SET a = {v}", $"DECLARE @t TABLE (a int); WITH q AS ({q}) INSERT q (a) VALUES ({v})", $"DECLARE @t TABLE (a int); WITH q AS ({q}) UPDATE w SET a = {v} FROM q AS w",
                    $"DECLARE @t TABLE (a int); UPDATE q SET a = {v} FROM ({q}) AS q",
                })),
                $"WITH q (b, a) AS (SELECT a, bb FROM dbo.k) UPDATE q SET a = {Date}", $"WITH q (b, a) AS (SELECT a, bb FROM dbo.k) UPDATE q SET b = {Date}", $"WITH q (b, a) AS (SELECT a, bb FROM dbo.k) UPDATE q SET a = 1, b = 2",
                $"WITH k2 AS (SELECT a AS z FROM dbo.k) UPDATE k2 SET z = {Date}", $"UPDATE dbo.of_n(1) SET a = {Date}", "UPDATE dbo.of_n(1) SET a = 1", $"UPDATE part SET a = {Date} FROM dbo.part",
                $"DECLARE @i TABLE (id int IDENTITY, a int); WITH q AS (SELECT * FROM @i) INSERT q VALUES ({Date})", "DECLARE @i TABLE (id int IDENTITY, a int); WITH q AS (SELECT * FROM @i) INSERT q VALUES (1)",
                "DECLARE @v TABLE (s varchar(9)); UPDATE q SET s = CAST(NULL AS xml) FROM (SELECT v.s FROM @v AS v) AS q", "DECLARE @v TABLE (s varchar(9)); UPDATE q SET s = CAST(NULL AS xml) FROM (SELECT v.s COLLATE Latin1_General_BIN2 AS s FROM @v AS v) AS q",
                $"WITH q (a, l) AS (SELECT a, 1 FROM dbo.k UNION ALL SELECT q.a, q.l + 1 FROM q WHERE q.l < 3) UPDATE q SET a = {Date}",
            ],
            least: 50);
    }

    [Theory]
    [InlineData("SELECT DISTINCT k.a FROM dbo.k AS k", "a = 1", null, "4403", "4418")]
    [InlineData("SELECT k.a FROM dbo.k AS k GROUP BY k.a", "a = 1", null, "4403", "4418")]
    [InlineData("SELECT k.a + 1 AS a FROM dbo.k AS k", "a = 1", null, "4406", "4421")]
    [InlineData("SELECT v.a FROM dbo.ver FOR SYSTEM_TIME ALL AS v", "a = 1", null, "4406", "4421")]
    [InlineData("SELECT k.a, k2.z FROM dbo.k AS k JOIN dbo.k2 AS k2 ON k2.id = k.id", "a = 1, z = 1", "4405", null, "4420")]
    public async Task What_can_not_be_written_through_fails_when_it_runs_and_through_a_derived_table_is_refused(string query, string set, string? created, string? run, string derived)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync($"CREATE VIEW dbo.v AS {query}", token);
        await scratch.ExecuteAsync($"CREATE FUNCTION dbo.f () RETURNS TABLE AS RETURN ({query})", token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in server.Levels(100, 160, 170))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var write in new[] { $"UPDATE dbo.v SET {set}", $"UPDATE dbo.f() SET {set}", $"WITH q AS ({query}) UPDATE q SET {set}" })
            {
                Assert.Equal((level, write, created), (level, write, await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.p AS {write}", token)));
                if (created is null)
                    Assert.Equal((level, write, run), (level, write, await RefusedModules.FirstError(session, "EXEC dbo.p", token)));
            }

            Assert.Equal((level, derived), (level, await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.q AS UPDATE q SET {set} FROM ({query}) AS q", token)));
        }
    }

    [Fact]
    public async Task What_an_update_sets_and_a_write_s_output_are_read_only_where_the_write_can_be_made_through_its_target()
    {
        // The rest of the statement is read whatever the target is, and so is what a MERGE's UPDATE sets.
        const string Bad = "CAST(1 AS date)";
        string[] forms =
        [
            $"UPDATE q SET a = {Bad}", $"UPDATE q SET @i = {Bad}", "UPDATE q SET a = 1, a = 2", "UPDATE q SET @i = (SELECT k2.id, k2.id FROM dbo.k2 FOR XML RAW)", $"UPDATE q SET a = 1 OUTPUT {Bad}", $"UPDATE q SET a = 1 OUTPUT {Date} INTO @t (a)",
            $"INSERT q (a) OUTPUT {Bad} VALUES (1)", "INSERT q (a) OUTPUT 1, 2 INTO @t (a, a) VALUES (1)", $"DELETE q OUTPUT {Bad}", $"DELETE q OUTPUT {Date} INTO @t (a)", "DELETE q OUTPUT 1, 2 INTO @t (a, a)",
            $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN DELETE OUTPUT {Bad};", $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = 1 OUTPUT {Bad};",
            $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN DELETE WHEN NOT MATCHED BY SOURCE THEN UPDATE SET a = 1 OUTPUT {Bad};", $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = 1 WHEN NOT MATCHED BY SOURCE THEN DELETE OUTPUT {Bad};",
            $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN DELETE WHEN NOT MATCHED THEN INSERT (a) VALUES (1) OUTPUT {Bad};", $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET @i = 1 OUTPUT {Bad};", $"MERGE q USING dbo.k2 AS s ON s.id = 1 WHEN MATCHED THEN UPDATE SET a = {Bad};",
            $"UPDATE q SET a = 1 WHERE a = {Bad}", $"UPDATE TOP ({Bad}) q SET a = 1", $"INSERT q (a) VALUES ({Bad})", $"INSERT q (a) SELECT {Bad}", $"DELETE q WHERE a = {Bad}", $"MERGE q USING dbo.k2 AS s ON s.id = {Bad} WHEN MATCHED THEN DELETE;", "UPDATE q SET a = 1", "DELETE q OUTPUT 1 INTO @t (a)",
        ];
        string[] queries =
        [
            "SELECT k.a, k.bb FROM dbo.k AS k", "SELECT DISTINCT k.a FROM dbo.k AS k", "SELECT k.a FROM dbo.k AS k GROUP BY k.a", "SELECT k.a FROM dbo.k AS k GROUP BY k.a HAVING k.a > 1", "SELECT MAX(k.a) AS a FROM dbo.k AS k", "SELECT k.a FROM dbo.k AS k UNION ALL SELECT k2.z FROM dbo.k2 AS k2",
            "SELECT k.a + 0 AS a, k.bb FROM dbo.k AS k", "SELECT k.a, k2.z FROM dbo.k AS k JOIN dbo.k2 AS k2 ON k2.id = k.id", "SELECT i.a FROM (SELECT DISTINCT k.a FROM dbo.k AS k) AS i", "SELECT k.a, i.z FROM dbo.k AS k JOIN (SELECT DISTINCT k2.z FROM dbo.k2 AS k2) AS i ON i.z = k.id",

            // Where no column is named, the server goes by the first source as it is written.
            "SELECT k.a FROM dbo.once AS o JOIN dbo.k AS k ON k.a = o.a", "SELECT k.a FROM dbo.grouped AS o RIGHT JOIN dbo.k AS k ON k.a = o.a", "SELECT k.a FROM dbo.k AS k RIGHT JOIN dbo.once AS o ON k.a = o.a", "SELECT k.a FROM dbo.checked_top AS o, dbo.k AS k",
            "SELECT k.a FROM (dbo.once AS o JOIN dbo.k2 AS k2 ON k2.id = o.a) JOIN dbo.k AS k ON k.a = o.a", "SELECT k.a FROM dbo.k2 AS k2 JOIN (dbo.once AS o JOIN dbo.k AS k ON k.a = o.a) ON k2.id = o.a", "SELECT k.a FROM (SELECT DISTINCT i.z FROM dbo.k2 AS i) AS o JOIN dbo.k AS k ON k.a = o.z",
            "SELECT k.a FROM (SELECT i.z FROM dbo.k2 AS i UNION SELECT 1) AS o JOIN dbo.k AS k ON k.a = o.z", "SELECT k.a FROM (SELECT MAX(i.z) AS z FROM dbo.k2 AS i) AS o JOIN dbo.k AS k ON k.a = o.z", "SELECT k.a FROM (VALUES (1)) AS o (z) JOIN dbo.k AS k ON k.a = o.z",
            "SELECT k.a FROM (SELECT TOP (1) 1 AS z FROM dbo.k2 AS i ORDER BY MAX(i.z)) AS o JOIN dbo.k AS k ON k.a = o.z", "SELECT k.a FROM (SELECT 1 AS z FROM dbo.k2 AS i ORDER BY COUNT(*) OFFSET 0 ROWS) AS o JOIN dbo.k AS k ON k.a = o.z",
            "SELECT k.a FROM (SELECT TOP (1) 1 AS z FROM dbo.k2 AS i ORDER BY i.z) AS o JOIN dbo.k AS k ON k.a = o.z",
            "SELECT k.a FROM (SELECT TOP (1) i.z FROM dbo.k2 AS i) AS o JOIN dbo.k AS k ON k.a = o.z", "SELECT k.a FROM (SELECT i.z + 0 AS z FROM dbo.k2 AS i) AS o JOIN dbo.k AS k ON k.a = o.z",
            "SELECT i.a FROM (SELECT k.a FROM dbo.once AS o JOIN dbo.k AS k ON k.a = o.a) AS i JOIN dbo.k2 AS k2 ON k2.id = i.a", "SELECT k.a FROM dbo.once AS o CROSS APPLY (SELECT j.a FROM dbo.k AS j WHERE j.a = o.a) AS k", "SELECT k.a FROM dbo.over_once_first AS o JOIN dbo.k AS k ON k.a = o.a",
        ];
        string[] sources = ["dbo.part", "dbo.checked_top", "dbo.over_checked_top", "dbo.once", "dbo.over_once_first", "dbo.grouped", "dbo.united", "dbo.computed", "dbo.joined", "dbo.of_n(1)"];
        const string Declared = "DECLARE @i int; DECLARE @t TABLE (a int);";
        await Compared(
            [
                // A DELETE through a table joined to a VALUES is refused for its OUTPUT, and not looked for (docs/decisions/0234).
                .. queries.SelectMany(q => forms.Where(f => !q.Contains("(VALUES", StringComparison.Ordinal) || !f.StartsWith("DELETE q OUTPUT", StringComparison.Ordinal)).Select(f => $"{Declared} WITH q AS ({q}) {f}")),
                .. sources.SelectMany(t => forms.Select(f => $"{Declared} {AimedAt(f, t)}")),
            ],
            least: 150);

        static string AimedAt(string form, string target) =>
            form.StartsWith("MERGE q ", StringComparison.Ordinal) ? form.Replace("MERGE q ", $"MERGE {target} AS q ", StringComparison.Ordinal) : form.Replace(" q ", $" {target} ", StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_write_of_several_columns_through_a_view_is_checked_in_their_order() =>
        await Compared(
            [
                $"INSERT dbo.part VALUES ({Date}, 0x01)", "INSERT dbo.part VALUES (1, 0x01)", $"INSERT dbo.part VALUES ({Date})", "INSERT dbo.part (a, bb) SELECT 1, 'x'", $"INSERT dbo.named VALUES (1, {Date})", "INSERT dbo.topped VALUES (1, 0x01)", $"INSERT dbo.topped VALUES ({Date}, 0x01)",
                $"INSERT dbo.topped VALUES (1, {Date}, 0x01)", "INSERT dbo.plain VALUES (1, 1, 0x01, 1, 1)", $"INSERT dbo.joined VALUES ({Date}, 0x01, 1, 0x01)", $"INSERT dbo.beside VALUES ({Date}, 0x01, 1, 1)",
                $"UPDATE dbo.joined SET a = {Date}, z = 1", $"UPDATE dbo.joined SET z = {Date}", $"UPDATE dbo.paired SET a2 = {Date}", $"UPDATE dbo.paired SET a = {Date}, a2 = 1", $"UPDATE dbo.beside SET e = 1, a = {Date}", $"UPDATE dbo.beside SET a = {Date}, e = 1",
                $"UPDATE dbo.plain SET id = 1, a = {Date}", $"UPDATE dbo.plain SET c = 1, a = {Date}", $"INSERT dbo.plain (id, a) VALUES (1, {Date})", $"INSERT dbo.plain (c, a) VALUES (1, {Date})", $"INSERT dbo.plain (rv, a) VALUES (0x01, {Date})", "UPDATE dbo.part SET a = 1, a = 2",
                $"UPDATE dbo.part SET a = {Date}, a = 2", $"UPDATE dbo.part SET a = 1, a = {Date}",
                "UPDATE dbo.part SET a = 1, bb = 0x01", "INSERT dbo.part (bb, a) VALUES (0x01, 1)", "INSERT dbo.part VALUES (DEFAULT, 0x01)", "INSERT dbo.part (a) VALUES ('1')", "UPDATE dbo.plain SET a = 1", "UPDATE dbo.joined SET a = 1",
            ],
            least: 6);

    [Fact]
    public async Task A_value_written_through_a_synonym_is_refused_and_not_warned_of()
    {
        // What a synonym stands for can change on its own, so it counts as an object that may not be there (docs/decisions/0225).
        string[] writes =
        [
            $"UPDATE dbo.to_table SET a = {Date}", $"INSERT dbo.to_table (a) VALUES ({Date})", $"DELETE dbo.k2 OUTPUT {Date} INTO dbo.to_table (a)", $"UPDATE dbo.to_view SET a = {Date}", $"INSERT dbo.to_view (a) VALUES ({Date})", $"UPDATE q SET a = {Date} FROM dbo.to_table AS q",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        string[] definitions = [.. writes.Select((w, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {w}"))];
        foreach (var definition in definitions)
            Assert.Equal((definition, "206"), (definition, await RefusedModules.FirstError(session, definition, token)));
        Assert.Empty(RefusedModules.Warned(Schema, definitions, 170));
    }

    /// <summary>What gives one column of a table two names, and what stands between it and the table.</summary>
    private const string Renamed = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL, c AS v + 1, rv rowversion);
        CREATE TABLE dbo.i (id int IDENTITY PRIMARY KEY, v int NULL, w int NULL);
        CREATE TABLE dbo.k2 (id int NOT NULL PRIMARY KEY, z int NULL);
        GO
        CREATE TRIGGER dbo.k2_instead ON dbo.k2 INSTEAD OF INSERT, UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.two AS SELECT id, v, v AS v2, w, c, rv FROM dbo.k;
        GO
        CREATE VIEW dbo.twice AS SELECT id, v, v2, w FROM dbo.two;
        GO
        CREATE VIEW dbo.starred AS SELECT * FROM dbo.twice;
        GO
        CREATE VIEW dbo.numbered AS SELECT id, id AS id2, v, v AS v2, w FROM dbo.i;
        GO
        CREATE VIEW dbo.table_trigger AS SELECT id, z AS v, z AS v2, z AS w FROM dbo.k2;
        GO
        CREATE VIEW dbo.on_insert AS SELECT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE TRIGGER dbo.on_insert_t ON dbo.on_insert INSTEAD OF INSERT AS RETURN;
        GO
        CREATE VIEW dbo.over_on_insert AS SELECT id, v, v2, w FROM dbo.on_insert;
        GO
        CREATE VIEW dbo.on_update AS SELECT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE TRIGGER dbo.on_update_t ON dbo.on_update INSTEAD OF UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.on_delete AS SELECT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE TRIGGER dbo.on_delete_t ON dbo.on_delete INSTEAD OF DELETE AS RETURN;
        GO
        CREATE VIEW dbo.on_all AS SELECT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE TRIGGER dbo.on_all_t ON dbo.on_all INSTEAD OF INSERT, UPDATE, DELETE AS RETURN;
        GO
        CREATE VIEW dbo.single AS SELECT id, v, w FROM dbo.k;
        GO
        CREATE TRIGGER dbo.single_t ON dbo.single INSTEAD OF INSERT, UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.doubled AS SELECT id, v, v AS v2, w FROM dbo.single;
        GO
        CREATE VIEW dbo.doubled_apart AS SELECT id, v, v AS v2, w FROM dbo.single;
        GO
        CREATE TRIGGER dbo.doubled_apart_t ON dbo.doubled_apart INSTEAD OF INSERT, UPDATE AS RETURN;
        GO
        CREATE VIEW dbo.joined AS SELECT k.id, k.v, k.v AS v2, k.w, k2.z FROM dbo.k AS k JOIN dbo.k2 AS k2 ON k2.id = k.id;
        GO
        CREATE VIEW dbo.itself AS SELECT k.id, k.v, o.v AS v2, k.w FROM dbo.k AS k JOIN dbo.k AS o ON o.id = k.id;
        GO
        CREATE VIEW dbo.checked AS SELECT id, v, v AS v2, w FROM dbo.k WHERE v > 0 WITH CHECK OPTION;
        GO
        CREATE VIEW dbo.topped AS SELECT TOP (5) id, v, v AS v2, w FROM dbo.k ORDER BY id;
        GO
        CREATE VIEW dbo.once AS SELECT DISTINCT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE VIEW dbo.united AS SELECT id, v, v AS v2, w FROM dbo.k UNION ALL SELECT id, z, z, z FROM dbo.k2;
        GO
        CREATE FUNCTION dbo.inline_f() RETURNS TABLE AS RETURN SELECT id, v, v AS v2, w FROM dbo.k;
        GO
        CREATE SYNONYM dbo.other_two FOR dbo.two;
        GO
        CREATE SYNONYM dbo.other_k FOR dbo.k;
        """;

    /// <summary>Errors of a write that isn't checked: values too few or too many, a computed column, two tables, a trigger for one action of a MERGE and not another, and identity columns.</summary>
    private static readonly string[] BesideATwice = ["109", "110", "120", "207", "213", "271", "273", "1077", "4405", "5316", "8101", "8102", "13544"];

    private static readonly string[] Lists = ["v, v", "v, v2", "v2, V", "v, w", "v, w, v2"];

    private const string Matching = "AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET";

    private const string Missing = "AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN NOT MATCHED THEN INSERT";

    /// <summary>
    /// One column stored twice is refused through a view, an inline function or a CTE too, and by the two names one gives it, but where a trigger runs instead of the write and its view tells the two apart.
    /// </summary>
    [Fact]
    public async Task A_column_stored_twice_through_another_source_is_refused_unless_a_trigger_runs_instead()
    {
        string[] sources =
        [
            "dbo.two", "dbo.twice", "dbo.starred", "dbo.numbered", "dbo.table_trigger", "dbo.on_insert", "dbo.over_on_insert", "dbo.on_update", "dbo.on_delete", "dbo.on_all", "dbo.doubled", "dbo.doubled_apart", "dbo.joined", "dbo.itself", "dbo.checked", "dbo.topped", "dbo.inline_f()",
        ];
        string[] queries =
        [
            "SELECT id, v, v AS v2, w FROM dbo.k", "SELECT * FROM dbo.twice", "SELECT id, v, v2, w FROM dbo.on_all", "SELECT id, v, v AS v2, w FROM dbo.single", "SELECT id, v, v AS v2, w FROM dbo.doubled_apart", "SELECT id, v, (v) AS v2, w FROM dbo.k WHERE v IN (SELECT z FROM dbo.k2)",
        ];
        List<string> statements = [.. sources.SelectMany(s => Writes("", s)), .. queries.SelectMany(q => Writes($"WITH q AS ({q}) ", "q"))];

        string[] unwritable = ["dbo.once", "dbo.united"];

        // Through these the server creates every write but a MERGE's INSERT that names a column twice.
        statements.AddRange(unwritable.SelectMany(s => Writes("", s)));
        statements.AddRange(
        [
            "UPDATE x SET v = 1, v2 = 2 FROM dbo.two AS x JOIN dbo.k2 AS b ON b.id = x.id", "UPDATE x SET v = 1, v2 = 2 FROM dbo.on_update AS x", "UPDATE x SET x.v = 1, x.v2 = 2 FROM dbo.two AS x", "UPDATE q SET v = 1, v2 = 2 FROM (SELECT v, v AS v2 FROM dbo.k) AS q",
            "UPDATE f SET v = 1, v2 = 1 FROM dbo.inline_f() AS f", "WITH q (a, b) AS (SELECT v, v FROM dbo.inline_f()) UPDATE q SET a = 1, b = 1", "WITH q AS (SELECT 1 AS a) INSERT INTO dbo.k (v, v) VALUES (1, 1)", "WITH q AS (SELECT 1 AS a) INSERT INTO dbo.two (v, v2) VALUES (1, 1)",
            $"WITH q AS (SELECT id, v, v AS v2 FROM dbo.single) INSERT INTO q (v, id, v2) SELECT 1, 1, {Date}", $"WITH q AS (SELECT id, v, v AS v2 FROM dbo.single) UPDATE q SET v = 1, v2 = {Date}", "UPDATE q SET v = 1, v2 = 2 FROM (SELECT v, v AS v2 FROM dbo.single) AS q",
            "INSERT INTO dbo.two (v, v2) SELECT 1, 1", "INSERT INTO dbo.two (v, v2) SELECT 1", "INSERT INTO dbo.two (v, v2) DEFAULT VALUES", "INSERT INTO dbo.on_delete SELECT 1, 1, 1, 1", "INSERT INTO dbo.on_delete DEFAULT VALUES", "WITH q (a, b) AS (SELECT v, v FROM dbo.k) INSERT INTO q VALUES (1, 1)",
            $"MERGE dbo.two {Missing} (v, v2) DEFAULT VALUES;", $"MERGE dbo.on_delete {Missing} DEFAULT VALUES;", $"MERGE dbo.on_delete {Matching} v = 1 WHEN NOT MATCHED THEN INSERT DEFAULT VALUES;", $"MERGE dbo.on_insert {Missing} DEFAULT VALUES;",
            $"MERGE dbo.two {Matching} v = 1 WHEN NOT MATCHED BY SOURCE THEN UPDATE SET v2 = 1;", $"MERGE dbo.two {Matching} v = 1 WHEN NOT MATCHED BY SOURCE THEN UPDATE SET v = 1;", "DECLARE @n int; UPDATE dbo.two SET @n = v = 1, v2 = 2", "INSERT TOP (1) INTO dbo.two (v, v2) VALUES (1, 1)",
            "DECLARE @t TABLE (id int IDENTITY, v int); WITH q (id, a, b) AS (SELECT id, v, v FROM @t) INSERT INTO q (a, b) VALUES (1, 1)", "DECLARE @t TABLE (id int IDENTITY, v int); WITH q (id, a, b) AS (SELECT id, v, v FROM @t) INSERT INTO q (id, a, b) VALUES (1, 1, 1)",
            "DECLARE @t TABLE (id int IDENTITY, v int); WITH q (id, a, b) AS (SELECT id, v, v FROM @t) INSERT INTO q (a, b, id) VALUES (1, 1, 1)", "DECLARE @t TABLE (id int IDENTITY, v int); WITH q (id, a, b) AS (SELECT id, v, v FROM @t) UPDATE q SET a = 1, b = 1",
        ]);

        // In their order among a value the column can't store, a column the server fills itself and an identity column.
        (string Table, string Again)[] pairs = [("dbo.two", "v"), ("dbo.two", "v2"), ("dbo.k", "v")];
        statements.AddRange(pairs.SelectMany(p => Ordered(p.Table, p.Again)));
        statements.AddRange(["INSERT INTO dbo.numbered (id, id2) VALUES (1, 1)", "UPDATE dbo.numbered SET id = 1, id2 = 1", "UPDATE dbo.numbered SET v = 1, v2 = 1, id = 1", "INSERT INTO dbo.numbered (id, v, v2) VALUES (1, 1, 1)", "INSERT INTO dbo.numbered VALUES (1, 1, 1)"]);

        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Renamed, statements, level, least: 150, BesideATwice);

        static IEnumerable<string> Writes(string with, string target) =>
            from columns in Lists
            let set = string.Join(" = 1, ", columns.Split(", ")) + " = 1"
            let values = string.Join(", ", columns.Split(", ").Select(_ => "1"))
            from write in new[]
            {
                $"INSERT INTO {target} ({columns}) VALUES ({values})", $"UPDATE {target} SET {set}", $"MERGE {target} {Matching} {set};", $"MERGE {target} {Missing} ({columns}) VALUES ({values});",
                $"MERGE {target} {Matching} {columns.Split(", ")[0]} = 1 WHEN NOT MATCHED THEN INSERT ({columns.Split(", ")[1]}) VALUES (1);",
            }
            select with + write;

        static IEnumerable<string> Ordered(string t, string again) =>
        [
            $"INSERT INTO {t} (v, c, {again}) VALUES (1, 1, 1)", $"INSERT INTO {t} (v, {again}, c) VALUES (1, 1, 1)", $"INSERT INTO {t} (v, rv, {again}) VALUES (1, 1, 1)", $"INSERT INTO {t} (v, {again}, rv) VALUES (1, 1, 1)",
            $"INSERT INTO {t} (v, {again}) SELECT {Date}, 1", $"INSERT INTO {t} (v, {again}) SELECT 1, {Date}", $"INSERT INTO {t} (v, {again}, w) SELECT 1, 1, {Date}", $"INSERT INTO {t} (w, v, {again}) SELECT {Date}, 1, 1", $"INSERT INTO {t} (v, {again}) SELECT 1, 1 / {Date}",
            $"INSERT INTO {t} (v, {again}) OUTPUT inserted.id + {Date} AS z VALUES (1, 1)", $"UPDATE {t} SET v = 1, {again} = 1, c = 1", $"UPDATE {t} SET v = 1, {again} = 1, rv = 1", $"UPDATE {t} SET v = {Date}, {again} = 1", $"UPDATE {t} SET v = 1, {again} = {Date}",
            $"UPDATE {t} SET v = 1, {again} = 1, w = {Date}", $"UPDATE {t} SET v = 1, {again} = 1 OUTPUT inserted.id + {Date} AS z", $"UPDATE {t} SET v = 1, {again} = (SELECT 1 / {Date})", $"MERGE {t} {Missing} (v, c, {again}) VALUES (1, 1, 1);", $"MERGE {t} {Missing} (rv, v, {again}) VALUES (1, 1, 1);",
            $"MERGE {t} {Missing} (v, {again}, w) VALUES (1, 1, {Date});", $"MERGE {t} {Missing} (v, {again}) VALUES (1, 1) OUTPUT inserted.id + {Date} AS z;", $"MERGE {t} {Matching} v = 1, {again} = 1, w = {Date};", $"MERGE {t} {Matching} v = {Date}, {again} = 1;",
        ];
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_merge_s_insert_that_names_a_column_twice_is_refused_by_the_names_alone(int level)
    {
        string[] queries =
        [
            "SELECT DISTINCT id, v, w FROM dbo.k", "SELECT id, v + 0 AS v, w FROM dbo.k", "SELECT MAX(id) AS id, v, w FROM dbo.k GROUP BY v, w", "SELECT 1 AS id, 1 AS v, 1 AS w", "SELECT * FROM (VALUES (1, 1, 1)) AS x (id, v, w)",
            "SELECT i.* FROM (SELECT DISTINCT id, v, w FROM dbo.k) AS i", "SELECT k.id, k.v, k2.z AS w FROM dbo.k AS k JOIN dbo.k2 AS k2 ON k2.id = k.id", "SELECT id, v, w FROM dbo.k UNION ALL SELECT id, z, z FROM dbo.k2",
            "SELECT id, v COLLATE Latin1_General_BIN2 AS v, w FROM dbo.words",
        ];

        // Refused for itself: two columns of one name (8156), one without a name (8155), a clash inside it (206) and a column that isn't there (207). What else names a column that isn't there is left out.
        string[] beside =
        [
            "SELECT id, v, w, w FROM dbo.k", "SELECT id, v, w, 1 FROM dbo.k", $"SELECT id, v, 1 + {Date} AS w FROM dbo.k", "SELECT id, v, nope AS w FROM dbo.k",
        ];
        (string Listed, string Given)[] lists = [("v, v", "1, 1"), ("v, w", "1, 1"), ("v, V", "1, 1"), ("id, [v], v", "1, 1, 1"), ("v, v", "1"), ("v, v", "1, 1, 1"), ("v, v, nope", "1, 1, 1"), ("v, v", $"1, {Date}"), ("v, v", $"1, 1 + {Date}")];
        string[] sources = ["dbo.once", "dbo.united", "dbo.joined"];
        const string Rows = Renamed + "\nGO\nCREATE TABLE dbo.words (id int NOT NULL, v varchar(9) NULL, w int NULL);";
        await RefusedModules.Compared(
            server,
            Rows,
            [
                .. queries.Concat(beside).SelectMany(q => lists.Where(l => !beside.Contains(q) || !l.Listed.Contains("nope", StringComparison.Ordinal)).Select(l => $"WITH q AS ({q}) MERGE q {Missing} ({l.Listed}) VALUES ({l.Given});")),
                .. sources.SelectMany(s => lists.Select(l => $"MERGE {s} {Missing} ({l.Listed}) VALUES ({l.Given});")),
                $"WITH q AS (SELECT id, v, w FROM dbo.k UNION ALL SELECT q.id, q.v, q.w + 1 FROM q WHERE q.w < 3) MERGE q {Missing} (v, v) VALUES (1, 1);",
                $"MERGE dbo.once {Missing} (v, v) DEFAULT VALUES;", $"MERGE dbo.once {Matching} v = {Date} WHEN NOT MATCHED THEN INSERT (v, v) VALUES (1, 1);",
                "DECLARE @t TABLE (id int IDENTITY, v int); WITH q AS (SELECT id, v + 0 AS v FROM @t) MERGE q AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN NOT MATCHED THEN INSERT (v, v, id) VALUES (1, 1, 1);",
            ],
            level,
            least: 10,
            BesideATwice);
    }

    /// <summary>
    /// A MERGE's two names of one column are found once every value is bound, and what one of them can't store may come first, by no rule found, so the 264 named is the one the server gives once that other fault is taken out.
    /// </summary>
    [Fact]
    public async Task Another_error_may_come_before_a_merge_s_two_names_of_one_column()
    {
        (string Merge, string Error)[] merges =
        [
            ($"MERGE dbo.two {Matching} v = 1, v2 = 1;", "264"), ($"MERGE dbo.two {Matching} v = 1, v2 = {Date};", "206"), ($"MERGE dbo.two {Matching} v = {Date}, v2 = 1;", "264"), ($"MERGE dbo.two {Missing} (v, v2) VALUES (1, {Date});", "206"),
            ($"MERGE dbo.two {Matching} v = {Date} WHEN NOT MATCHED THEN INSERT (v2) VALUES (1);", "206"), ($"MERGE dbo.two {Matching} v = 1 WHEN NOT MATCHED THEN INSERT (v2) VALUES ({Date});", "264"), ($"MERGE dbo.two {Missing} (v, v2) VALUES (1);", "109"),
            ($"MERGE dbo.numbered {Matching} id = 1, id2 = 1;", "8102"), ($"MERGE dbo.numbered {Missing} VALUES (1, 1, 1, 1);", "8101"),
        ];

        // Each without its other fault: a value its column can store, one for each column, and columns that can be written.
        string[] alone =
        [
            $"MERGE dbo.two {Matching} v = 1, v2 = 1;", $"MERGE dbo.two {Missing} (v, v2) VALUES (1, 1);", $"MERGE dbo.two {Matching} v = 1 WHEN NOT MATCHED THEN INSERT (v2) VALUES (1);", $"MERGE dbo.twice {Missing} VALUES (1, 1, 1, 1);",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Renamed.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var (merge, error) in merges)
        {
            var definition = $"CREATE PROCEDURE dbo.p0 AS {merge}";
            Assert.Equal((merge, error), (merge, await RefusedModules.FirstError(session, definition, token)));
            Assert.Contains("(error 264), so the procedure cannot be created", Assert.Single(RefusedModules.Messages(Renamed, [definition], 170)), StringComparison.Ordinal);
        }

        foreach (var merge in alone)
            Assert.Equal((merge, "264"), (merge, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p0 AS {merge}", token)));
    }

    [Fact]
    public async Task A_column_stored_twice_through_a_synonym_is_refused_and_not_warned_of()
    {
        string[] synonyms = ["dbo.other_k", "dbo.other_two"];
        string[] writes =
        [
            .. synonyms.Select(t => $"INSERT INTO {t} (v, v) VALUES (1, 1)"), .. synonyms.Select(t => $"UPDATE {t} SET v = 1, v = 1"), .. synonyms.Select(t => $"MERGE {t} {Matching} v = 1, v = 1;"),
            "INSERT INTO dbo.other_two (v, v2) VALUES (1, 1)", "UPDATE dbo.other_two SET v = 1, v2 = 1", $"MERGE dbo.other_two {Matching} v = 1, v2 = 1;",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Renamed.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        string[] definitions = [.. writes.Select((w, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {w}"))];
        foreach (var definition in definitions)
            Assert.Equal((definition, "264"), (definition, await RefusedModules.FirstError(session, definition, token)));
        Assert.Empty(RefusedModules.Warned(Renamed, definitions, 170));
    }

    [Fact]
    public async Task A_merge_s_default_values_name_no_column_twice_and_an_insert_s_may() =>
        await Compared(
            [
                "MERGE dbo.k2 AS w USING dbo.k AS s ON s.id = w.id WHEN NOT MATCHED THEN INSERT (z, z) DEFAULT VALUES;", "MERGE dbo.k2 AS w USING dbo.k AS s ON s.id = w.id WHEN NOT MATCHED THEN INSERT (z, Z) DEFAULT VALUES;",
                $"MERGE dbo.k2 AS w USING dbo.k AS s ON s.id = w.id WHEN MATCHED THEN UPDATE SET z = {Date} WHEN NOT MATCHED THEN INSERT (z, z) DEFAULT VALUES;",
                "MERGE dbo.k2 AS w USING dbo.k AS s ON s.id = w.id WHEN NOT MATCHED THEN INSERT (id, z) DEFAULT VALUES;", "MERGE dbo.nowhere AS w USING dbo.k AS s ON s.id = w.id WHEN NOT MATCHED THEN INSERT (z, z) DEFAULT VALUES;", "INSERT dbo.k2 (z, z) DEFAULT VALUES",
            ],
            least: 3);

    [Fact]
    public async Task A_temporary_table_with_a_column_twice_or_a_write_that_names_one_twice_fails_each_call_that_reaches_it()
    {
        var token = TestContext.Current.CancellationToken;
        (string Statement, string Error)[] failing =
        [
            ("CREATE TABLE #q (a int, a int)", "2705"), ("SELECT id AS a, id AS a INTO #q FROM dbo.k2", "2705"), ("SELECT id AS a, z AS a INTO #q FROM dbo.k2 UNION ALL SELECT 1, 2", "2705"), ("INSERT #t (a, a) VALUES (1, 2)", "264"), ("INSERT #t (a, a) SELECT 1, 2", "264"),
            ("UPDATE #t SET a = 1, a = 2", "264"), ("DELETE dbo.k2 OUTPUT 1, 2 INTO #t (a, a)", "264"), ("MERGE #t AS t USING dbo.k2 AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2);", "264"),
            ("MERGE #t AS t USING dbo.k2 AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, a) DEFAULT VALUES;", "264"),
        ];
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Schema.Split("\nGO\n")[0], token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in server.Levels(100, 160, 170))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var (statement, error) in failing)
            {
                foreach (var body in new[] { $"CREATE TABLE #t (a int, b int); {statement}; SELECT 5 AS z", $"CREATE TABLE #t (a int, b int); BEGIN TRY {statement}; END TRY BEGIN CATCH SELECT 6 AS z; END CATCH" })
                {
                    Assert.Null(await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.p AS {body}", token));
                    Assert.Equal((level, body, error), (level, body, await RefusedModules.FirstError(session, "EXEC dbo.p", token)));
                }
            }

            await RefusedModules.FirstError(session, "CREATE OR ALTER PROCEDURE dbo.p AS CREATE TABLE #t (a int, b int); INSERT #t (a, a) DEFAULT VALUES; MERGE #t AS t USING dbo.k2 AS s ON s.id = t.a WHEN NOT MATCHED THEN INSERT (a, b) DEFAULT VALUES; SELECT id AS a, z AS b INTO #q FROM dbo.k2; SELECT 5 AS z", token);
            Assert.Null(await RefusedModules.FirstError(session, "EXEC dbo.p", token));
        }
    }

    [Theory]
    [InlineData("INSERT #q (a, a) VALUES (1, 2)")]
    [InlineData("DELETE #q OUTPUT 1, 2 INTO #q (a, a)")]
    [InlineData("MERGE #q AS t USING (SELECT 1 AS k) AS s ON t.a = s.k WHEN NOT MATCHED THEN INSERT (a, a) VALUES (1, 2)")]
    [InlineData("UPDATE #q SET a = 1, a = 2")]
    public async Task A_call_that_misses_a_write_naming_a_temporary_table_s_column_twice_ends_well_and_one_that_reaches_it_sends_what_came_before_it(string write)
    {
        // Each body, and what a call of it sends that misses the write (@p = 0) and one that reaches it (@p = 1).
        (string Body, string Missing, string Reaching)[] bodies =
        [
            ($"SELECT 5 AS z; {write}; SELECT 6 AS y", "5 264", "5 264"),
            ($"SELECT 5 AS z; IF @p = 1 BEGIN {write}; END; SELECT 6 AS y", "5 6", "5 264"),
            ($"SELECT 5 AS z; WHILE @p = 1 BEGIN {write}; SET @p = 0; END; SELECT 6 AS y", "5 6", "5 264"),
            ($"SELECT 5 AS z; IF @p = 0 RETURN; {write}; SELECT 6 AS y", "5", "5 264"),
            ($"BEGIN TRY SELECT 5 AS z; IF @p = 1 THROW 50000, 'x', 1; END TRY BEGIN CATCH {write}; END CATCH; SELECT 6 AS y", "5 6", "5 264"),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in server.Levels(100, 160, 170))
        {
            // THROW is there from 110.
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var (body, missing, reaching) in bodies.Where(b => level > 100 || !b.Body.Contains("THROW", StringComparison.Ordinal)))
            {
                await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.p @p int AS CREATE TABLE #q (a int, b int); {body}", token);
                Assert.Equal((level, body, missing), (level, body, await Sent(session, "EXEC dbo.p @p = 0", token)));
                Assert.Equal((level, body, reaching), (level, body, await Sent(session, "EXEC dbo.p @p = 1", token)));

                // A caller's own TRY catches the error, after what the call sent.
                await scratch.ExecuteAsync("CREATE OR ALTER PROCEDURE dbo.caller AS BEGIN TRY EXEC dbo.p @p = 1; END TRY BEGIN CATCH SELECT 7 AS x; END CATCH", token);
                Assert.Equal((level, body, reaching.Replace("264", "7", StringComparison.Ordinal)), (level, body, await Sent(session, "EXEC dbo.caller", token)));
            }
        }
    }

    [Theory]
    [InlineData("CREATE TABLE #r (a int, a int)")]
    [InlineData("SELECT 1 AS a, 2 AS a INTO #r")]
    public async Task A_temporary_table_made_with_a_column_twice_fails_every_call_before_it_sends_anything_reached_or_not(string statement)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in server.Levels(100, 160, 170))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var body in new[] { $"SELECT 5 AS z; {statement}", $"SELECT 5 AS z; IF @p = 1 {statement}; SELECT 6 AS y", $"SELECT 5 AS z; IF @p = 0 RETURN; {statement}" })
            {
                await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.p @p int AS {body}", token);
                Assert.Equal((level, body, "2705"), (level, body, await Sent(session, "EXEC dbo.p @p = 0", token)));
            }
        }
    }

    /// <summary>
    /// A SET may store a value in no column of its own, through a source that gives one column two names: it sets a variable, or changes a column with <c>.WRITE</c>.
    /// </summary>
    [Fact]
    public async Task An_update_that_stores_no_plain_value_runs_through_a_source_with_two_names_for_a_column()
    {
        const string Noted = """
            CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, m varchar(max) NULL);
            GO
            CREATE VIEW dbo.two AS SELECT id, v, v AS v2, m FROM dbo.k;
            GO
            CREATE FUNCTION dbo.two_f() RETURNS TABLE AS RETURN SELECT id, v, v AS v2, m FROM dbo.k;
            """;
        const string Query = "SELECT id, v, v AS v2, m FROM dbo.k";
        string[] sets = ["m.WRITE('a', 0, 1)", "@i = 1", "@i = v2", "m.WRITE('a', 0, 1), @i = 1", "m.WRITE('a', 0, 1), v = 1", "@i = 1, v2 = 1", "m.WRITE('a', 0, 1), @i = 1, v = 1"];
        string[] writes =
        [
            .. sets.SelectMany(s => new[]
            {
                $"UPDATE dbo.two SET {s}", $"UPDATE dbo.two_f() SET {s}", $"WITH q AS ({Query}) UPDATE q SET {s}", $"UPDATE q SET {s} FROM ({Query}) AS q",
                $"MERGE dbo.two AS q USING (SELECT 1 AS id) AS s ON s.id = q.id WHEN MATCHED THEN UPDATE SET {s};",
            }),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Noted.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync("INSERT dbo.k VALUES (1, 1, 'abc')", token);
        await using var session = await scratch.SessionAsync(token);
        string[] definitions = [.. writes.Select((w, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS DECLARE @i int; {w}; SELECT 5 AS z"))];
        foreach (var level in server.Levels(100, 160, 170))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var (definition, i) in definitions.Select((d, i) => (d, i)))
            {
                await scratch.ExecuteAsync(definition.Replace("CREATE PROCEDURE", "CREATE OR ALTER PROCEDURE", StringComparison.Ordinal), token);
                Assert.Equal((level, definition, "5"), (level, definition, await Sent(session, string.Create(CultureInfo.InvariantCulture, $"EXEC dbo.p{i}"), token)));
            }

            Assert.Empty(RefusedModules.Warned(Noted, definitions, level));
        }
    }

    /// <summary>The value of each row a batch sends, and the number of the error that ends it, in the order they come.</summary>
    private static async Task<string> Sent(DatabaseSession session, string batch, CancellationToken token)
    {
        var sent = new List<string>();
        await using var command = session.Command(batch);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            do
            {
                while (await reader.ReadAsync(token))
                    sent.Add(reader.GetInt32(0).ToString(CultureInfo.InvariantCulture));
            }
            while (await reader.NextResultAsync(token));
        }
        catch (SqlException e)
        {
            sent.Add(e.Number.ToString(CultureInfo.InvariantCulture));
        }

        return string.Join(' ', sent);
    }

    [Theory]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    public async Task A_value_written_through_another_source_is_checked_alike_at_the_levels_between(int level) =>
        await RefusedModules.Compared(
            server,
            Schema,
            [
                $"UPDATE dbo.part SET a = {Date}", "UPDATE dbo.part SET bb = 'x'", "UPDATE dbo.part SET a = 1", $"WITH q AS (SELECT a FROM dbo.k) UPDATE q SET a = {Date}",
                $"UPDATE q SET a = {Date} FROM (SELECT a FROM dbo.k) AS q", $"UPDATE dbo.computed SET a = {Date}",
            ],
            level,
            least: 2);

    [Theory]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    public async Task A_column_stored_twice_through_another_source_is_refused_alike_at_the_levels_between(int level) =>
        await RefusedModules.Compared(
            server,
            Renamed,
            [
                "INSERT INTO dbo.two (v, v2) VALUES (1, 1)", "INSERT INTO dbo.two (v, v) VALUES (1, 1)", "UPDATE dbo.two SET v = 1, v2 = 1", $"MERGE dbo.two {Matching} v = 1, v2 = 1;", $"MERGE dbo.two {Missing} (v, v2) VALUES (1, 1);", "INSERT INTO dbo.on_delete VALUES (1, 1, 1, 1)",
                "WITH q (a, b) AS (SELECT v, v FROM dbo.k) UPDATE q SET a = 1, b = 1", "INSERT INTO dbo.on_insert (v, v2) VALUES (1, 1)", "UPDATE dbo.on_update SET v = 1, v2 = 1", "INSERT INTO dbo.two (v, w) VALUES (1, 1)", "UPDATE dbo.once SET v = 1, v2 = 1",
            ],
            level,
            least: 4);

    private async Task Compared(IReadOnlyList<string> statements, int least)
    {
        foreach (var level in server.Levels(100, 160, 170))
            await RefusedModules.Compared(server, Schema, statements, level, least, Unchecked);
    }
}
