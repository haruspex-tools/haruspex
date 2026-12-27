using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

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
    // Beside a value with a type, NULL is of that type, a string's of length 1.
    [InlineData("d.n + 'abc'", "varchar(4) null")]
    [InlineData("NULL || N'abc'", "nvarchar(4) null")]
    [InlineData("d.n + CAST('a' AS varchar(8000))", "varchar(8000) null")]
    [InlineData("d.n + 0x01", "varbinary(2) null")]
    [InlineData("d.n * 1.5", "numeric(5,2) null")]
    [InlineData("CAST(1 AS decimal(9,2)) / NULL", "decimal(21,12) null")]
    [InlineData("-d.n * 5", "int null")]
    [InlineData("d.n + @i", "int null")]
    [InlineData("d.n & 1", "int null")]
    // A function that takes any number takes NULL for a float.
    [InlineData("ABS(d.n)", "float null")]
    [InlineData("ABS(NULL)", "float null")]
    [InlineData("ROUND(NULL, 1)", "float null")]
    [InlineData("ROUND(@i, d.n)", "float null")]
    [InlineData("ROUND(@i, 1, d.n)", "int null")]
    [InlineData("POWER(d.n, 2)", "float null")]
    [InlineData("POWER(2, d.n)", "int null")]
    [InlineData("LTRIM(d.n)", "varchar(1) null")]
    [InlineData("LEFT(NULL, 5)", "varchar(1) null")]
    [InlineData("LAG(d.n) IGNORE NULLS OVER (ORDER BY @i)", "int null")]
    [InlineData("FIRST_VALUE(NULL) IGNORE NULLS OVER (ORDER BY @i)", "int null")]
    [InlineData("LAG(d.n, 1, 5) IGNORE NULLS OVER (ORDER BY @i)", "unknown")]
    public void What_reads_the_column_is_typed_as_over_the_null_literal(string expression, string type) =>
        Assert.Equal(type, Typed($"SELECT {expression} AS x FROM (SELECT NULL AS n) AS d"));

    [Theory]
    [InlineData("d.n + CAST('2026-01-01' AS date)", "402")]
    [InlineData("d.n + CAST(1 AS bit)", "402")]
    [InlineData("d.n - 'abc'", "402")]
    [InlineData("d.n % 1e0", "402")]
    [InlineData("d.n << 1", "8116")]
    [InlineData("SUBSTRING(d.n, 1, 2)", "8116")]
    // Each of these is a float.
    [InlineData("ABS(d.n) % 1", "402")]
    [InlineData("CEILING(d.n) % 1", "402")]
    [InlineData("FLOOR(d.n) % 1", "402")]
    [InlineData("SIGN(d.n) % 1", "402")]
    [InlineData("RADIANS(d.n) % 1", "402")]
    [InlineData("DEGREES(d.n) % 1", "402")]
    [InlineData("ROUND(d.n, 1) % 1", "402")]
    [InlineData("MAX(d.n) OVER ()", "8117")]
    [InlineData("SUM(d.n)", "8117")]
    [InlineData("COUNT(d.n)", "8117")]
    [InlineData("LAG(d.n) OVER (ORDER BY (SELECT 1))", "8117")]
    [InlineData("LAG(d.n, 1, 5) OVER (ORDER BY (SELECT 1))", "8117")]
    [InlineData("LAST_VALUE(d.n) RESPECT NULLS OVER (ORDER BY (SELECT 1))", "8117")]
    public void What_the_server_refuses_of_null_is_refused_of_the_column(string expression, string error)
    {
        foreach (var read in (string[])[expression, expression.Replace("d.n", "NULL", StringComparison.Ordinal)])
        {
            var outcome = InferProcedure.Inferred("dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {read} AS x FROM (SELECT NULL AS n) AS d;"));
            Assert.Contains(outcome.Diagnostics, d => d.Code == InferenceCodes.RefusedObject && d.Message.Contains($"(error {error})", StringComparison.Ordinal));
        }
    }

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
    [InlineData("(SELECT NULL AS n UNION ALL SELECT 5) AS d", "int null")]
    [InlineData("(VALUES (NULL), (5)) AS d (n)", "int null")]
    [InlineData("(SELECT CAST(NULL AS varchar(9)) AS n) AS d", "varchar(9)")]
    [InlineData("(SELECT -e.n AS n FROM (SELECT NULL AS n) AS e) AS d", "int null")]
    [InlineData("(SELECT (SELECT NULL) AS n) AS d", "int null")]
    [InlineData("dbo.hole AS d", "int null")]
    [InlineData("dbo.gap() AS d", "int null")]
    public void Each_source_gives_the_literal_unless_it_gives_a_type(string source, string type) =>
        Assert.Equal(type, Typed($"SELECT ISNULL(d.n, 'abc') AS x FROM {source}"));

    [Theory]
    [InlineData("MAX(d.k) AS x, d.n AS y FROM", "8120")]
    [InlineData("(d.n) AS y FROM", "8120", " GROUP BY d.k")]
    [InlineData("d.* FROM", "8120", " GROUP BY d.k")]
    [InlineData("d.k FROM", "8127", " GROUP BY d.k ORDER BY d.n")]
    [InlineData("ISNULL(MAX(d.k), d.n) AS x FROM", null)]
    [InlineData("MAX(d.k) + d.n AS x FROM", null)]
    [InlineData("CASE WHEN d.n IS NULL THEN MAX(d.k) END AS x FROM", null)]
    [InlineData("MAX(d.k) AS x, d.n + d.n AS y FROM", null)]
    [InlineData("d.k AS x, -d.n AS y FROM", null, " GROUP BY d.k")]
    [InlineData("MAX(d.k) AS x FROM", null, " HAVING d.n IS NULL")]
    [InlineData("d.k FROM", null, " GROUP BY d.k HAVING d.n IS NULL")]
    public void A_column_that_is_only_null_is_refused_beside_a_group_where_it_stands_alone(string select, string? error, string after = "")
    {
        foreach (var (source, given) in ((string, bool)[])[("(SELECT NULL AS n, 1 AS k) AS d", false), ("(VALUES (NULL, 1), (NULL, 2)) AS d (n, k)", false), ("(SELECT CAST(NULL AS int) AS n, 1 AS k) AS d", true), ("(VALUES (NULL, 1), (5, 2)) AS d (n, k)", true)])
        {
            var outcome = InferProcedure.Inferred("dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {select} {source}{after};"));
            var refused = outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).ToList();
            if (error is null && !given)
                Assert.Empty(refused);
            else
                Assert.Contains(error is null ? "(error 812" : $"(error {error})", Assert.Single(refused).Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    // The server takes each, since something makes the column an int; over a column that is only NULL it refuses it (8117).
    [InlineData("SELECT SUM(d.n) AS x FROM dbo.hole AS d")]
    [InlineData("SELECT SUM(d.n) AS x FROM dbo.gap() AS d")]
    [InlineData("SELECT SUM(d.n) AS x FROM (SELECT NULL AS n UNION ALL SELECT 5) AS d")]
    [InlineData("SELECT SUM(d.n) AS x FROM (VALUES (NULL), (5)) AS d (n)")]
    [InlineData("SELECT SUM(d.n) AS x FROM (SELECT -e.n AS n FROM (SELECT NULL AS n) AS e) AS d")]
    [InlineData("SELECT SUM(d.n) AS x FROM (SELECT (SELECT NULL) AS n) AS d")]
    [InlineData("WITH d (n, i) AS (SELECT NULL, 1 UNION ALL SELECT d.n, d.i + 1 FROM d WHERE d.i < 3) SELECT SUM(d.n) AS x FROM d")]
    public void A_column_given_a_type_is_refused_nothing(string query)
    {
        var outcome = InferProcedure.Inferred("dbo.p", ("modules.sql", Modules), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{query};"));
        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == InferenceCodes.RefusedObject);
    }

    [Theory]
    [InlineData("WITH d AS (SELECT NULL AS n) SELECT ISNULL(d.n, 'abc') AS x FROM d", "varchar(3)")]
    [InlineData("WITH d (n, i) AS (SELECT NULL, 1 UNION ALL SELECT d.n, d.i + 1 FROM d WHERE d.i < 3) SELECT ISNULL(d.n, 'abc') AS x FROM d", "int null")]
    [InlineData("SELECT NULL AS x UNION ALL SELECT NULL", "int null")]
    [InlineData("SELECT NULL AS x INTERSECT SELECT NULL", "int null")]
    [InlineData("SELECT d.n AS x FROM (SELECT NULL AS n) AS d UNION ALL SELECT 'abc'", "varchar(3) null")]
    [InlineData("SELECT ISNULL(NULL, NULL) AS x", "int null")]
    public void Whole_queries_are_typed_as_the_server_types_them(string query, string type) => Assert.Equal(type, Typed(query));
}
