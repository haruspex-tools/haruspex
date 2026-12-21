using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// How SQL Server names a derived table's or CTE's column where that decides whether it refuses the module: IDENTITYCOL and
// ROWGUIDCOL are named after the column they read; an empty alias is refused with 1038; and a name twice is named in the error as
// written, its trailing spaces kept (RefusedObjectTests.Names).
public partial class BindingObservationTests
{
    [Fact]
    public async Task Identitycol_and_rowguidcol_in_a_derived_table_are_named_after_their_column()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(170), token);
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
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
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
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.t (x int NOT NULL, y int NULL);", token);
        await using var session = await scratch.SessionAsync(token);
        await using var command = session.Command(batch);
        var refused = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(token));
        Assert.Equal([207, then], refused.Errors.Cast<SqlError>().Select(e => e.Number).Where(n => n != 0));
    }
}
