using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A column that is only NULL, which SQL Server takes for the NULL literal where it is read. Each type is the server's (<c>NullColumnObservationTests</c> and
/// <c>OperandTypeObservationTests</c> in the differential tests).
/// </summary>
public class NullColumnTests
{
    private const string Modules = """
        CREATE VIEW dbo.hole AS SELECT NULL AS n;
        GO
        CREATE FUNCTION dbo.gap() RETURNS TABLE AS RETURN SELECT NULL AS n;
        GO
        """;

    /// <summary>The one column's type and whether it may be null, or "unknown".</summary>
    private static string Typed(string query)
    {
        var doc = InferProcedure.Infer("dbo.p", ("modules.sql", Modules), ("p.sql", $"CREATE PROCEDURE dbo.p @i int, @s varchar(9) AS\n{query}"));
        var field = Assert.Single(doc.Types[Assert.IsType<IrRef>(Assert.IsType<IrArray>(Assert.Single(doc.Objects[0].Results!).Type).Items).Name].Fields);
        return field.Type is IrScalar { Sql: { } sql } ? field.NullableBecause.Count > 0 ? $"{sql} null" : sql : "unknown";
    }

    [Theory]
    [InlineData("d.n", "int null")]
    [InlineData("ISNULL(d.n, 'abc')", "varchar(3)")]
    [InlineData("ISNULL(d.n, 5.25)", "numeric(3,2)")]
    [InlineData("ISNULL(@s, d.n)", "varchar(9) null")]
    [InlineData("COALESCE(d.n, 'abc')", "varchar(3)")]
    [InlineData("CASE WHEN @i = 1 THEN d.n ELSE 'abc' END", "varchar(3) null")]
    [InlineData("IIF(@i = 1, 'abc', d.n)", "varchar(3) null")]
    [InlineData("CHOOSE(@i, 'abc', d.n)", "varchar(3) null")]
    [InlineData("NULLIF(300, d.n)", "smallint")]
    [InlineData("CONCAT(d.n, 'abc')", "varchar(4)")]
    [InlineData("CONCAT(NULL, 'abc')", "varchar(3)")]
    [InlineData("CONCAT(NULL, NULL)", "varchar(1)")]
    [InlineData("CONCAT(COALESCE(d.n, d.n), 'abc')", "unknown")]
    [InlineData("ISNULL(-d.n, 5.25)", "int")]
    [InlineData("ISNULL(d.n + d.n, 'abc')", "varchar(3)")]
    [InlineData("ISNULL(COALESCE(d.n, d.n), 'abc')", "varchar(3)")]
    [InlineData("ISNULL((SELECT d.n), 5)", "int")]
    [InlineData("(SELECT ISNULL(d.n, 'abc'))", "varchar(3)")]
    // Folded to its first result, as over the literal.
    [InlineData("COALESCE(CASE WHEN d.n IS NULL THEN CAST(1 AS decimal(3,1)) ELSE 'x' END, 2)", "decimal(3,1)")]
    [InlineData("d.n + 'abc'", "unknown")]
    [InlineData("-d.n * 5", "unknown")]
    [InlineData("d.n & 1", "unknown")]
    public void What_reads_the_column_is_typed_as_over_the_null_literal(string expression, string type) =>
        Assert.Equal(type, Typed($"SELECT {expression} AS x FROM (SELECT NULL AS n) AS d"));

    [Theory]
    [InlineData("(SELECT NULL AS n) AS d", "varchar(3)")]
    [InlineData("(SELECT * FROM (SELECT NULL AS n) AS e) AS d", "varchar(3)")]
    [InlineData("(VALUES (NULL)) AS d (n)", "varchar(3)")]
    [InlineData("(VALUES (NULL), (NULL)) AS d (n)", "varchar(3)")]
    [InlineData("(SELECT NULL AS n UNION ALL SELECT NULL) AS d", "varchar(3)")]
    [InlineData("(SELECT NULL AS n EXCEPT SELECT ISNULL(NULL, NULL)) AS d", "varchar(3)")]
    [InlineData("(SELECT 1 AS a) AS a LEFT JOIN (SELECT NULL AS n) AS d ON 1 = 0", "varchar(3)")]
    [InlineData("(SELECT NULL AS n, 1 AS k, 2 AS v) AS s PIVOT (MAX(v) FOR k IN ([1], [2])) AS d", "varchar(3)")]
    [InlineData("(SELECT NULL AS n, 1 AS k, 2 AS v) AS s UNPIVOT (val FOR col IN (k, v)) AS d", "varchar(3)")]
    // Something gives these a type, and ISNULL keeps it.
    [InlineData("(SELECT NULL AS n UNION ALL SELECT 5) AS d", "int")]
    [InlineData("(VALUES (NULL), (5)) AS d (n)", "int")]
    [InlineData("(SELECT CAST(NULL AS varchar(9)) AS n) AS d", "varchar(9)")]
    [InlineData("(SELECT -e.n AS n FROM (SELECT NULL AS n) AS e) AS d", "int null")]
    [InlineData("(SELECT (SELECT NULL) AS n) AS d", "int null")]
    [InlineData("dbo.hole AS d", "int null")]
    [InlineData("dbo.gap() AS d", "int null")]
    public void Each_source_gives_the_literal_unless_it_gives_a_type(string source, string type) =>
        Assert.Equal(type, Typed($"SELECT ISNULL(d.n, {(type == "int" ? "7" : "'abc'")}) AS x FROM {source}"));

    [Theory]
    [InlineData("WITH d AS (SELECT NULL AS n) SELECT ISNULL(d.n, 'abc') AS x FROM d", "varchar(3)")]
    [InlineData("WITH d (n, i) AS (SELECT NULL, 1 UNION ALL SELECT d.n, d.i + 1 FROM d WHERE d.i < 3) SELECT ISNULL(d.n, 7) AS x FROM d", "int")]
    [InlineData("SELECT NULL AS x UNION ALL SELECT NULL", "int null")]
    [InlineData("SELECT NULL AS x INTERSECT SELECT NULL", "int null")]
    [InlineData("SELECT d.n AS x FROM (SELECT NULL AS n) AS d UNION ALL SELECT 'abc'", "varchar(3) null")]
    [InlineData("SELECT ISNULL(NULL, NULL) AS x", "int null")]
    public void Whole_queries_are_typed_as_the_server_types_them(string query, string type) => Assert.Equal(type, Typed(query));
}
