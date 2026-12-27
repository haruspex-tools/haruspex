using Haruspex.Cli;

namespace Haruspex.Tests.Inference;

// A declared result column that holds the callee's text by the lengths alone, but not by the bytes its characters may take in the
// declared column's collation (HAR2104). ResultSetGridTests.CodePages.cs in the differential tests holds the rule against SQL Server.
public partial class ExecTests
{
    private const string Latin = "Latin1_General_100_CI_AS", Utf8 = "Latin1_General_100_CI_AS_SC_UTF8", Japanese = "Japanese_CI_AS";

    private const string Texts = $$"""
        CREATE TABLE dbo.w (n nvarchar(10) NULL, c nchar(10) NULL, v varchar(10) NULL, latin varchar(10) COLLATE {{Latin}} NULL, utf8 varchar(10) COLLATE {{Utf8}} NULL,
            japanese varchar(10) COLLATE {{Japanese}} NULL, long nvarchar(max) NULL, half AS LEFT(latin, 5));
        GO
        CREATE TABLE dbo.held (x varchar(10) NULL);
        GO
        CREATE TABLE dbo.held_utf8 (x varchar(10) COLLATE {{Utf8}} NULL);
        GO
        CREATE TYPE dbo.code FROM varchar(10);
        """;

    /// <summary>What HAR2104 says of sending what <paramref name="query"/> returns through <paramref name="declared"/>; null for nothing.</summary>
    private static string? SaidUnder(string? collation, string query, string declared)
    {
        using var dir = new TempDirectory();
        dir.File("texts.sql", Texts);
        dir.File("q.sql", $"CREATE PROCEDURE dbo.q AS {query};");
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p AS EXEC dbo.q WITH RESULT SETS ({declared});");
        var project = SqlProject.Load(dir.Path, collation);
        Assert.Empty(project.Diagnostics);
        return project.Infer(project.Procedures).Diagnostics.SingleOrDefault(d => d.Code.ToString() == "HAR2104")?.Message;
    }

    [Theory]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(10))", "nvarchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(29))", "nvarchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x dbo.code)", "nvarchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "AS OBJECT dbo.held", "nvarchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.c AS x FROM dbo.w AS w", "(x char(10))", "nchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.latin AS x FROM dbo.w AS w", "(x varchar(10))", "varchar(10)", 3)]
    [InlineData(Utf8, "SELECT w.japanese AS x FROM dbo.w AS w", "(x varchar(10))", "varchar(10)", 3)]
    [InlineData(Utf8, "SELECT N'日本語' AS x", "(x varchar(8))", "nvarchar(3)", 3)]
    [InlineData(Japanese, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(19))", "nvarchar(10)", 2)]
    [InlineData(Japanese, "SELECT w.latin AS x FROM dbo.w AS w", "(x varchar(10))", "varchar(10)", 2)]
    [InlineData(Japanese, "SELECT N'日本語' AS x", "(x varchar(5))", "nvarchar(3)", 2)]
    [InlineData(Japanese, "SELECT N'ééé' AS x", "(x varchar(3))", "nvarchar(3)", 2)]
    [InlineData(Japanese, "SELECT N'ééé' AS x", "(x varchar(5))", "nvarchar(3)", 2)]
    [InlineData(Latin, "SELECT w.n AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Utf8})", "nvarchar(10)", 3)]
    [InlineData(Latin, "SELECT w.v AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Japanese})", "varchar(10)", 2)]
    [InlineData(Latin, "SELECT w.n AS x FROM dbo.w AS w", "AS OBJECT dbo.held_utf8", "nvarchar(10)", 3)]
    [InlineData(null, "SELECT w.n AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Utf8})", "nvarchar(10)", 3)]
    [InlineData(null, "SELECT w.latin AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Utf8})", "varchar(10)", 3)]
    public void Text_that_may_take_more_bytes_in_the_declared_collation_is_warned_of(string? collation, string query, string declared, string type, int bytes)
    {
        var said = SaidUnder(collation, query, declared);

        Assert.Contains($": a value of {type} may be cut short, since a character may take {bytes} bytes in the declared column's collation. Declare ", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(30))")]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(max))")]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x nvarchar(10))")]
    [InlineData(Utf8, "SELECT w.v AS x FROM dbo.w AS w", "(x varchar(10))")]
    [InlineData(Utf8, "SELECT w.v AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Latin})")]
    [InlineData(Utf8, "SELECT w.v AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Japanese})")]
    [InlineData(Utf8, "SELECT w.n AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Latin})")]
    [InlineData(Utf8, "SELECT N'abc' AS x", "(x varchar(3))")]
    [InlineData(Utf8, "SELECT N'日本語' AS x", "(x varchar(9))")]
    [InlineData(Utf8, "SELECT N'日本語😀' AS x", "(x varchar(13))")]
    [InlineData(Japanese, "SELECT N'日本語' AS x", "(x varchar(6))")]
    [InlineData(Japanese, "SELECT N'abc' AS x", "(x varchar(3))")]
    [InlineData(Japanese, "SELECT N'ééé' AS x", "(x varchar(6))")]
    [InlineData(Japanese, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(20))")]
    [InlineData(Japanese, "SELECT w.japanese AS x FROM dbo.w AS w", "(x varchar(10) COLLATE Chinese_PRC_CI_AS)")]
    [InlineData(Latin, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(10))")]
    [InlineData(null, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(10))")]
    [InlineData(null, "SELECT w.v AS x FROM dbo.w AS w", $"(x varchar(10) COLLATE {Utf8})")]
    [InlineData(Utf8, "SELECT w.half AS x FROM dbo.w AS w", "(x varchar(5))")]
    public void Text_that_fits_in_the_declared_collation_or_is_of_one_not_known_is_not_warned_of(string? collation, string query, string declared) =>
        Assert.Null(SaidUnder(collation, query, declared));

    [Fact]
    public void Text_longer_than_the_declared_column_is_still_said_to_be_cut()
    {
        Assert.Contains("a value of nvarchar(10) is cut short.", SaidUnder(Utf8, "SELECT w.n AS x FROM dbo.w AS w", "(x varchar(9))"), StringComparison.Ordinal);
        Assert.Contains("a value of nvarchar(max) is cut short.", SaidUnder(Utf8, "SELECT w.long AS x FROM dbo.w AS w", "(x varchar(8000))"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_known_exactly_is_counted_and_one_known_only_under_a_collation_is_not()
    {
        // A full-width letter equals its ASCII one under most collations, and takes three bytes.
        const string sizes = "SELECT CASE WHEN w.n IS NULL THEN N'small' ELSE N'large' END AS x FROM dbo.w AS w";
        Assert.Null(SaidUnder(Utf8, sizes, "(x varchar(5))"));
        Assert.Contains("may be cut short", SaidUnder(Utf8, sizes.Replace("N'large'", "N'日本語'", StringComparison.Ordinal), "(x varchar(5))"), StringComparison.Ordinal);
        Assert.Contains("may be cut short", SaidUnder(Utf8, "SELECT w.n AS x FROM dbo.w AS w WHERE w.n IN (N'small', N'large')", "(x varchar(10))"), StringComparison.Ordinal);
    }
}
