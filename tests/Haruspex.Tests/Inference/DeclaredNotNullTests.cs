using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Where a column declared <c>NOT NULL</c> by <c>EXEC … WITH RESULT SETS</c> may still hold NULL: the server checks one only where it converts
/// the value or takes the query's own column for nullable. Observed in the differential tests' <c>DeclaredNotNullObservationTests</c>;
/// decision 0268.
/// </summary>
public class DeclaredNotNullTests
{
    private static readonly (string, string)[] Schema =
    [
        ("tables.sql", """
            CREATE TABLE inv.meter (id int NOT NULL PRIMARY KEY, label varchar(10) NOT NULL, note varchar(10) NULL, fine decimal(20,10) NOT NULL, coarse decimal(38,5) NOT NULL);
            GO
            CREATE FUNCTION inv.next_label(@meter int) RETURNS varchar(10) AS EXTERNAL NAME MeterTools.[Meters].NextLabel;
            GO
            CREATE FUNCTION inv.listed(@v varchar(10)) RETURNS TABLE AS RETURN SELECT ISNULL(x.v, 'none') AS v FROM (VALUES (@v), ('last')) AS x(v) WHERE x.v IS NOT NULL;
            GO
            CREATE VIEW inv.both AS SELECT m.fine AS v FROM inv.meter AS m UNION ALL SELECT m.coarse FROM inv.meter AS m;
            GO
            CREATE TABLE inv.one_label (v varchar(10) NOT NULL);
            GO
            CREATE TYPE inv.labels AS TABLE (v varchar(10) NOT NULL);
            """),
    ];

    private const string Labels = "(SELECT m.id, inv.next_label(m.id) AS n FROM inv.meter AS m) AS x";
    private const string Again = $"SELECT ISNULL(x.n, 'none') AS v FROM {Labels} WHERE x.n IS NOT NULL";
    private const string Text = "(v varchar(10) NOT NULL)";
    private const string Rounded = "SELECT m.fine AS v FROM inv.meter AS m UNION ALL SELECT m.coarse FROM inv.meter AS m";
    private const string Coarse = "(v decimal(38,5) NOT NULL)";

    private static IrDocument Infer(params (string Name, string Sql)[] procedures) =>
        InferProcedure.Infer("inv.p", [.. Schema, .. procedures.Select(p => ($"{p.Name}.sql", p.Sql))]);

    private static IrDocument Declared(string body, string set) =>
        Infer(("q", $"CREATE PROCEDURE inv.q AS {body};"), ("p", $"CREATE PROCEDURE inv.p AS EXEC inv.q WITH RESULT SETS ({set});"));

    private static IrNullRule[] Why(IrDocument doc, string field = "v") => [.. Field(doc, field).NullableBecause.Select(r => r.Rule)];

    [Theory]
    [InlineData(Again)]
    [InlineData($"SELECT GREATEST(ISNULL(x.n, 'a'), ISNULL(x.n, 'b')) AS v FROM {Labels} WHERE x.n IS NOT NULL")]
    [InlineData($"SELECT m.label AS v FROM inv.meter AS m UNION ALL SELECT ISNULL(x.n, 'none') FROM {Labels} WHERE x.n IS NOT NULL")]
    [InlineData("SELECT f.v FROM inv.meter AS m CROSS APPLY inv.listed(CONVERT(varchar(10), NULLIF(CHECKSUM(NEWID()) % 2, 0))) AS f")]
    [InlineData($"IF DATEPART(hour, GETDATE()) < 12 {Again} ELSE SELECT m.label AS v FROM inv.meter AS m")]
    public void A_declared_not_null_is_nullable_over_a_value_computed_again(string body) =>
        Assert.Equal([IrNullRule.ComputedAgain], Why(Declared(body, Text)).Distinct());

    [Theory]
    [InlineData("SELECT m.id, m.label FROM inv.meter AS m")]
    [InlineData($"SELECT x.id, ISNULL(x.n, 'none') FROM {Labels} WHERE x.n IS NOT NULL")]
    [InlineData($"SELECT x.id, ISNULL(x.n, 'none') FROM {Labels} WHERE x.n IS NOT NULL UNION ALL SELECT m.id, m.label FROM inv.meter AS m")]
    public void A_declared_not_null_is_nullable_over_an_intersect_whatever_its_right_side(string right) =>
        Assert.Equal([IrNullRule.ComputedAgain], Why(Declared($"SELECT x.id, x.n AS v FROM {Labels} INTERSECT {right}", "(id int NOT NULL, v varchar(10) NOT NULL)")));

    [Theory]
    [InlineData(Rounded)]
    [InlineData("SELECT m.coarse AS v FROM inv.meter AS m UNION SELECT m.fine FROM inv.meter AS m")]
    [InlineData("SELECT x.v FROM inv.meter AS m CROSS APPLY (VALUES (m.fine), (m.coarse)) AS x(v)")]
    [InlineData("SELECT b.v FROM inv.both AS b")]
    [InlineData("WITH b AS (SELECT y.v FROM (SELECT m.fine AS v FROM inv.meter AS m UNION ALL SELECT m.coarse FROM inv.meter AS m) AS y) SELECT GREATEST(b.v, b.v) AS v FROM b")]
    [InlineData("SELECT ISNULL(CAST(NULL AS decimal(38,5)), b.v) AS v FROM inv.both AS b")]
    [InlineData("SELECT CASE WHEN CHECKSUM(NEWID()) % 2 = 0 THEN b.v ELSE b.v END AS v FROM inv.both AS b")]
    [InlineData("SELECT GREATEST(b.v, b.v) AS v FROM inv.both AS b")]
    public void A_declared_not_null_is_nullable_over_a_set_operation_that_rounds(string body) =>
        Assert.Equal([IrNullRule.PrecisionLoss], Why(Declared(body, Coarse)).Distinct());

    [Fact]
    public void A_declared_not_null_over_a_set_operation_that_rounds_holds_where_the_callers_options_make_it_an_error()
    {
        var doc = InferProcedure.Infer(
            "inv.p",
            new SessionOptions(AnsiWarnings: true),
            [.. Schema, ("q.sql", $"CREATE PROCEDURE inv.q AS {Rounded};"), ("p.sql", $"CREATE PROCEDURE inv.p AS EXEC inv.q WITH RESULT SETS ({Coarse});")]);

        Assert.Empty(Why(doc));
    }

    [Theory]
    [InlineData("SELECT m.label AS v FROM inv.meter AS m", Text)]
    [InlineData("SELECT m.note AS v FROM inv.meter AS m", Text)]
    [InlineData("SELECT COALESCE((SELECT TOP (1) k.note FROM inv.meter AS k), 'none') AS v FROM inv.meter AS m", Text)]
    [InlineData("SELECT n.label AS v FROM inv.meter AS m LEFT JOIN inv.meter AS n ON n.id = m.id + 1", Text)]
    [InlineData("SELECT CAST(m.fine AS decimal(38,5)) AS v FROM inv.meter AS m", Coarse)]
    [InlineData("SELECT CASE WHEN m.id > 1 THEN m.fine ELSE m.coarse END AS v FROM inv.meter AS m", Coarse)]
    [InlineData("SELECT m.fine AS v INTO #kept FROM inv.meter AS m UNION ALL SELECT m.coarse FROM inv.meter AS m; SELECT k.v FROM #kept AS k", Coarse)]
    public void A_declared_not_null_holds_where_the_server_checks_it(string body, string set) =>
        Assert.Empty(Why(Declared(body, set)));

    [Theory]
    [InlineData("AS OBJECT inv.one_label")]
    [InlineData("AS TYPE inv.labels")]
    public void A_tables_or_a_table_types_not_null_is_no_more_checked(string set) =>
        Assert.Equal([IrNullRule.ComputedAgain], Why(Declared(Again, set)));

    [Fact]
    public void A_null_let_through_one_declaration_is_let_through_the_next()
    {
        var doc = Infer(
            ("r", $"CREATE PROCEDURE inv.r AS {Again};"),
            ("q", $"CREATE PROCEDURE inv.q AS EXEC inv.r WITH RESULT SETS ({Text});"),
            ("p", $"CREATE PROCEDURE inv.p AS EXEC inv.q WITH RESULT SETS ({Text});"));

        Assert.Equal([IrNullRule.ComputedAgain], Why(doc));
    }

    [Fact]
    public void A_set_sent_before_an_error_a_catch_takes_may_hold_the_null_too()
    {
        var doc = Infer(
            ("q", $"CREATE PROCEDURE inv.q AS {Again}; THROW 50001, 'stopped', 1;"),
            ("p", $"CREATE PROCEDURE inv.p AS BEGIN TRY EXEC inv.q WITH RESULT SETS ({Text}); END TRY BEGIN CATCH PRINT 'caught'; END CATCH;"));

        Assert.Equal([IrNullRule.ComputedAgain], Why(doc));
    }

    [Theory]
    [InlineData("EXEC (N'SELECT 1 AS v')", "EXEC (N'…')")]
    [InlineData("DECLARE @sql nvarchar(99) = N'SELECT 1 AS v'; EXEC sp_executesql @sql", "sp_executesql")]
    [InlineData("EXEC inv.nowhere", "inv.nowhere")]
    [InlineData("EXEC inv.q", "inv.q")]
    public void A_declared_not_null_is_nullable_where_what_the_call_runs_is_not_read(string call, string named)
    {
        // inv.q reads a table the project lacks, so its column's type isn't known.
        var doc = Infer(("q", "CREATE PROCEDURE inv.q AS SELECT g.v FROM inv.gone AS g;"), ("p", $"CREATE PROCEDURE inv.p AS {call} WITH RESULT SETS ((v int NOT NULL));"));

        var why = Assert.Single(Field(doc, "v").NullableBecause);
        Assert.Equal(IrNullRule.ComputedAgain, why.Rule);
        Assert.Contains(named, why.Detail, StringComparison.Ordinal);
        Assert.Contains("isn't known", why.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Again, true)]
    [InlineData("SELECT m.note AS v FROM inv.meter AS m", false)]
    public void The_warning_says_whether_the_null_fails_the_call_or_may_reach_the_caller(string body, bool reaches)
    {
        var run = InferProcedure.Inferred("inv.p", [.. Schema, ("q.sql", $"CREATE PROCEDURE inv.q AS {body};"), ("p.sql", $"CREATE PROCEDURE inv.p AS EXEC inv.q WITH RESULT SETS ({Text});")]);

        var warning = Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2104");
        Assert.Contains("fails the call (11553)", warning.Message, StringComparison.Ordinal);
        Assert.Equal(reaches, warning.Message.Contains("reaches the caller", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SELECT m.id AS a FROM inv.meter AS m FOR JSON PATH")]
    [InlineData("SELECT m.note AS a FROM inv.meter AS m WHERE m.id < 0 FOR JSON AUTO, INCLUDE_NULL_VALUES")]
    public void A_declared_not_null_holds_over_json_whose_pieces_are_never_null(string body) =>
        Assert.Empty(Why(Declared(body, "(v nvarchar(max) NOT NULL)")));

    [Fact]
    public void The_warning_says_the_null_may_reach_the_caller_where_the_columns_type_is_not_known()
    {
        var run = InferProcedure.Inferred("inv.p", [.. Schema, ("q.sql", "CREATE PROCEDURE inv.q AS SELECT g.v FROM inv.gone AS g;"), ("p.sql", $"CREATE PROCEDURE inv.p AS EXEC inv.q WITH RESULT SETS ({Text});")]);

        Assert.All(run.Diagnostics.Where(d => d.Code.ToString() == "HAR2104"), d => Assert.Contains("reaches the caller", d.Message, StringComparison.Ordinal));
    }
}
