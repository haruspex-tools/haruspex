using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

// A query file SQL Server refuses to run gets the warning too (observed: QueryFileRefusalObservationTests).
public partial class RefusedObjectTests
{
    private const string Doubled = "SELECT q.a FROM (SELECT 1 AS a, 2 AS a) AS q";

    private static IReadOnlyList<Diagnostic> OfAFile(string file) =>
        [.. InferQuery.Inferred(Tables + "\nCREATE VIEW dbo.kinds AS SELECT DISTINCT qty FROM dbo.item;", file, "sql/q.sql").Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject)];

    [Theory]
    [InlineData("SELECT 1 AS one;\n  " + Doubled + ";", 2, 3)]
    [InlineData("IF 1 = 0\n  " + Doubled + ";", 2, 3)]
    [InlineData("RETURN;\n" + Doubled + ";", 2, 1)]
    [InlineData("UPDATE i SET qty = 1 FROM dbo.item AS i;\n" + Doubled + ";", 2, 1)]
    [InlineData(Doubled + "; USE elsewhere;", 1, 1)]
    [InlineData("SELECT id FROM dbo.item WITH (NOLOCK);\n" + Doubled + ";", 2, 1)]
    [InlineData("SELECT id FROM dbo.item WITH (UPDLOCK, HOLDLOCK);\n" + Doubled + ";", 2, 1)]
    [InlineData("SELECT id FROM dbo.item OPTION (RECOMPILE);\n" + Doubled + ";", 2, 1)]
    [InlineData("SELECT id FROM dbo.item OPTION (MAXDOP 1, FAST 5);\n" + Doubled + ";", 2, 1)]
    [InlineData(Doubled + "; SELECT id FROM dbo.item WITH (INDEX(nope));", 1, 1)]
    [InlineData("SELECT q.a FROM (SELECT 1 AS a, 2 AS a) AS q CROSS JOIN dbo.item WITH (INDEX(nope));", 1, 1)]
    [InlineData(Doubled + "; SELECT 1 FOR JSON PATH;", 1, 1)]
    public void A_query_file_is_warned_of_at_the_statement_the_server_refuses(string file, int line, int column)
    {
        var warning = Assert.Single(OfAFile(file));
        Assert.Equal(("q.sql", line, column), Where(warning));
        Assert.StartsWith("sql/q.sql: ", warning.Message, StringComparison.Ordinal);
        Assert.Contains("(error 8156), so the file cannot be run; ", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_file_refused_as_it_is_parsed_is_warned_of_at_its_start() =>
        Assert.Equal(("q.sql", 1, 1), Where(Assert.Single(OfAFile("SELECT 1 AS one;\nSELECT -'a' AS z;"))));

    [Theory]
    [InlineData("SELECT 1 FOR JSON PATH;", "13605")]
    [InlineData("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH;", "13601")]
    [InlineData("SELECT 1 AS a FOR JSON AUTO;", "13600")]
    [InlineData("SELECT 1 AS a FOR XML AUTO;", "6800")]
    [InlineData("SELECT id, id FROM dbo.item FOR XML RAW;", "6810")]
    public void A_query_file_is_warned_of_for_the_document_it_returns_and_a_procedure_is_not(string statement, string error)
    {
        Assert.Contains($"(error {error})", Assert.Single(OfAFile(statement)).Message, StringComparison.Ordinal);
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", "CREATE PROCEDURE dbo.p AS " + statement)));
    }

    [Theory]
    // Only parsed, or read otherwise.
    [InlineData(Doubled + "; SET PARSEONLY ON;")]
    [InlineData("SELECT q.a FROM (SELECT 1 AS a, 2 AS a) AS \"q\"; SET QUOTED_IDENTIFIER OFF;")]
    [InlineData("SET SHOWPLAN_ALL ON; " + Doubled + ";")]
    // An earlier statement may be refused first, for what no check looks for.
    [InlineData("CREATE TABLE #t (a int, a int); " + Doubled + ";")]
    [InlineData("SELECT id INTO #t FROM dbo.item; " + Doubled + ";")]
    [InlineData("WITH w AS (SELECT DISTINCT qty FROM dbo.item) DELETE w; " + Doubled + ";")]
    [InlineData("DELETE dbo.kinds; " + Doubled + ";")]
    [InlineData("SELECT 1 AS a UNION SELECT 2 FOR JSON AUTO; " + Doubled + ";")]
    [InlineData("SELECT 1 AS a UNION SELECT 2 FOR JSON AUTO;")]
    [InlineData("USE elsewhere; " + Doubled + ";")]
    [InlineData("SELECT id FROM dbo.item WHERE missing = 1; " + Doubled + ";")]
    // A plan may not be able to follow a hint.
    [InlineData("SELECT id FROM dbo.item WITH (INDEX(nope)); " + Doubled + ";")]
    [InlineData("SELECT id FROM dbo.item WITH (INDEX(99)); " + Doubled + ";")]
    [InlineData("SELECT id FROM dbo.item WITH (FORCESEEK); " + Doubled + ";")]
    [InlineData("SELECT id FROM dbo.item WITH (FORCESEEK (nope (id))); " + Doubled + ";")]
    [InlineData("SELECT a.id FROM dbo.item AS a INNER HASH JOIN dbo.item AS b ON a.id < b.id; " + Doubled + ";")]
    [InlineData("SELECT a.id FROM dbo.item AS a JOIN dbo.item AS b ON a.id < b.id OPTION (MERGE JOIN); " + Doubled + ";")]
    [InlineData("IF EXISTS (SELECT 1 FROM dbo.item WITH (INDEX(nope))) PRINT 'a'; " + Doubled + ";")]
    [InlineData("DECLARE @n int = (SELECT MAX(id) FROM dbo.item WITH (INDEX(nope))); " + Doubled + ";")]
    [InlineData("UPDATE i SET qty = 1 FROM dbo.item AS i WITH (INDEX(nope)); " + Doubled + ";")]
    [InlineData("WITH c AS (SELECT id FROM dbo.item WITH (INDEX(nope))) DELETE dbo.item WHERE id IN (SELECT id FROM c); " + Doubled + ";")]
    [InlineData("MERGE dbo.item AS t USING dbo.item AS s ON t.id < s.id WHEN MATCHED THEN DELETE OPTION (HASH JOIN); " + Doubled + ";")]
    [InlineData("IF 1 = 0 SELECT id FROM dbo.item WITH (INDEX(nope)); " + Doubled + ";")]
    // So may a parameter.
    [InlineData("-- @param @p dbo.missing\nSELECT @p AS p; " + Doubled + ";")]
    [InlineData("-- @param @p nvarchar(9000)\nSELECT @p AS p; " + Doubled + ";")]
    // The statement waits until it runs.
    [InlineData("SELECT q.a FROM (SELECT 1 AS a, 2 AS a) AS q JOIN dbo.missing AS m ON m.a = q.a;")]
    // What is refused in a view only.
    [InlineData("SELECT id, id FROM dbo.item;")]
    [InlineData("SELECT 1;")]
    public void Nothing_is_said_of_a_query_file_that_runs_or_may_give_another_error_first(string file) => Assert.Empty(OfAFile(file));

    [Fact]
    public void A_refused_query_file_s_results_keep_their_reason() =>
        Assert.Contains(InferQuery.Infer(Tables, Doubled + ";").Unknowns, u => u.Reason == IrUnknownReason.Refused);
}
