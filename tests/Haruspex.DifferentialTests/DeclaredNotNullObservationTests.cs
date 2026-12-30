using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// When SQL Server checks a column declared <c>NOT NULL</c> by <c>EXEC … WITH RESULT SETS</c>, observed: what haruspex's claim that one is never null rests
/// on (Haruspex.SqlServer.Inference's README.md, "Result sets a call declares"; decision 0268). It checks one where it converts the value, or where
/// it takes the query's own column for nullable. A column it takes for never null, declared of its own type, isn't checked, and a value the server
/// computes again and one a set operation rounds can be NULL there. A value computed again is of <c>dbo.marked</c>, which returns NULL or 1 at random over 2,000 rows.
/// Every row is stored before it is counted. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class DeclaredNotNullObservationTests(SqlServerFixture server)
{
    private const string Dec = "decimal(9,0)", Text = "varchar(10)", Day = "date";
    private const string Rounds = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SET NUMERIC_ROUNDABORT ON; ";

    private static readonly string[] Schema =
    [
        "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, fine decimal(20,10) NOT NULL, coarse decimal(38,5) NOT NULL); INSERT dbo.item SELECT value, 0.0000000001, 1 FROM GENERATE_SERIES(1, 2000);",
        "CREATE FUNCTION dbo.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;",
        "CREATE VIEW dbo.again AS SELECT i.id, IIF(dbo.marked(i.id) IS NULL, NULL, CAST(7 AS decimal(9,0))) AS dec, IIF(dbo.marked(i.id) IS NULL, NULL, CAST('seven' AS varchar(10))) AS text, IIF(dbo.marked(i.id) IS NULL, NULL, CAST('20260107' AS date)) AS day FROM dbo.item AS i;",
        "CREATE TABLE dbo.kept (id int NOT NULL PRIMARY KEY, dec decimal(9,0) NOT NULL, text varchar(10) NOT NULL, day date NOT NULL); INSERT dbo.kept SELECT value, 7, 'seven', '20260107' FROM GENERATE_SERIES(1, 2000);",
        "CREATE TABLE dbo.one_text (v varchar(10) NOT NULL);",
        "CREATE TYPE dbo.texts AS TABLE (v varchar(10) NOT NULL);",
        "CREATE VIEW dbo.both AS SELECT i.fine AS v FROM dbo.item AS i UNION ALL SELECT i.coarse FROM dbo.item AS i;",
    ];

    private async Task<ClrDatabase> Database()
    {
        var clr = await server.ClrAsync();
        try
        {
            foreach (var batch in Schema)
                await clr.ExecuteAsync(batch);
            return clr;
        }
        catch
        {
            await clr.DisposeAsync();
            throw;
        }
    }

    /// <summary>What comes of the query run by a call that declares its sets: whether a NULL arrived, or the error.</summary>
    private static async Task<string> Outcome(ClrDatabase clr, string query, string declared, string options = "", string columns = "v")
    {
        var stored = string.Join(", ", columns.Split(',').Select(c => $"{c} sql_variant NULL"));
        return (await clr.CallAsync($"""
            CREATE TABLE #seen ({stored});
            BEGIN TRY
                INSERT #seen EXEC (N'{Quoted($"{options}EXEC (N'{Quoted(query)}') WITH RESULT SETS ({declared});")}');
                SELECT IIF(COUNT(*) > COUNT(v), 'null', 'none') AS seen FROM #seen;
            END TRY
            BEGIN CATCH
                SELECT CAST(ERROR_NUMBER() AS varchar(10)) AS seen;
            END CATCH;
            DROP TABLE #seen;
            """)).ToString();
    }

    private static string Quoted(string sql) => sql.Replace("'", "''", StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT ISNULL(x.dec, CAST(1 AS decimal(9,0))) AS v FROM dbo.again AS x WHERE x.dec IS NOT NULL", Dec)]
    [InlineData("SELECT ISNULL(x.text, 'none') AS v FROM dbo.again AS x WHERE x.text IS NOT NULL", Text)]
    [InlineData("SELECT ISNULL(x.day, CAST('20260101' AS date)) AS v FROM dbo.again AS x WHERE x.day IS NOT NULL", Day)]
    [InlineData("SELECT GREATEST(ISNULL(x.text, 'a'), ISNULL(x.text, 'b')) AS v FROM dbo.again AS x WHERE x.text IS NOT NULL", Text)]
    [InlineData("SELECT k.text AS v FROM dbo.kept AS k UNION ALL SELECT ISNULL(x.text, 'none') FROM dbo.again AS x WHERE x.text IS NOT NULL", Text)]
    public async Task A_not_null_column_of_the_same_type_lets_through_a_null_the_server_computed_again(string query, string type)
    {
        await using var clr = await Database();

        Assert.Equal("seen: null", await Outcome(clr, query, $"(v {type} NOT NULL)"));
    }

    [Theory]
    [InlineData("SELECT x.id, x.text AS v FROM dbo.again AS x INTERSECT SELECT k.id, k.text FROM dbo.kept AS k")]
    [InlineData("SELECT x.id, x.text AS v FROM dbo.again AS x INTERSECT SELECT x.id, ISNULL(x.text, 'none') FROM dbo.again AS x WHERE x.text IS NOT NULL")]
    [InlineData("SELECT k.id, k.text AS v FROM dbo.kept AS k UNION ALL SELECT x.id, x.text FROM dbo.again AS x INTERSECT SELECT x.id, ISNULL(x.text, 'none') FROM dbo.again AS x WHERE x.text IS NOT NULL")]
    public async Task A_not_null_column_lets_through_an_intersects_null_though_the_right_side_is_never_null_to_the_server(string query)
    {
        await using var clr = await Database();

        Assert.Equal("seen: null", await Outcome(clr, query, "(id int NOT NULL, v varchar(10) NOT NULL)", columns: "id,v"));
    }

    [Theory]
    [InlineData("SELECT i.fine AS v FROM dbo.item AS i UNION ALL SELECT i.coarse FROM dbo.item AS i")]
    [InlineData("SELECT i.coarse AS v FROM dbo.item AS i UNION SELECT i.fine FROM dbo.item AS i")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES (i.fine), (i.coarse)) AS x(v)")]
    [InlineData("SELECT b.v FROM dbo.both AS b")]
    [InlineData("SELECT ISNULL(CAST(NULL AS decimal(38,5)), b.v) AS v FROM dbo.both AS b")]
    [InlineData("SELECT CASE WHEN CHECKSUM(NEWID()) % 2 = 0 THEN b.v ELSE b.v END AS v FROM dbo.both AS b")]
    [InlineData("SELECT GREATEST(b.v, b.v) AS v FROM dbo.both AS b")]
    public async Task A_not_null_column_of_the_same_type_lets_through_a_null_a_set_operation_made_by_rounding(string query)
    {
        await using var clr = await Database();

        // Every column read is NOT NULL. Only with NUMERIC_ROUNDABORT on and the other two off: otherwise it rounds, or fails the call.
        Assert.Equal("seen: null", await Outcome(clr, query, "(v decimal(38,5) NOT NULL)", Rounds));
        Assert.Equal("seen: none", await Outcome(clr, query, "(v decimal(38,5) NOT NULL)"));
        Assert.Equal("seen: 8115", await Outcome(clr, query, "(v decimal(38,5) NOT NULL)", "SET NUMERIC_ROUNDABORT ON; "));
    }

    [Theory]
    [InlineData("dec", "decimal(9,0)", "decimal(10,0)")]
    [InlineData("dec", "decimal(9,0)", "decimal(9,1)")]
    [InlineData("dec", "decimal(9,0)", "numeric(9,0)")]
    [InlineData("text", "varchar(10)", "varchar(11)")]
    [InlineData("text", "varchar(10)", "varchar(9)")]
    [InlineData("text", "varchar(10)", "nvarchar(10)")]
    [InlineData("text", "varchar(10)", "varchar(10) COLLATE Latin1_General_BIN2")]
    [InlineData("day", "date", "varchar(10)")]
    public async Task A_not_null_column_of_any_other_type_refuses_the_null(string column, string own, string declared)
    {
        await using var clr = await Database();
        var query = $"SELECT ISNULL(x.{column}, CAST({(column == "dec" ? "1" : "'20260101'")} AS {own})) AS v FROM dbo.again AS x WHERE x.{column} IS NOT NULL";

        Assert.Equal("seen: null", await Outcome(clr, query, $"(v {own} NOT NULL)"));
        Assert.Equal("seen: 11553", await Outcome(clr, query, $"(v {declared} NOT NULL)"));
    }

    [Theory]
    [InlineData("SELECT x.text AS v FROM dbo.again AS x WHERE x.text IS NOT NULL", Text, "")]
    [InlineData("SELECT COALESCE(x.text, 'none') AS v FROM dbo.again AS x WHERE x.text IS NOT NULL", Text, "")]
    [InlineData("SELECT CASE WHEN x.text IS NOT NULL THEN x.text ELSE 'none' END AS v FROM dbo.again AS x", Text, "")]
    [InlineData("SELECT COALESCE((SELECT TOP (1) IIF(CHECKSUM(NEWID()) % 2 = 0, 'one', NULL) FROM dbo.kept AS k WHERE k.id = i.id), 'none') AS v FROM dbo.item AS i", "varchar(4)", "")]
    [InlineData("SELECT k.text AS v FROM dbo.item AS i LEFT JOIN dbo.kept AS k ON k.id = i.id + 1", Text, "")]
    [InlineData("SELECT CAST(i.fine AS decimal(38,5)) AS v FROM dbo.item AS i", "decimal(38,5)", Rounds)]
    [InlineData("SELECT CASE WHEN i.id > 1 THEN i.fine ELSE i.coarse END AS v FROM dbo.item AS i", "decimal(38,5)", Rounds)]
    public async Task A_not_null_column_refuses_a_null_of_a_column_the_server_takes_for_nullable(string query, string type, string options)
    {
        await using var clr = await Database();

        Assert.Equal("seen: 11553", await Outcome(clr, query, $"(v {type} NOT NULL)", options));
    }

    [Theory]
    [InlineData("AS OBJECT dbo.one_text")]
    [InlineData("AS TYPE dbo.texts")]
    public async Task A_tables_or_a_table_types_not_null_column_lets_the_same_null_through(string declared)
    {
        await using var clr = await Database();

        Assert.Equal("seen: null", await Outcome(clr, "SELECT ISNULL(x.text, 'none') AS v FROM dbo.again AS x WHERE x.text IS NOT NULL", declared));
    }

    [Fact]
    public async Task A_not_null_column_of_a_table_refuses_the_null_when_the_rows_are_stored()
    {
        await using var clr = await Database();
        const string again = "SELECT ISNULL(x.text, 'none') AS v FROM dbo.again AS x WHERE x.text IS NOT NULL";

        Assert.Equal(515, await clr.ErrorAsync($"DECLARE @t TABLE (v varchar(10) NOT NULL); INSERT @t EXEC (N'{Quoted(again)}');"));
        Assert.Equal(681, await clr.ErrorAsync($"DECLARE @t TABLE (v varchar(10) NOT NULL); INSERT @t {again};"));
    }

    [Theory]
    [InlineData("SELECT b.v FROM dbo.both AS b", "null")]
    [InlineData("SELECT ISNULL(b.v, 5) AS v FROM dbo.both AS b", "none")]
    [InlineData("SELECT COALESCE(b.v, 5) AS v FROM dbo.both AS b", "none")]
    [InlineData("SELECT b.v FROM dbo.both AS b WHERE b.v IS NOT NULL", "none")]
    [InlineData("SELECT CASE WHEN b.v IS NULL THEN 5 ELSE b.v END AS v FROM dbo.both AS b", "none")]
    public async Task A_test_of_a_column_a_set_operation_rounded_to_null_finds_the_null(string query, string seen)
    {
        await using var clr = await Database();

        // The server takes the column for never null, but doesn't fold the test of it away. So what follows the test may be claimed never null.
        Assert.Equal($"seen: {seen}", (await clr.CallAsync($"CREATE TABLE #seen (v sql_variant NULL); INSERT #seen EXEC (N'{Quoted(Rounds + query)}'); SELECT IIF(COUNT(*) > COUNT(v), 'null', 'none') AS seen FROM #seen; DROP TABLE #seen;")).ToString());
    }

    [Fact]
    public async Task No_piece_of_a_json_document_is_null_and_a_nested_one_of_no_rows_is_refused()
    {
        await using var clr = await Database();

        // Read as they arrive, since INSERT … EXEC refuses FOR JSON (13602). A document of many rows comes in many pieces, and one of no rows in none.
        var pieces = (await clr.CallAsync(Json("SELECT i.id AS a FROM dbo.item AS i FOR JSON PATH"))).ToString();
        Assert.StartsWith("v: [{\"a\":1}", pieces, StringComparison.Ordinal);
        Assert.Contains(";", pieces, StringComparison.Ordinal);
        Assert.DoesNotContain("null", pieces, StringComparison.Ordinal);
        Assert.Equal("v: ", (await clr.CallAsync(Json("SELECT i.id AS a FROM dbo.item AS i WHERE i.id < 0 FOR JSON PATH"))).ToString());
        Assert.Equal("v: [{\"a\":null}]", (await clr.CallAsync(Json("SELECT CAST(NULL AS int) AS a FOR JSON PATH, INCLUDE_NULL_VALUES"))).ToString());
        Assert.Equal("v: [{}]", (await clr.CallAsync(Json("SELECT CAST(NULL AS int) AS a FOR JSON PATH"))).ToString());
        Assert.Equal(11553, await clr.ErrorAsync(Json("SELECT (SELECT i.id AS a FROM dbo.item AS i WHERE i.id < 0 FOR JSON PATH) AS v")));

        static string Json(string query) => $"EXEC (N'{Quoted(query)}') WITH RESULT SETS ((v nvarchar(max) NOT NULL));";
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_not_null_column_lets_the_null_through_the_procedures_between(int between)
    {
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.inner_one AS EXEC (N'SELECT ISNULL(x.text, ''none'') AS v FROM dbo.again AS x WHERE x.text IS NOT NULL');");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.middle_1 AS EXEC dbo.inner_one;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.middle_2 AS EXEC dbo.middle_1;");

        Assert.Equal("seen: null", await Outcome(clr, $"EXEC dbo.middle_{between}", "(v varchar(10) NOT NULL)"));
    }
}
