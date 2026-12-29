using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Expressions whose type depends on what SQL Server folds to a constant: an int's digits beside a decimal, and whether
/// <c>COALESCE</c>, a <c>CASE</c>, <c>NULLIF</c> or a <c>UNION</c> over JSON nests as JSON or as text. Each rule rests on an
/// observation in the differential tests' <c>FoldingObservationTests</c>, made at every compatibility level from 130 to 170,
/// named where it matters (Haruspex.SqlServer.Inference's README.md, "What the server folds"; decision 0088).
/// </summary>
public partial class FoldingTests
{
    private const string Tables = """
        CREATE TABLE dbo.sale (
            id int NOT NULL PRIMARY KEY, qty int NOT NULL, price decimal(9,2) NOT NULL, frac decimal(38,38) NOT NULL,
            code varchar(10) NOT NULL);
        GO
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, x int NULL, short varchar(10) NULL);
        GO
        CREATE TABLE dbo.u (id int NOT NULL PRIMARY KEY, t_id int NOT NULL, qty int NOT NULL);
        GO
        """;

    private const string Lines = "(SELECT u.qty FROM dbo.u AS u WHERE u.t_id = t.id FOR JSON PATH)";

    private static IrDocument Procedure(string body, string parameters = "") =>
        InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\n{body}"));

    private static EquatableArray<IrField> Fields(IrDocument doc, IrType type) => doc.Types[Assert.IsType<IrRef>(type).Name].Fields;

    /// <summary>The field <paramref name="name"/> of the first result's row.</summary>
    private static IrField Field(IrDocument doc, string name)
    {
        var results = doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail)));
        return Assert.Single(Fields(doc, ((IrArray)results[0].Type).Items), f => f.Name == name);
    }

    private static IrNullRule[] Rules(IrDocument doc, string name) => [.. Field(doc, name).NullableBecause.Select(r => r.Rule)];

    private static bool IsUnknown(IrDocument doc, string name) => Field(doc, name).Type is IrUnknownType;

    /// <summary>The type and the reasons to be null of the field <c>v</c>, as one string, or why it is unknown.</summary>
    private static string Typed(IrDocument doc)
    {
        var field = Field(doc, "v");
        if (field.Type is not IrScalar { Sql: { } sql })
            return "unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail));
        return string.Join(" ", [sql, .. field.NullableBecause.Select(r => IrWireNames.Of(r.Rule))]);
    }

    // ---- an int's digits -------------------------------------------------------------------------------------------------

    [Fact]
    public void A_case_like_expression_reading_a_column_first_is_never_folded_and_counts_its_types_digits()
    {
        // Only_expressions_over_literals_are_folded_when_a_type_is_derived and
        // A_condition_on_a_column_is_never_folded_but_one_with_a_constant_or_null_may_be: decimal(9,2) divided by an int of 10
        // digits is decimal(20,13), of 1 or 2 decimal(13,6). Beside decimal(38,38) in a UNION, 10 digits give decimal(38,28).
        static string Divided(string divisor) => Typed(Procedure($"SELECT s.price / {divisor} AS v FROM dbo.sale AS s CROSS JOIN (SELECT 21 AS days) AS w;"));
        foreach (var divisor in (string[])[
            "CASE WHEN s.id > 0 THEN 5 ELSE 70 END", "IIF(s.qty IN (1, 2) AND s.code LIKE 'a%', 5, 70)", "CASE s.id WHEN 1 THEN 5 ELSE 70 END",
            "IIF(NOT (s.id BETWEEN 1 AND 2), 5, 70)", "IIF(w.days = 21, 5, 70)", "COALESCE(s.qty, 5)", "NULLIF(w.days, 0)", "ISNULL(5, 70)", "ISNULL(w.days, 1)",
        ])
        {
            Assert.StartsWith("decimal(20,13)", Divided(divisor), StringComparison.Ordinal);
        }

        Assert.Equal("decimal(38,28) precision-loss", Typed(Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT IIF(s.id > 0, 1, 2) FROM dbo.sale AS s;")));
    }

    // What_an_aggregate_or_a_window_picks_counts_its_types_digits_though_every_row_has_one_literal.
    [Theory]
    [InlineData("MAX(3)")]
    [InlineData("MIN(3)")]
    [InlineData("MAX(DISTINCT 3)")]
    [InlineData("MAX(-70000)")]
    [InlineData("-MAX(3)")]
    [InlineData("MAX(NULLIF(70000, 4))")]
    [InlineData("MAX(IIF(1 = 1, 3, 4))")]
    [InlineData("MAX(3) OVER ()")]
    [InlineData("MIN(3) OVER (PARTITION BY s.id)")]
    [InlineData("FIRST_VALUE(3) OVER (ORDER BY s.id)")]
    [InlineData("LAST_VALUE(3) OVER (ORDER BY s.id)")]
    [InlineData("LAG(3, 0) OVER (ORDER BY s.id)")]
    [InlineData("LEAD(3) OVER (ORDER BY s.id)")]
    [InlineData("LAG(3, 1, 4) OVER (ORDER BY s.id)")]
    [InlineData("PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY l.three) OVER ()")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY l.three)")]
    [InlineData("MAX(l.three)")]
    [InlineData("LAG(l.three, 0) OVER (ORDER BY s.id)")]
    public void What_an_aggregate_or_a_window_picks_counts_its_types_digits(string picked)
    {
        const string From = "FROM dbo.sale AS s CROSS JOIN (SELECT 3 AS three) AS l";
        var price = picked.Contains("OVER", StringComparison.Ordinal) ? "s.price" : "MAX(s.price)";
        Assert.StartsWith("decimal(20,13)", Typed(Procedure($"SELECT {price} / {picked} AS v {From};")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,28)", Typed(Procedure($"SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT {picked} {From};")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,28)", Typed(Procedure($"SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT w.v FROM (SELECT {picked} AS v {From}) AS w;")), StringComparison.Ordinal);
    }

    [Theory]
    // The_value_of_an_unpivot_counts_its_types_digits_but_a_literal_it_keeps_its_own: beside decimal(38,38), n digits give decimal(38, 38 - n).
    // Whether the IIF is folded isn't told, so it is unknown where the server gives decimal(38,28).
    [InlineData("", "u.n FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "u.n FROM (SELECT 3 AS a) AS s UNPIVOT (n FOR c IN (a)) AS u", "decimal(38,28)")]
    [InlineData("", "u.n FROM (SELECT -70000 AS a, -70000 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "u.n FROM (SELECT x.a, x.b FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS x) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("WITH s AS (SELECT 3 AS a, 4 AS b) ", "u.n FROM s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "u.n FROM (VALUES (3, 4)) AS s(a, b) UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "u.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3, 4)) AS s(a, b) UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "w.n FROM (SELECT u.n FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u) AS w", "decimal(38,28)")]
    [InlineData("", "IIF(1 = 1, u.n, 2) FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "unknown")]
    [InlineData("", "COALESCE(u.n, 2) FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,28)")]
    [InlineData("", "u.k FROM (SELECT 7 AS k, 3 AS a, 4 AS b) AS s UNPIVOT (n FOR c IN (a, b)) AS u", "decimal(38,37)")]
    [InlineData("", "q.k FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (MAX(v) FOR y IN ([1], [2])) AS q", "decimal(38,37)")]
    [InlineData("", "q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (MAX(v) FOR y IN ([1], [2])) AS q", "decimal(38,28)")]
    [InlineData("", "q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (SUM(v) FOR y IN ([1], [2])) AS q", "decimal(38,28)")]
    [InlineData("", "q.[1] FROM (SELECT 7 AS k, 1 AS y, 3 AS v) AS s PIVOT (COUNT(v) FOR y IN ([1], [2])) AS q", "decimal(38,28)")]
    [InlineData("", "t.n FROM (VALUES (3)) AS t(n)", "decimal(38,37)")]
    [InlineData("", "t.n FROM (VALUES (3), (4)) AS t(n)", "decimal(38,28)")]
    [InlineData("", "t.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3)) AS t(n)", "decimal(38,37)")]
    [InlineData("", "t.n FROM (SELECT 1 AS one) AS o CROSS APPLY (VALUES (3), (4)) AS t(n)", "decimal(38,28)")]
    [InlineData("", "t.n FROM (SELECT 1 AS one) AS o OUTER APPLY (VALUES (3)) AS t(n)", "decimal(38,37)")]
    [InlineData("", "w.n FROM (SELECT t.n FROM (VALUES (3)) AS t(n)) AS w", "decimal(38,37)")]
    [InlineData("", "w.n FROM (SELECT 3 AS n UNION ALL SELECT 4) AS w", "decimal(38,28)")]
    [InlineData("WITH w AS (SELECT 3 AS n) ", "w.n FROM w", "decimal(38,37)")]
    public void The_value_of_an_unpivot_counts_its_types_digits_but_a_literal_it_keeps_its_own(string with, string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure($"{with}SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT {query};")), StringComparison.Ordinal);

    [Theory]
    // An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types: beside decimal(38,38), n digits give decimal(38, 38 - n).
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 3) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 70000) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 70000 AS n INTERSECT SELECT 3) AS q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT -70000 AS n INTERSECT SELECT 3) AS q", "decimal(38,32)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT x.a AS n FROM (SELECT 3 AS a) AS x INTERSECT SELECT y.a FROM (SELECT 70000 AS a) AS y) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n INTERSECT SELECT 70000) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT MAX(3)) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT MAX(3) AS n INTERSECT SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(3 AS smallint) AS n INTERSECT SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT CAST(3 AS bigint)) AS q", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT (SELECT 70000 UNION SELECT 800)) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM ((SELECT 3 AS n UNION ALL SELECT 70000) INTERSECT SELECT 800) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n INTERSECT SELECT 70000 UNION SELECT 800) AS q", "decimal(38,28)")]
    [InlineData("WITH c AS (SELECT 3 AS n), w AS (SELECT c.n FROM c INTERSECT SELECT 70000) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM w", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 INTERSECT SELECT 70000)", "decimal(38,37)")]
    [InlineData("SELECT 3 AS v INTERSECT SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38))", "decimal(38,37)")]
    [InlineData("SELECT q.n + CAST(0.5 AS decimal(38,38)) AS v FROM (SELECT 3 AS n INTERSECT SELECT 70000) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 3) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 70000) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 70000 AS n EXCEPT SELECT 3) AS q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT -70000 AS n EXCEPT SELECT 3) AS q", "decimal(38,32)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT x.a AS n FROM (SELECT 3 AS a) AS x EXCEPT SELECT y.a FROM (SELECT 70000 AS a) AS y) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n EXCEPT SELECT 70000) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT MAX(3)) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT MAX(3) AS n EXCEPT SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(3 AS smallint) AS n EXCEPT SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT CAST(3 AS bigint)) AS q", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT (SELECT 70000 UNION SELECT 800)) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM ((SELECT 3 AS n UNION ALL SELECT 70000) EXCEPT SELECT 800) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n EXCEPT SELECT 70000 UNION SELECT 800) AS q", "decimal(38,28)")]
    [InlineData("WITH c AS (SELECT 3 AS n), w AS (SELECT c.n FROM c EXCEPT SELECT 70000) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.n FROM w", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 EXCEPT SELECT 70000)", "decimal(38,37)")]
    [InlineData("SELECT 3 AS v EXCEPT SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38))", "decimal(38,37)")]
    [InlineData("SELECT q.n + CAST(0.5 AS decimal(38,38)) AS v FROM (SELECT 3 AS n EXCEPT SELECT 70000) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT 3 INTERSECT SELECT 70000", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT 3 EXCEPT SELECT 70000", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT 3 INTERSECT SELECT 70000)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v EXCEPT (SELECT 3 EXCEPT SELECT 70000)", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION SELECT 70000) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION SELECT 70000)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION (SELECT 70000 UNION SELECT 800))", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION SELECT 70000)", "decimal(38,28)")]
    [InlineData("SELECT 3 AS v UNION SELECT 70000 UNION ALL SELECT CAST(0.5 AS decimal(38,38))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION ALL SELECT 3) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT 3 AS n UNION ALL SELECT 70000) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION ALL SELECT 70000)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT 3 UNION ALL (SELECT 70000 UNION ALL SELECT 800))", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT 3 UNION ALL SELECT 70000)", "decimal(38,28)")]
    [InlineData("SELECT 3 AS v UNION ALL SELECT 70000 UNION SELECT CAST(0.5 AS decimal(38,38))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS smallint) UNION ALL SELECT NULL)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS tinyint) UNION ALL SELECT NULL)", "decimal(38,35)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS bigint) UNION ALL SELECT 3)", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT 3 INTERSECT SELECT CAST(3 AS bigint))", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION (SELECT CAST(3 AS smallint) UNION (SELECT NULL UNION SELECT CAST(3 AS tinyint)))", "decimal(38,33)")]
    public void An_intersect_and_an_except_count_the_digits_of_their_first_query_and_a_union_its_types(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";")), StringComparison.Ordinal);

    [Theory]
    [InlineData("(SELECT IIF(1 = 1, 4, 70000) INTERSECT SELECT 3)")]
    [InlineData("(SELECT IIF(1 = 1, 5, t.id) FROM dbo.t AS t EXCEPT SELECT 3)")]
    [InlineData("SELECT * FROM (SELECT IIF(1 = 1, 5, t.id) AS n FROM dbo.t AS t) AS q")]
    [InlineData("(SELECT IIF(1 = 1, 4, t.id) FROM dbo.t AS t UNION ALL SELECT COALESCE(NULL, 5))")]
    [InlineData("SELECT q.* FROM (SELECT IIF(1 = 1, 5, t.id) AS n FROM dbo.t AS t EXCEPT SELECT 3) AS q")]
    // Neither a set operation's column nor a star's has an expression of its own to name.
    public void A_column_without_an_expression_that_may_be_folded_is_unknown_and_says_where_it_is(string query)
    {
        var typed = Typed(Procedure($"SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL {query};"));
        Assert.Contains("whether SQL Server folds the column at p.sql:2:", typed, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT * FROM (SELECT CONCAT('[', t.short, ']') AS j FROM dbo.t AS t) AS q")]
    [InlineData("(SELECT CONCAT('[', t.short, ']') FROM dbo.t AS t EXCEPT SELECT '[]')")]
    [InlineData("SELECT * FROM (SELECT (SELECT t.id FROM dbo.t AS t FOR JSON PATH) AS j) AS q")]
    [InlineData("SELECT * FROM (SELECT t.short AS j FROM dbo.t AS t) AS q")]
    public void A_column_without_an_expression_beside_json_is_typed_or_unknown(string query)
    {
        Assert.NotEmpty(Typed(Procedure($"SELECT (SELECT t.id FROM dbo.t AS t FOR JSON PATH) AS v UNION ALL {query};")));
        Assert.NotEmpty(Typed(Procedure($"SELECT JSON_QUERY('[1]') AS v UNION ALL {query};")));
    }

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 4)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(-70000, 4)", "decimal(38,32)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(2147483647, 4)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 70000)", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3, 4)", "decimal(38,35)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(300, 4)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3, 3)", "decimal(38,35)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(3000000000, 4)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(70000, 4), 5)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF((70000), 4)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (NULLIF(70000, 4))", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT +NULLIF(70000, 4)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -NULLIF(70000, 4)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, NULL)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, '4')", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, 4.0)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, $4)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, @d)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT @d", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (SELECT 3)", "decimal(38,28)")]
    [InlineData("SELECT @d * 1.5 AS v", "numeric(13,1)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, (SELECT 4))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, (NULLIF(70000, 4)))", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT ISNULL(NULL, 3)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT ISNULL(NULL, 70000)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(3 AS int)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(70000 AS int)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -(3)", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT -(70000)", "decimal(38,32)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT (70000)", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CAST(NULL AS int) AS int)", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(70000 AS int), 4)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(NULLIF(3, 3) AS int)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(COUNT(*), 0)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 4) AS n) AS q", "decimal(38,33)")]
    [InlineData("WITH q AS (SELECT NULLIF(70000, 4) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 4) AS n EXCEPT SELECT 9) AS q", "decimal(38,33)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(70000, 4)) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 70000) AS n) AS q", "decimal(38,37)")]
    [InlineData("WITH q AS (SELECT NULLIF(70000, 70000) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(70000, 70000) AS n EXCEPT SELECT 9) AS q", "decimal(38,37)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(70000, 70000)) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(-70000, 4) AS n) AS q", "decimal(38,32)")]
    [InlineData("WITH q AS (SELECT NULLIF(-70000, 4) AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM q", "decimal(38,32)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULLIF(-70000, 4) AS n EXCEPT SELECT 9) AS q", "decimal(38,32)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(-70000, 4)) AS v", "decimal(38,32)")]
    [InlineData("SELECT IIF(p.id > 0, CAST(0.5 AS decimal(38,38)), NULLIF(70000, 4)) AS v FROM dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT 3 AS n) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT 70000 AS n) AS q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT NULLIF(70000, 4) AS n) AS q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n) FROM (SELECT CAST(NULL AS int) AS n) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, q.n, NULL) FROM (SELECT 3 AS n) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, +q.n) FROM (SELECT 3 AS n) AS q", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(q.n AS int) FROM (SELECT 3 AS n) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + +NULLIF(3, 4) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + +NULLIF(70000, 4) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + COALESCE(NULL, (NULLIF(3, 4))) AS v", "decimal(38,37)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), +q.n) AS v FROM (SELECT 3 AS n) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + +q.n AS v FROM (SELECT 3 AS n) AS q", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(3 AS int), 1 + 2)", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(LEN('abc'), 3)", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(IIF(1 = 1, NULL, 3) AS int)", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(NULLIF(CAST(3 AS int), 3) AS int)", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CAST(q.n AS int) AS int) FROM (SELECT CAST(NULL AS int) AS n) AS q", "unknown: ")]
    // The observation of the same name; what may be folded to NULL by a rule not worked out here is unknown.
    public void What_folds_to_an_int_literal_or_to_a_constant_column_counts_its_digits_as_a_query(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS smallint) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS tinyint) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(NULL AS bigint) AS v", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CAST(NULL AS smallint) AS smallint) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + TRY_CAST(NULL AS smallint) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + COALESCE(NULL, CAST(NULL AS smallint)) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(NULL AS smallint), 4) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + +CAST(NULL AS smallint) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + -CAST(NULL AS smallint) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(3 AS smallint) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) * CAST(NULL AS smallint) AS v", "decimal(38,36)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), CAST(NULL AS smallint)) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + q.n AS v FROM (SELECT CAST(NULL AS smallint) AS n) AS q", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(3 AS smallint), 3) AS v", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CAST(NULL AS int) AS smallint) AS v", "unknown: ")]
    // The observation of the same name.
    public void A_null_and_a_nullif_of_constants_count_one_digit_in_arithmetic_whatever_integer_they_are(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULL) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, CAST(NULL AS int)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, NULL) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(q.m, CAST(NULL AS int))) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(q.m, NULL)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(q.m, CAST(NULL AS int)) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p) AS w", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(q.m, NULL) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p) AS w", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.k, TRY_CAST(NULL AS smallint)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.z, CONVERT(int, NULL)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, CAST(NULL AS varchar(9))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULLIF(CAST(NULL AS int), 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, IIF(1 = 1, NULL, 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(COALESCE(NULL, q.m), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(q.m, CAST(NULL AS int)), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, q.z) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, 4) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, (SELECT CAST(NULL AS int))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, q.z) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, @@ROWCOUNT) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(@d, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF((SELECT 4), CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(p.id, CAST(NULL AS int)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(NULL AS int), q.m) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(NULL AS int), q.m) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT COALESCE(CAST(0.5 AS decimal(38,38)), NULLIF(CAST(NULL AS int), q.m)) AS v FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT w.x FROM (SELECT NULLIF(CAST(NULL AS int), q.m) AS x FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p) AS w", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CAST(NULL AS int), (SELECT 4)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL), p.id) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(CAST(NULL AS int), q.m), @d) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, ABS(CAST(NULL AS int))) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, NULLIF(CAST(NULL AS int), q.m)) FROM (SELECT 70000 AS m, 3 AS k, CAST(NULL AS int) AS z, CAST(NULL AS smallint) AS s) AS q CROSS JOIN dbo.t AS p", "unknown: ")]
    // The observation of the same name; where whether the second is a NULL constant isn't worked out, the digits are uncertain.
    public void A_nullif_with_a_null_constant_is_its_first_argument_and_a_null_one_counts_one_digit(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL)", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, 1)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(int, NULL, 1) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, 0)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, NULL)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, NULL, @d)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT TRY_CONVERT(int, NULL, 1)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + TRY_CONVERT(int, NULL, NULL) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, CONVERT(int, NULL, 1))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(CONVERT(int, NULL, 1) AS int)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), NULL)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), CAST(NULL AS int))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CONVERT(int, NULL, 1), CAST(NULL AS int)) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, NULL, 1), NULLIF(CAST(NULL AS int), @d))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(NULL, CONVERT(int, NULL, 1))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT COALESCE(CAST(NULL AS int), CONVERT(int, NULL, 1))", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT +CONVERT(int, NULL, 1)", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL) AS v", "decimal(38,37)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CONVERT(smallint, NULL, 1) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(TRY_CONVERT(smallint, NULL, 1), NULL) AS v", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + CAST(CONVERT(smallint, NULL, 1) AS smallint) AS v", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CONVERT(int, q.z, 1) FROM (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(CONVERT(int, q.m, 1), NULL) FROM (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    // The observation of the same name; a smallint NULLIF that isn't two literals may count one digit, so it is uncertain.
    public void A_null_converted_with_a_style_counts_its_types_digits(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(1, d.n) AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,37)")]
    [InlineData("SELECT NULLIF(1, d.n) / 3.0 AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "numeric(8,6)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, (d.n)) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(q.m, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(q.m, d.n) AS v FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(@d, d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(NULLIF(70000, d.n), d.n) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (VALUES (NULL), (NULL)) AS d (n) CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT NULL AS n UNION ALL SELECT NULL) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM (SELECT e.n FROM (SELECT NULL AS n) AS e) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("WITH d AS (SELECT NULL AS n) SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n) FROM d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "decimal(38,33)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, CAST(d.n AS int)) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT NULLIF(70000, d.n + 1) FROM (SELECT NULL AS n) AS d CROSS JOIN (SELECT 70000 AS m, CAST(NULL AS int) AS z) AS q CROSS JOIN dbo.t AS p", "unknown: ")]
    // The observation of the same name; where the column is written inside a second argument, the digits are uncertain.
    public void A_nullif_with_a_column_that_is_only_null_is_its_first_argument(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ROWCOUNT, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ERROR, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@TRANCOUNT, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@FETCH_STATUS, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@NESTLEVEL, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@CURSOR_ROWS, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@MAX_CONNECTIONS, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(CAST(@@ROWCOUNT AS int), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@ROWCOUNT + 1, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(month, GETDATE()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSDATETIME()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, GETUTCDATE()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, CURRENT_TIMESTAMP), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSUTCDATETIME()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEPART(year, SYSDATETIMEOFFSET()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(YEAR(GETDATE()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(DATEDIFF(day, '20200101', GETDATE()), 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@OPTIONS, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@TEXTSIZE, 0) AS v", "decimal(38,28)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) + NULLIF(@@LOCK_TIMEOUT, 0) AS v", "decimal(38,28)")]
    // The observation of the same name.
    public void A_nullif_over_the_time_or_a_value_of_the_session_is_never_folded(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money) INTERSECT SELECT 0)", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v INTERSECT (SELECT CAST(3 AS money) INTERSECT SELECT CAST(3 AS bigint))", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money))", "decimal(38,23)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT CAST(3 AS bigint) INTERSECT SELECT CAST(3 AS money)", "decimal(38,23)")]
    [InlineData("SELECT DISTINCT x.n AS v FROM (SELECT CAST(3 AS bigint) AS n UNION SELECT CAST(3 AS bigint)) AS x UNION ALL SELECT 2147483647 UNION ALL SELECT CAST(3 AS money) INTERSECT SELECT CAST(0.5 AS decimal(38,38))", "decimal(38,19)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL (SELECT IIF(1 = 1, 4, 70000) AS n EXCEPT SELECT CAST(1.5 AS decimal(10,2)))", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT COALESCE(NULL, 5) AS n EXCEPT SELECT CAST(1.5 AS decimal(10,2))) AS q", "decimal(38,30)")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT CAST(1.5 AS decimal(10,2)) AS n INTERSECT SELECT IIF(1 = 0, 70000, 4)) AS q", "unknown: ")]
    [InlineData("SELECT CAST(0.5 AS decimal(38,38)) AS v UNION ALL SELECT q.n FROM (SELECT NULL AS n UNION ALL SELECT 1.5 UNION ALL SELECT COALESCE(NULL, 5)) AS q", "decimal(38,37)")]
    // The observation of the same name; beside an int that may be folded the decimal's precision isn't certain.
    public void A_run_in_parentheses_gives_every_operand_to_the_step_around_it_and_a_folded_int_widens_no_decimal(string query, string type) =>
        Assert.StartsWith(type, Typed(Procedure(query + ";", "@d int")), StringComparison.Ordinal);

    [Fact]
    public void The_greatest_of_one_literal_divides_to_the_scale_the_server_gives() =>
        // numeric(7,6), which it was before, refuses the .333333333333 the server returns.
        Assert.StartsWith("numeric(13,12)", Typed(Procedure("SELECT 1.0 / MAX(3) AS v;")), StringComparison.Ordinal);

    [Fact]
    public void A_derived_tables_literal_counts_its_types_digits_inside_an_expression()
    {
        // A_derived_tables_literal_counts_its_own_digits_only_as_a_set_operations_query: as the query of a UNION it counts its
        // own (above), but divided into a decimal, in parentheses, through a CTE or a VALUES list, it counts 10, so
        // decimal(9,2) / it is decimal(20,13), not decimal(13,6).
        Assert.StartsWith("decimal(20,13)", Typed(Procedure("SELECT s.price / w.days AS v FROM dbo.sale AS s CROSS JOIN (SELECT 21 AS days) AS w;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(20,13)", Typed(Procedure("SELECT s.price / (w.days) AS v FROM dbo.sale AS s CROSS JOIN (SELECT 21 AS days) AS w;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(20,13)", Typed(Procedure("WITH w AS (SELECT 21 AS days) SELECT s.price / w.days AS v FROM dbo.sale AS s CROSS JOIN w;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(20,13)", Typed(Procedure("SELECT s.price / r.days AS v FROM dbo.sale AS s CROSS JOIN (VALUES (21)) AS r(days);")), StringComparison.Ordinal);
        Assert.Equal("decimal(38,37) precision-loss", Typed(Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT (w.one) FROM (SELECT 1 AS one) AS w;")));
        Assert.Equal("decimal(38,28) precision-loss", Typed(Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT ISNULL(w.one, 2) FROM (SELECT 1 AS one) AS w;")));
    }

    [Theory]
    [InlineData("s.frac + -70000", "decimal(38,32)")]
    [InlineData("s.frac - -70000", "decimal(38,32)")]
    [InlineData("s.frac + (-70000)", "decimal(38,32)")]
    [InlineData("s.frac + NULLIF(-70000, 0)", "decimal(38,32)")]
    [InlineData("s.frac + NULLIF(NULLIF(-70000, 0), 0)", "decimal(38,32)")]
    [InlineData("s.price / NULLIF(-70000, 0)", "decimal(16,9)")]
    [InlineData("s.frac + -9999", "decimal(38,34)")]
    [InlineData("s.frac + -100000", "decimal(38,32)")]
    // A_negative_five_digit_literal_counts_six_digits_at_every_level_alone_or_folded_from_nullif: price is decimal(9,2), so
    // divided by six digits its scale is 2 + 6 + 1.
    public void A_negative_five_digit_literal_counts_six_digits_alone_or_folded_from_nullif(string expression, string type) =>
        Assert.StartsWith(type + " ", Typed(Procedure($"SELECT {expression} AS v FROM dbo.sale AS s;")) + " ", StringComparison.Ordinal);

    [Fact]
    public void Nullif_of_two_literals_counts_the_digits_it_folds_to_and_a_tinyint_its_types_as_a_query()
    {
        // Nullif_of_two_literals_is_folded_and_outside_arithmetic_a_tinyint_counts_its_types_digits.
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(1, 0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(5, 5.0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,33)", Typed(Procedure("SELECT s.frac + NULLIF(70000, 0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(1, '0') AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,35)", Typed(Procedure("SELECT s.frac + NULLIF(1, s.id) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,35)", Typed(Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT NULLIF(1, 0) FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,35)", Typed(Procedure("SELECT COALESCE(s.frac, NULLIF(1, 0)) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);

        // Nested, it folds however deep; a NULLIF of a literal and a constant it can't work out here is unknown.
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(NULLIF(1, 0), 0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,33)", Typed(Procedure("SELECT s.frac + NULLIF(NULLIF(70000, 0), 0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(1, NULLIF(0, 1)) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,37)", Typed(Procedure("SELECT s.frac + NULLIF(NULLIF(21, 0), 21) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,35)", Typed(Procedure("SELECT s.frac + NULLIF(NULLIF(NULLIF(123, 0), 0), 0) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("unknown: ", Typed(Procedure("SELECT s.frac + NULLIF(1, IIF(1 = 1, 0, 1)) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(38,35)", Typed(Procedure("SELECT IIF(s.id > 0, s.frac, NULLIF(1, 0)) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
    }

    // ---- JSON ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Case_and_iif_over_json_on_a_tables_column_with_a_last_result_of_null_or_a_literal_are_text()
    {
        // A_case_over_json_on_a_tables_column_is_text_where_its_last_result_is_null_or_a_literal: never folded to one result, and
        // text in FOR JSON and json_object alike. JSON text of what the results hold, the literal parsed; NULL where no WHEN holds.
        var doc = Procedure($$"""
            SELECT t.id, CASE WHEN t.id = 1 THEN {{Lines}} ELSE '[]' END AS a, IIF(t.x > 0, {{Lines}}, NULL) AS b,
                   CASE WHEN t.x <> 0 THEN JSON_QUERY(JSON_OBJECT('system': 'x', 'id': t.x)) END AS c,
                   CASE WHEN t.x = 2 THEN JSON_OBJECT('id': t.x) ELSE JSON_QUERY(N'{"id":0}') END AS d
            FROM dbo.t AS t FOR JSON PATH;
            """);
        var a = Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content);
        Assert.Null(a.MinItems);
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "b").Type).Content);
        Assert.Equal([IrNullRule.EmptySubquery, IrNullRule.NullLiteral], Rules(doc, "b"));
        Assert.Equal(["system", "id"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "c").Type).Content!).Select(f => f.Name));
        Assert.Equal([IrNullRule.NoBranchMatched], Rules(doc, "c"));
        Assert.Equal(["id"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "d").Type).Content!).Select(f => f.Name));
    }

    [Theory]
    [InlineData("FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.id = u.id + 1 WHERE t.id IS NULL", false)]
    [InlineData("FROM dbo.t AS t RIGHT JOIN dbo.t AS u ON t.id = u.id + 1", false)]
    [InlineData("FROM dbo.t AS u FULL JOIN dbo.t AS t ON t.id = u.id + 1", false)]
    [InlineData("FROM dbo.t AS u LEFT JOIN (dbo.t AS t JOIN dbo.t AS w ON w.id = t.id) ON t.id = u.id", false)]
    [InlineData("FROM dbo.t AS t", true)]
    [InlineData("FROM dbo.t AS t LEFT JOIN dbo.t AS u ON u.id = t.id + 1 WHERE u.id IS NULL", true)]
    [InlineData("FROM dbo.t AS u LEFT JOIN dbo.t AS t ON t.id = u.id WHERE t.id = 2", true)]
    public void A_case_over_json_on_is_null_is_typed_only_where_no_outer_join_may_leave_the_column_without_a_row(string from, bool typed)
    {
        // Is_null_of_a_column_of_an_outer_join_without_a_match_is_folded_and_the_case_nests_as_its_result_does,
        // Is_null_of_a_stored_column_is_not_folded_where_its_row_is_there.
        var doc = Procedure($"SELECT JSON_OBJECT('a': CASE WHEN t.x IS NULL THEN JSON_OBJECT('id': 1) END, 'b': IIF((t.x IS NULL), JSON_QUERY('{{}}'), JSON_OBJECT('id': 1)), "
            + $"'c': CASE WHEN t.x = 1 THEN JSON_OBJECT('id': 1) END) AS v {from};");
        var fields = Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "v").Type).Content!);
        Assert.IsType<IrJsonText>(fields.Single(f => f.Name == "c").Type);
        foreach (var name in new[] { "a", "b" })
            Assert.Equal(typed, fields.Single(f => f.Name == name).Type is not IrUnknownType);
        Assert.Equal(!typed, doc.Unknowns.Any(u => u.Detail.Contains("side of an outer join has no matching row", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(150, false)]
    [InlineData(160, true)]
    [InlineData(170, true)]
    public void A_case_over_json_on_is_not_null_is_typed_only_at_a_level_known_to_be_160_or_above(int? level, bool typed)
    {
        // A_column_proved_not_null_is_folded_in_is_not_null_at_levels_130_to_150_under_recompile_and_then_nests_as_json_outside_for_json:
        // below 160 the server may fold IS NOT NULL to TRUE, and json_object then nests the CASE as JSON. A folder of
        // scripts records no level; a project records one. IS NULL is never folded to TRUE that way, so it is text at any level.
        const string Body = """
            CREATE PROCEDURE dbo.p AS
            SELECT JSON_OBJECT('a': CASE WHEN t.x IS NOT NULL THEN JSON_OBJECT('id': t.x) END,
                               'b': CASE WHEN t.x IS NULL THEN NULL WHEN t.id = 1 THEN JSON_OBJECT('id': t.id) END) AS v
            FROM dbo.t AS t FOR JSON PATH;
            """;
        using var dir = new TempDirectory();
        dir.File("db/tables.sql", Tables);
        dir.File("db/p.sql", Body);
        IrDocument doc;
        if (level is null)
        {
            doc = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", Body));
        }
        else
        {
            var project = dir.File("db/db.sqlproj", $"""
                <Project Sdk="Microsoft.Build.Sql/2.3.0">
                  <PropertyGroup>
                    <Name>db</Name>
                    <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
                    <CompatibilityMode>{level}</CompatibilityMode>
                  </PropertyGroup>
                </Project>
                """);
            var loaded = SqlProject.LoadProject(project, []);
            Assert.Empty(loaded.Diagnostics);
            doc = loaded.Infer(loaded.Procedures).Expected();
        }

        var fields = Fields(doc, Field(doc, "v").Type);
        Assert.IsType<IrJsonText>(Assert.Single(fields, f => f.Name == "b").Type);
        var a = Assert.Single(fields, f => f.Name == "a").Type;
        if (typed)
        {
            Assert.IsType<IrJsonText>(a);
        }
        else
        {
            Assert.IsType<IrUnknownType>(a);
            var why = level is null ? "the scripts don't record the database's level" : $"the project's level is {level}";
            Assert.Contains(doc.Unknowns, u => u.Detail.Contains("below compatibility level 160 under OPTION (RECOMPILE)", StringComparison.Ordinal) && u.Detail.Contains(why, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Case_iif_choose_and_nullif_over_json_that_may_nest_as_json_are_not_typed()
    {
        // A derived table's column nests as its reader nests it. In json_object a CASE whose last result is JSON built here nests
        // as JSON, a condition on a parameter is folded under OPTION (RECOMPILE), and OR 1 = 1 is folded
        // (A_case_over_json_on_a_tables_column_is_text_where_its_last_result_is_null_or_a_literal); CHOOSE(1, …) is folded at 150
        // and above (A_case_the_plan_may_fold_nests_as_json_in_a_constructor_and_a_functions_column_as_its_reader_nests_it);
        // NULLIF over live JSON nests as JSON in json_object only (Nullif_over_json_text_is_text_or_null_in_every_context).
        var doc = Procedure($"""
            SELECT d.id, d.a, d.b, d.c, d.d, d.e
            FROM (SELECT t.id, CASE WHEN t.x IS NULL THEN NULL ELSE JSON_OBJECT('id': t.x) END AS a, IIF(@p = 1, {Lines}, '[]') AS b,
                         CHOOSE(t.id, {Lines}, '[]') AS c, NULLIF({Lines}, '[]') AS d, CASE WHEN t.x = 1 OR 1 = 1 THEN {Lines} END AS e
                  FROM dbo.t AS t) AS d
            FOR JSON PATH;
            """, "@p int");
        foreach (var name in new[] { "a", "b", "c", "d", "e" })
            Assert.True(IsUnknown(doc, name), name);
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("json_object (observed), which one shape can't say", StringComparison.Ordinal));
        string Why(string name) => Assert.Single(doc.Unknowns, u => u.Path == $"results[0][].{name}").Detail;
        Assert.Contains("a derived table's or a function's column nests as its reader nests it", Why("a"), StringComparison.Ordinal);
        Assert.Contains("which a Query Store hint or a plan guide can add", Why("b"), StringComparison.Ordinal);
        Assert.Contains("CHOOSE nests as JSON", Why("c"), StringComparison.Ordinal);
        Assert.Contains("which a Query Store hint or a plan guide can add", Why("e"), StringComparison.Ordinal);
        foreach (var name in new[] { "a", "b", "c", "e" })
            Assert.EndsWith("json_query around it makes it JSON wherever it nests.", Why(name), StringComparison.Ordinal);
    }

    [Fact]
    public void A_case_directly_a_column_of_for_json_is_text_on_a_parameter_with_any_last_result_and_on_is_not_null()
    {
        // A_case_directly_a_column_of_for_json_is_text_wherever_its_first_condition_is_not_folded_when_the_type_is_derived: FOR
        // JSON decides when it derives the type, which folds no parameter and no column, so these are JSON text of their results'
        // JSON, at any level. A first condition of literals is folded, and in a derived table or another CASE the CASE is not the
        // column itself, so those are not typed.
        var doc = Procedure($$"""
            SELECT t.id, CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END AS a,
                   CASE WHEN t.x = 1 THEN JSON_OBJECT('id': t.id) ELSE JSON_ARRAY(t.id) END AS b,
                   CASE WHEN t.x IS NOT NULL THEN JSON_QUERY(JSON_OBJECT('id': t.x)) END AS c,
                   IIF(@p = 1, {{Lines}}, '[]') AS d, CASE @p WHEN 1 THEN JSON_OBJECT('id': t.id) END AS e,
                   CASE WHEN 1 = 1 THEN JSON_OBJECT('id': t.id) END AS f,
                   (SELECT u.v FROM (SELECT CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END AS v) AS u) AS g,
                   CASE WHEN t.id > 0 THEN CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END END AS h
            FROM dbo.t AS t FOR JSON PATH;
            """, "@p int");
        Assert.Equal(["id"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content!).Select(f => f.Name));
        Assert.Equal([IrNullRule.NoBranchMatched], Rules(doc, "a"));
        Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(Field(doc, "b").Type).Content);
        Assert.Equal(["id"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "c").Type).Content!).Select(f => f.Name));
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "d").Type).Content);
        Assert.IsType<IrJsonText>(Field(doc, "e").Type);
        foreach (var name in new[] { "f", "g", "h" })
            Assert.True(IsUnknown(doc, name), name);
    }

    [Fact]
    public void A_case_directly_a_value_of_a_constructor_whose_last_result_is_json_built_here_is_that_json_whatever_its_conditions()
    {
        // A_case_directly_a_value_of_a_constructor_whose_last_result_is_json_built_here_is_json_over_a_whole_table and
        // A_case_whose_last_result_is_a_for_json_or_aggregate_subquery_is_json_as_a_value_of_a_constructor: json_object and
        // json_array write such a CASE as JSON whether the plan folds it or not, so it is the JSON of its results. json_modify
        // writes it as the plan decides
        // (A_case_whose_last_result_is_json_built_here_is_json_in_json_object_and_json_array_in_any_query_with_a_from_but_not_in_json_modify).
        // With a last result of NULL, none or json_query of a literal, the CASE nests as the plan folds it: text on a column,
        // unknown on a parameter. A string literal result, CHOOSE and a derived table's column are not typed either, and an
        // aggregate's value is text unless folded. json_query around a CASE with a result that may not be JSON is error 13609, so
        // its reason doesn't offer it.
        var doc = Procedure($$"""
            SELECT t.id,
                   JSON_OBJECT('a': CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) ELSE JSON_OBJECT('id': t.x) END,
                               'b': CASE WHEN t.x IS NOT NULL THEN NULL ELSE {{Lines}} END,
                               'c': IIF(t.x > 0, JSON_ARRAY(t.id), JSON_ARRAY(t.x)),
                               'd': CASE WHEN t.x = 1 THEN N'[1]' ELSE JSON_ARRAY(t.id) END,
                               'e': CHOOSE(t.id, JSON_OBJECT('id': t.id), JSON_ARRAY(t.id)),
                               'f': CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END,
                               'h': CASE WHEN t.x = 1 THEN JSON_OBJECT('id': t.id) ELSE NULL END,
                               'i': CASE WHEN t.x = 1 THEN JSON_OBJECT('id': t.id) ELSE JSON_QUERY(N'[]') END,
                               'j': CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) ELSE NULL END,
                               'k': CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) ELSE JSON_QUERY(N'[]') END) AS o,
                   JSON_ARRAY(CASE WHEN t.x IS NOT NULL THEN JSON_OBJECT('id': t.id) ELSE JSON_OBJECT('id': t.x) END) AS r,
                   JSON_MODIFY(N'{}', '$.m', CASE WHEN @p = 1 THEN NULL ELSE JSON_ARRAY(t.id) END) AS m,
                   (SELECT JSON_ARRAYAGG(CASE WHEN u.qty > 0 THEN JSON_OBJECT('q': u.qty) END) FROM dbo.u AS u WHERE u.t_id = t.id) AS g,
                   (SELECT JSON_OBJECT('v': w.v) FROM (SELECT CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END AS v) AS w) AS w
            FROM dbo.t AS t FOR JSON PATH;
            """, "@p int");
        var o = Fields(doc, Field(doc, "o").Type);
        IrType In(string name) => Assert.Single(o, f => f.Name == name).Type;
        Assert.Equal(["id"], Fields(doc, In("a")).Select(f => f.Name));
        Assert.IsType<IrArray>(In("b"));
        Assert.IsType<IrArray>(In("c"));
        foreach (var name in new[] { "d", "e", "f", "j", "k" })
            Assert.True(In(name) is IrUnknownType, name);
        Assert.Equal(["id"], Fields(doc, Assert.IsType<IrJsonText>(In("h")).Content!).Select(f => f.Name));
        Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(In("i")).Content);
        string[] Why(string expression) => [.. doc.Unknowns.Where(u => u.Detail.StartsWith(expression + ":", StringComparison.Ordinal)).Select(u => u.Detail)];
        Assert.All(Why("CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) END"), d => Assert.EndsWith("json_query around it makes it JSON wherever it nests.", d, StringComparison.Ordinal));
        var mixed = Procedure("SELECT JSON_OBJECT('n': CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) ELSE N'n/a' END) AS o FROM dbo.t AS t FOR JSON PATH;", "@p int");
        Assert.DoesNotContain("json_query around it", Assert.Single(mixed.Unknowns, u => u.Path == "results").Detail, StringComparison.Ordinal);
        Assert.Equal(["id"], Fields(doc, Assert.Single(Assert.IsType<IrTuple>(Field(doc, "r").Type).Items).Type).Select(f => f.Name));
        Assert.Contains("OPTION (RECOMPILE)", Assert.Single(doc.Unknowns, u => u.Path == "results[0][].m.m").Detail, StringComparison.Ordinal);
        Assert.Contains("in json_modify as the plan decides", Assert.Single(doc.Unknowns, u => u.Path == "results[0][].o.d").Detail, StringComparison.Ordinal);
        Assert.IsType<IrJsonText>(Assert.IsType<IrArray>(Field(doc, "g").Type).Items);
        Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc, Field(doc, "w").Type)).Type);
    }

    [Theory]
    // A short result, and a condition the plan may fold.
    [InlineData("IIF(@p = 1, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", false)]
    [InlineData("IIF(1 = 1, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", false)]
    [InlineData("IIF(t.x + 0 = 1, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", false)]
    [InlineData("CASE WHEN t.x = 1 THEN JSON_ARRAY() WHEN @p = 1 THEN JSON_QUERY('[]') ELSE JSON_ARRAY(t.id) END", "FROM dbo.t AS t", false)]
    [InlineData("IIF(@p = 1, JSON_QUERY('[]'), (SELECT u.qty FROM dbo.u AS u FOR JSON PATH))", "", false)]
    // One it never folds, IS NOT NULL only at a level known to be 160 or above, which these scripts don't give.
    [InlineData("IIF(t.x = 1, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", true)]
    [InlineData("IIF(t.x IS NULL, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", true)]
    [InlineData("IIF(t.x IS NOT NULL, JSON_QUERY('[]'), JSON_ARRAY(t.id))", "FROM dbo.t AS t", false)]
    // No short result.
    [InlineData("IIF(@p = 1, JSON_ARRAY(1), JSON_ARRAY(t.id))", "FROM dbo.t AS t", true)]
    [InlineData("IIF(t.x IS NOT NULL, NULL, JSON_ARRAY(t.id))", "FROM dbo.t AS t", true)]
    [InlineData("IIF(@p = 1, JSON_QUERY(JSON_ARRAY(1)), JSON_ARRAY(1))", "FROM (VALUES (1)) AS v(i)", true)]
    // Without a FROM, text as written unless a result is a subquery.
    [InlineData("IIF(@p = 1, JSON_ARRAY(1), JSON_ARRAY())", "", false)]
    [InlineData("IIF(@p = 1, JSON_ARRAY(1), (SELECT u.qty FROM dbo.u AS u FOR JSON PATH))", "", true)]
    [InlineData("IIF(@p = 1, (SELECT u.qty FROM dbo.u AS u FOR JSON PATH), JSON_ARRAY(1))", "", true)]
    [InlineData("JSON_QUERY(IIF(@p = 1, JSON_QUERY('[]'), JSON_ARRAY(1)))", "", true)]
    public void A_case_over_max_json_in_a_constructor_is_that_json_only_where_the_plan_cant_make_it_text(string written, string from, bool json)
    {
        // A_case_whose_last_result_is_max_json_is_json_in_a_constructor_unless_the_plan_folds_it_to_a_short_one,
        // A_case_over_max_json_is_text_in_a_constructor_of_a_query_without_from_unless_it_is_folded_or_a_result_is_a_subquery.
        var doc = Procedure($"SELECT JSON_OBJECT('j': {written}) AS o, JSON_ARRAY({written}) AS a {from};", "@p int");
        var o = Assert.Single(Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "o").Type).Content!)).Type;
        // One item, or none where it may be NULL, which json_array leaves out.
        var a = Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content switch
        {
            IrTuple tuple => Assert.Single(tuple.Items).Type,
            var array => Assert.IsType<IrArray>(array).Items,
        };
        Assert.Equal((json, json), (o is not IrUnknownType, a is not IrUnknownType));
        if (!json)
            Assert.All(doc.Unknowns, u => Assert.EndsWith("(observed); json_query around it makes it JSON wherever it nests.", u.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public void A_case_directly_a_column_the_statement_returns_as_rows_is_json_text_whatever_folds()
    {
        // A_case_directly_a_column_the_statement_returns_as_rows_is_the_same_text_whether_or_not_the_server_folds_it: a rowset's
        // own column is the text of the result taken, folded or not, so any CASE or IIF there is JSON text of its results. A
        // derived table's column is read again by its reader, which may nest it as JSON, so it is not typed.
        var doc = Procedure($$"""
            SELECT t.id, CASE WHEN @p = 1 THEN JSON_OBJECT('id': t.id) ELSE JSON_ARRAY(t.id) END AS a,
                   CASE WHEN t.x IS NOT NULL THEN JSON_OBJECT('id': t.x) END AS b,
                   IIF(1 = 1, {{Lines}}, NULL) AS c,
                   d.v AS d
            FROM dbo.t AS t CROSS JOIN (SELECT CASE WHEN @p = 1 THEN JSON_OBJECT('k': 1) END AS v) AS d;
            """, "@p int");
        Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content);
        Assert.Equal(["id"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "b").Type).Content!).Select(f => f.Name));
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "c").Type).Content);
        Assert.True(IsUnknown(doc, "d"));
    }

    [Fact]
    public void Json_shorter_than_max_through_a_case_on_a_column_is_not_typed()
    {
        // Json_of_a_type_shorter_than_max_stays_json_through_case_and_coalesce: json_query of a literal (nvarchar(4000)) or of a
        // cast to nvarchar(200) nests as JSON through the CASE, so the CASE is typed only beside a result of nvarchar(max) JSON.
        var doc = Procedure("""
            SELECT t.id, CASE WHEN t.x IS NOT NULL THEN JSON_QUERY(N'{"a":1}') END AS a,
                   IIF(t.x IS NOT NULL, JSON_QUERY(CAST(JSON_OBJECT('id': t.x) AS nvarchar(200))), NULL) AS b,
                   COALESCE(JSON_QUERY(CAST((SELECT JSON_ARRAYAGG(u.qty) FROM dbo.u AS u WHERE u.t_id = t.id) AS nvarchar(200))), N'[]') AS c
            FROM dbo.t AS t FOR JSON PATH;
            """);
        foreach (var name in new[] { "a", "b", "c" })
            Assert.True(IsUnknown(doc, name), name);
    }

    [Fact]
    public void Coalesce_whose_first_argument_is_json_built_from_rows_is_text_whatever_follows()
    {
        // Coalesce_over_json_built_from_rows_is_text_wherever_it_nests_at_every_level: an aggregate's subquery, converted or not,
        // json_query of a table's column and json_object are never folded, so COALESCE is text even beside a live fallback.
        var doc = Procedure("""
            SELECT t.id,
                   COALESCE((SELECT CONVERT(nvarchar(max), JSON_ARRAYAGG(u.qty ORDER BY u.id)) FROM dbo.u AS u WHERE u.t_id = t.id), N'[]') AS a,
                   COALESCE((SELECT JSON_ARRAYAGG(u.qty) FROM dbo.u AS u WHERE u.t_id = t.id), JSON_QUERY(N'[]')) AS b,
                   COALESCE(JSON_QUERY(t.short), N'[]') AS c, COALESCE(JSON_OBJECT('a': t.id), '{}') AS d
            FROM dbo.t AS t FOR JSON PATH;
            """);
        Assert.Equal("int", Assert.IsType<IrScalar>(Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "a").Type).Content).Items).Sql);
        Assert.Equal([IrNullRule.ReadTwice], Rules(doc, "a"));
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "b").Type).Content);
        Assert.IsType<IrJsonText>(Field(doc, "d").Type);

        // json_query of a stored column nests as text, but what the column holds is not known here.
        Assert.True(IsUnknown(doc, "c"));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("reads JSON that is not built here", StringComparison.Ordinal));
    }

    [Fact]
    public void Coalesce_over_json_the_server_may_fold_to_its_first_argument_is_not_typed()
    {
        // Coalesce_over_json_built_from_rows_is_text_wherever_it_nests_at_every_level: json_query of a constant is folded, even
        // through a derived table or a subquery over a table; json_query of a variable may be, under OPTION (RECOMPILE).
        var doc = Procedure("""
            DECLARE @v nvarchar(max) = N'[1]';
            SELECT t.id, COALESCE(w.j, N'[]') AS a, COALESCE((SELECT TOP (1) JSON_QUERY(N'[1]') FROM dbo.u AS u), N'[]') AS b,
                   COALESCE(JSON_QUERY(@v), N'[]') AS c
            FROM dbo.t AS t CROSS JOIN (SELECT JSON_QUERY(N'[1]') AS j) AS w FOR JSON PATH;
            """);
        foreach (var name in new[] { "a", "b", "c" })
            Assert.True(IsUnknown(doc, name), name);
    }

    [Fact]
    public void Nullif_over_json_text_is_that_text_or_null()
    {
        // Nullif_over_json_text_is_text_or_null_in_every_context.
        var doc = Procedure("""
            SELECT t.id, NULLIF((SELECT TOP (1) u.qty AS n FROM dbo.u AS u WHERE u.t_id = t.id ORDER BY u.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), N'') AS due
            FROM dbo.t AS t FOR JSON PATH;
            """);
        Assert.Equal(["n"], Fields(doc, Assert.IsType<IrJsonText>(Field(doc, "due").Type).Content!).Select(f => f.Name));
        Assert.Contains(IrNullRule.NullWhenEqual, Rules(doc, "due"));
    }

    [Fact]
    public void A_union_over_json_built_from_rows_is_json_text_of_what_its_queries_hold()
    {
        // A_union_over_json_built_from_rows_is_text_in_every_row: text in every row, its content joined across the queries.
        var doc = Procedure("SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH) AS j UNION ALL SELECT (SELECT u.id FROM dbo.u AS u WHERE u.qty > 1 FOR JSON PATH);");
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "j").Type).Content);
        doc = Procedure("SELECT JSON_QUERY((SELECT u.id FROM dbo.u AS u FOR JSON PATH)) AS j UNION SELECT JSON_QUERY(N'[]');");
        Assert.IsType<IrArray>(Assert.IsType<IrJsonText>(Field(doc, "j").Type).Content);

        // Text holding JSON stays text whose content is the same.
        doc = Procedure("SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j UNION ALL SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);");
        Assert.IsType<IrJsonText>(Field(doc, "j").Type);
    }

    [Fact]
    public void A_set_operation_over_json_that_may_come_out_as_json_is_not_modelled()
    {
        // A_union_over_json_built_from_rows_is_text_in_every_row: json_query of constants comes out as JSON, the text beside it
        // written in as it is; EXCEPT and INTERSECT keep the first query's form.
        foreach (var sql in (string[])[
            "SELECT JSON_QUERY(N'[1]') AS j UNION ALL SELECT JSON_QUERY(N'[2]');",
            "SELECT JSON_QUERY(N'[1]') AS j UNION ALL SELECT N'plain';",
            "SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH) AS j EXCEPT SELECT JSON_QUERY(N'[]');",
            "SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH) AS j INTERSECT SELECT (SELECT u.qty FROM dbo.u AS u FOR JSON PATH);",
            "SELECT (SELECT u.id FROM dbo.u AS u FOR JSON PATH) AS j UNION ALL SELECT N'plain';",
        ])
        {
            Assert.IsType<IrUnknownType>(Field(Procedure(sql), "j").Type);
        }
    }
}
