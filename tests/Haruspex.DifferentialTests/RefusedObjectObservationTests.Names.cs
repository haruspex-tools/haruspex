using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// How SQL Server names a derived table's or CTE's column where that decides whether it refuses the module: IDENTITYCOL and
// ROWGUIDCOL are named after the column they read; an empty alias is refused with 1038; and a name twice is named in the error as
// written, its trailing spaces kept (RefusedObjectTests.Names).
public partial class RefusedObjectObservationTests
{
    [Fact]
    public async Task Identitycol_and_rowguidcol_in_a_derived_table_are_named_after_their_column()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(await Server.TopLevelAsync()), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.ti (id int IDENTITY NOT NULL); INSERT INTO dbo.ti DEFAULT VALUES; CREATE TABLE dbo.tg (g uniqueidentifier ROWGUIDCOL NOT NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        string[] created =
        [
            "CREATE VIEW dbo.v1 AS SELECT 5 AS z FROM (SELECT IDENTITYCOL FROM dbo.ti) AS d;",
            "CREATE VIEW dbo.v2 AS SELECT 5 AS z FROM (SELECT t.IDENTITYCOL FROM dbo.ti AS t) AS d;",
            "CREATE VIEW dbo.v3 AS SELECT 5 AS z FROM (SELECT ROWGUIDCOL FROM dbo.tg) AS d;",
            "CREATE FUNCTION dbo.f1 () RETURNS TABLE AS RETURN SELECT 5 AS z FROM (SELECT IDENTITYCOL FROM dbo.ti) AS d;",
            "CREATE PROCEDURE dbo.p1 AS WITH c AS (SELECT IDENTITYCOL FROM dbo.ti) SELECT 5 AS z FROM c;",
            "CREATE PROCEDURE dbo.p2 AS SELECT d.id FROM (SELECT IDENTITYCOL FROM dbo.ti) AS d;",
            "EXEC dbo.p2;",
        ];
        foreach (var batch in created)
            Assert.True(await Executed(session, batch, token) is null, batch);
    }

    [Theory]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS '') AS d;", "1038", "")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [b], 2 AS [B ]) AS d;", "8156", "'B '")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [ ], 2 AS [  ]) AS d;", "8156", "'  '")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS [a ], 2 AS [a]) AS d;", "8156", "'a'")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1, 2) AS d ([b], [B ]);", "8156", "'B '")]
    public async Task A_derived_table_s_names_are_refused_as_written(string batch, string error, string named)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command(batch);
        var refused = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(token));
        Assert.Equal(error, refused.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains(named, refused.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A column named where only another source has it, which haruspex counts as found (207), before a refusal haruspex checks:
    /// the server reports 207 and then the other, in every kind with statements of its own, so the error HAR2109 names is among
    /// those it gives.
    /// </summary>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT z FROM dbo.t; SELECT 5 AS z FROM (SELECT x + 1 FROM dbo.t) AS d;", 8155)]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT z FROM dbo.t; SELECT 5 AS z FROM (SELECT x AS a, y AS a FROM dbo.t) AS d;", 8156)]
    [InlineData("CREATE PROCEDURE dbo.p AS SELECT z FROM dbo.t; WITH c (a) AS (SELECT x, y FROM dbo.t) SELECT 5 AS z FROM c;", 8158)]
    [InlineData("CREATE PROCEDURE dbo.p AS DECLARE @v tinyint; SELECT z FROM dbo.t; UPDATE dbo.t SET @v = x = x + 1;", 425)]
    [InlineData("CREATE TRIGGER dbo.tr ON dbo.t AFTER INSERT AS SELECT z FROM dbo.t; SELECT 5 AS z FROM (SELECT x + 1 FROM dbo.t) AS d;", 8155)]
    [InlineData("CREATE TRIGGER dbo.tr ON dbo.t AFTER INSERT AS SELECT z FROM dbo.t; WITH c (a) AS (SELECT x, y FROM dbo.t) SELECT 5 AS z FROM c;", 8158)]
    [InlineData("CREATE FUNCTION dbo.s () RETURNS int AS BEGIN DECLARE @a int; SELECT @a = z FROM dbo.t; SELECT @a = 5 FROM (SELECT x AS a, y AS a FROM dbo.t) AS d; RETURN @a; END;", 8156)]
    [InlineData("CREATE FUNCTION dbo.s () RETURNS int AS BEGIN DECLARE @a int; DECLARE @v tinyint; DECLARE @h TABLE (x int); SELECT @a = z FROM dbo.t; UPDATE @h SET @v = x = x + 1; RETURN @a; END;", 425)]
    [InlineData("CREATE FUNCTION dbo.m () RETURNS @r TABLE (z int) AS BEGIN INSERT @r (z) SELECT z FROM dbo.t; INSERT @r (z) SELECT 5 AS z FROM (SELECT x + 1 FROM dbo.t) AS d; RETURN; END;", 8155)]
    [InlineData("SELECT z FROM dbo.t; SELECT 5 AS z FROM (SELECT x + 1 FROM dbo.t) AS d;", 8155)]
    [InlineData("SELECT z FROM dbo.t; WITH c (a) AS (SELECT x, y FROM dbo.t) SELECT 5 AS z FROM c;", 8158)]
    [InlineData("DECLARE @v tinyint; SELECT z FROM dbo.t; UPDATE dbo.t SET @v = x = x + 1;", 425)]
    public async Task A_column_its_source_lacks_is_reported_before_a_later_refusal_and_both_are_given(string batch, int then)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.t (x int NOT NULL, y int NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command(batch);
        var refused = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(token));
        Assert.Equal([207, then], refused.Errors.Cast<SqlError>().Select(e => e.Number).Where(n => n != 0));
    }

    /// <summary>
    /// What the server refuses as it parses a module, FOR XML or FOR JSON after a set operation (1086), a construct the level
    /// refuses (195, 10762) and a MERGE that sets a variable beside a column (10723), is reported in the text's order, before
    /// anything bound; a FOR JSON's names are checked where its derived table is, before that derived table's own columns.
    /// </summary>
    [Theory]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT 1) AS d; SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc);", 1086)]
    [InlineData(160, "SELECT q FROM dbo.t; SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc);", 1086)]
    [InlineData(160, "SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a'); SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc);", 195)]
    [InlineData(160, "SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc); SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a');", 1086)]
    [InlineData(160, "DECLARE @v int; MERGE dbo.t AS g USING (SELECT 1 AS k) AS s ON g.x = s.k WHEN MATCHED THEN UPDATE SET @v = g.x = 1; SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a');", 10723)]
    [InlineData(160, "DECLARE @v int; SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a'); MERGE dbo.t AS g USING (SELECT 1 AS k) AS s ON g.x = s.k WHEN MATCHED THEN UPDATE SET @v = g.x = 1;", 195)]
    [InlineData(160, "DECLARE @v int; SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc); MERGE dbo.t AS g USING (SELECT 1 AS k) AS s ON g.x = s.k WHEN MATCHED THEN UPDATE SET @v = g.x = 1;", 1086)]
    [InlineData(160, "DECLARE @v int; MERGE dbo.t AS g USING (SELECT 1 AS k) AS s ON g.x = s.k WHEN MATCHED THEN UPDATE SET @v = g.x = 1; SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc);", 10723)]
    [InlineData(100, "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY x) OVER () AS m FROM dbo.t; SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc);", 10762)]
    [InlineData(100, "SELECT h.doc FROM (SELECT x FROM dbo.t UNION SELECT x FROM dbo.t FOR XML RAW) AS h (doc); SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY x) OVER () AS m FROM dbo.t;", 1086)]
    [InlineData(100, "SELECT 5 AS z FROM (SELECT 1) AS d; SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY x) OVER () AS m FROM dbo.t;", 10762)]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT 1) AS d; SELECT j.doc FROM (SELECT x AS a, x AS a FROM dbo.t FOR JSON PATH) AS j (doc);", 8155)]
    [InlineData(160, "SELECT j.doc FROM (SELECT x AS a, x AS a FROM dbo.t FOR JSON PATH) AS j (doc); SELECT 5 AS z FROM (SELECT 1) AS d;", 13601)]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT x AS a, x AS a FROM dbo.t FOR JSON PATH) AS j;", 13601)]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT x AS a, x AS a FROM dbo.t FOR JSON PATH) AS j (doc) CROSS JOIN (SELECT 1) AS d;", 13601)]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT 1) AS d CROSS JOIN (SELECT x AS a, x AS a FROM dbo.t FOR JSON PATH) AS j (doc);", 8155)]
    public async Task What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order(int level, string body, int first)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.t (x int NOT NULL, y nvarchar(10) NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command($"CREATE PROCEDURE dbo.p AS {body}");
        var refused = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(token));
        Assert.Equal(first, refused.Errors.Cast<SqlError>().Select(e => e.Number).First(n => n != 0));
    }

    [Theory]
    [InlineData("", "SELECT 5 AS z FROM (SELECT * FROM (SELECT 1 AS a, 2 AS a) AS i) AS o")]
    // The outer one has a name twice of its own as well.
    [InlineData("", "SELECT 5 AS z FROM (SELECT 3 AS b, 4 AS b FROM (SELECT 1 AS a, 2 AS a) AS i) AS o")]
    [InlineData("", "SELECT 5 AS z FROM (SELECT i.* FROM (SELECT 1 AS a, 2 AS a) AS i) AS o")]
    [InlineData("", "SELECT 5 AS z FROM (SELECT * FROM (SELECT * FROM (SELECT 1 AS a, 2 AS a) AS i) AS m) AS o")]
    [InlineData("WITH i AS (SELECT 1 AS a, 2 AS a)", "SELECT 5 AS z FROM (SELECT * FROM i) AS o")]
    [InlineData("WITH i AS (SELECT 1 AS a, 2 AS a), m AS (SELECT * FROM i)", "SELECT 5 AS z FROM (SELECT * FROM m) AS o")]
    public async Task A_name_twice_is_reported_for_the_innermost_relation_first(string with, string query)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in Server.Levels(LowAndHighLevels))
        {
            await scratch.ExecuteAsync(AtLevel(level), token);
            foreach (var create in new[] { "CREATE VIEW dbo.v AS", "CREATE PROCEDURE dbo.p AS" })
            {
                await using var command = session.Command($"{create} {with} {query};");
                var refused = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(token));
                Assert.Equal(8156, refused.Number);
                Assert.Contains("'a' was specified multiple times for 'i'", refused.Errors[0].Message, StringComparison.Ordinal);
            }
        }
    }
}
