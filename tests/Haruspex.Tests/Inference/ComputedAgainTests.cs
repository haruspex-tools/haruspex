using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A value the server may compute again: a CLR scalar function's call, which the server copies into a filter and the select list
/// and runs for each when its method is marked deterministic, whether it is or not, and a T-SQL scalar function's that reaches one.
/// A filter or a <c>CASE</c> proves nothing of a column computed by one, and <c>COALESCE</c> reads it twice; rows stored keep
/// what they hold. Observed in the differential tests' <c>ComputedAgainObservationTests</c>; decision 0150.
/// </summary>
public class ComputedAgainTests
{
    private const string Meter = "CREATE TABLE inv.meter (id int NOT NULL PRIMARY KEY, site_id int NOT NULL);";
    private const string NextReading = "CREATE FUNCTION inv.next_reading(@meter int) RETURNS int AS EXTERNAL NAME MeterTools.[Meters].Next;";
    private const string Readings = "CREATE VIEW inv.readings AS SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m;";

    private static IrDocument Procedure(string body, params string[] schema) =>
        InferProcedure.Infer("dbo.p", [("m.sql", Meter), ("n.sql", NextReading), .. schema.Select((sql, i) => ($"s{i}.sql", sql)), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}")]);

    /// <summary>The column is nullable because the server may compute it again, and the reason names the call.</summary>
    private static void ComputedAgain(IrDocument doc, string name, string call = "inv.next_reading(m.id)", int result = 0)
    {
        AllTyped(doc);
        var again = Assert.Single(Field(doc, name, result).NullableBecause, r => r.Rule == IrNullRule.ComputedAgain);
        Assert.Contains(call, again.Detail, StringComparison.Ordinal);
    }

    private static void NeverNull(IrDocument doc, string name, int result = 0)
    {
        AllTyped(doc);
        Assert.Empty(Field(doc, name, result).NullableBecause);
    }

    // ---- what a filter no longer proves ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("WITH x AS (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) SELECT x.r FROM x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT y.r FROM (SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x) AS y WHERE y.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(m.id) + 1 AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT a.r FROM inv.meter AS m CROSS APPLY (SELECT inv.next_reading(m.id) AS r) AS a WHERE a.r IS NOT NULL;")]
    [InlineData("SELECT a.r FROM inv.meter AS m OUTER APPLY (SELECT inv.next_reading(m.id) AS r) AS a WHERE a.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM inv.meter AS j JOIN (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x ON x.id = j.id WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM inv.meter AS j JOIN (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x ON x.id = j.id AND x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT TOP (10) inv.next_reading(m.id) AS r FROM inv.meter AS m ORDER BY m.id) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL GROUP BY x.r;")]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x GROUP BY x.r HAVING x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m GROUP BY m.id) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r = 1;")]
    [InlineData("SELECT x.r FROM (SELECT DISTINCT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r > 0;")]
    [InlineData("SELECT x.r FROM (SELECT (SELECT inv.next_reading(m.id)) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;")]
    public void A_filter_proves_nothing_of_a_column_a_clr_scalar_function_computes(string query) =>
        ComputedAgain(Procedure(query), "r");

    [Fact]
    public void A_filter_proves_nothing_of_a_views_column_a_clr_scalar_function_computes() =>
        ComputedAgain(Procedure("SELECT v.r FROM inv.readings AS v WHERE v.r IS NOT NULL;", Readings), "r");

    [Fact]
    public void A_filter_proves_nothing_of_an_inline_functions_column_a_clr_scalar_function_computes() =>
        ComputedAgain(
            Procedure(
                "SELECT t.r FROM inv.meter AS m CROSS APPLY inv.reading_of(m.id) AS t WHERE t.r IS NOT NULL;",
                "CREATE FUNCTION inv.reading_of(@meter int) RETURNS TABLE AS RETURN SELECT inv.next_reading(@meter) AS r;"),
            "r",
            "inv.next_reading(@meter)");

    [Fact]
    public void A_filter_proves_nothing_of_an_inline_functions_parameter_given_a_clr_scalar_functions_value()
    {
        // The server puts the argument in place of the parameter, so it copies the call as it copies one written there.
        var doc = Procedure(
            "SELECT t.r FROM inv.meter AS m CROSS APPLY inv.echo(inv.next_reading(m.id)) AS t WHERE t.r IS NOT NULL;",
            "CREATE FUNCTION inv.echo(@r int) RETURNS TABLE AS RETURN SELECT @r AS r;");

        ComputedAgain(doc, "r");
    }

    [Fact]
    public void A_filter_proves_nothing_of_a_union_alls_column_one_branch_computes_by_a_clr_scalar_function() =>
        ComputedAgain(
            Procedure("SELECT x.r FROM (SELECT m.site_id AS r FROM inv.meter AS m UNION ALL SELECT inv.next_reading(m.id) FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;"),
            "r");

    [Fact]
    public void A_filter_proves_nothing_of_a_condition_a_clr_scalar_function_decides()
    {
        // The whole CASE is copied, so the call in its condition is run again with it.
        var doc = Procedure("SELECT x.r FROM (SELECT CASE WHEN inv.next_reading(m.id) > 0 THEN 1 END AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;");

        ComputedAgain(doc, "r");
    }

    [Fact]
    public void A_filter_proves_nothing_of_a_subquery_over_a_ctes_column_a_clr_scalar_function_computes()
    {
        var doc = Procedure("""
            WITH c AS (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m)
            SELECT x.r FROM (SELECT (SELECT TOP (1) c.r FROM c WHERE c.id = m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;
            """);

        ComputedAgain(doc, "r");
    }

    [Theory]
    [InlineData("")]
    [InlineData("WITH INLINE = OFF")]
    [InlineData("WITH SCHEMABINDING")]
    public void A_filter_proves_nothing_of_a_t_sql_scalar_function_that_calls_a_clr_scalar_function(string options)
    {
        // Observed inlined and schema-bound; held with INLINE = OFF unbound, which haruspex can't tell apart, so that is marked too.
        var doc = Procedure(
            "SELECT x.r FROM (SELECT inv.last_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;",
            $"CREATE FUNCTION inv.last_reading(@meter int) RETURNS int {options} AS BEGIN RETURN inv.next_reading(@meter); END;");

        ComputedAgain(doc, "r", "inv.last_reading(m.id)");
        Assert.Contains("inv.next_reading", Assert.Single(Field(doc, "r").NullableBecause, b => b.Rule == IrNullRule.ComputedAgain).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_filter_proves_nothing_of_a_t_sql_scalar_function_that_reaches_a_clr_scalar_function_through_a_view() =>
        ComputedAgain(
            Procedure(
                "SELECT x.r FROM (SELECT inv.reading_at(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;",
                Readings,
                "CREATE FUNCTION inv.reading_at(@meter int) RETURNS int AS BEGIN RETURN (SELECT v.r FROM inv.readings AS v WHERE v.id = @meter); END;"),
            "r",
            "inv.reading_at(m.id)");

    // ---- CASE and COALESCE ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT CASE WHEN x.r IS NOT NULL THEN x.r ELSE -1 END AS r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x;")]
    [InlineData("SELECT IIF(x.r IS NULL, -1, x.r) AS r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x;")]
    [InlineData("SELECT COALESCE(x.r, -1) AS r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x;")]
    [InlineData("SELECT COALESCE(v.r, -1) AS r FROM inv.readings AS v;")]
    public void A_branch_or_coalesce_proves_nothing_of_a_column_a_clr_scalar_function_computes(string query) =>
        ComputedAgain(Procedure(query, Readings), "r");

    [Fact]
    public void Isnull_reads_a_column_a_clr_scalar_function_computes_once() =>
        NeverNull(Procedure("SELECT ISNULL(x.r, -1) AS r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x;"), "r");

    [Fact]
    public void Coalesce_of_a_clr_scalar_call_written_in_place_is_read_twice_as_before() =>
        Assert.Equal([IrNullRule.ReadTwice], Rules(Procedure("SELECT COALESCE(inv.next_reading(m.id), -1) AS r FROM inv.meter AS m;"), "r"));

    // ---- a table's computed column ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("PERSISTED")]
    public void A_filter_proves_nothing_of_a_computed_column_over_a_clr_scalar_function_persisted_or_not(string persisted)
    {
        // Observed: the server computes a persisted column again from its definition too.
        string[] schema = [$"CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, r AS inv.next_reading(id) {persisted});"];

        ComputedAgain(Procedure("SELECT d.r FROM inv.dial AS d WHERE d.r IS NOT NULL;", schema), "r", "inv.next_reading(id)");
        ComputedAgain(Procedure("SELECT COALESCE(d.r, -1) AS r FROM inv.dial AS d;", schema), "r", "inv.next_reading(id)");
        ComputedAgain(Procedure("SELECT CASE WHEN d.r IS NULL THEN -1 ELSE d.r END AS r FROM inv.dial AS d;", schema), "r", "inv.next_reading(id)");
        ComputedAgain(Procedure("SELECT x.r FROM (SELECT d.r FROM inv.dial AS d) AS x WHERE x.r IS NOT NULL;", schema), "r", "inv.next_reading(id)");
    }

    [Fact]
    public void A_computed_columns_reason_is_where_the_table_declares_it()
    {
        // The column's expression is in the table's file, not the procedure's, read directly or through a derived table.
        string[] schema = ["CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, r AS inv.next_reading(id));"];

        foreach (var query in (string[])["SELECT d.r FROM inv.dial AS d WHERE d.r IS NOT NULL;", "SELECT x.r FROM (SELECT d.r FROM inv.dial AS d) AS x WHERE x.r IS NOT NULL;"])
        {
            var because = Field(Procedure(query, schema), "r").NullableBecause;
            var again = Assert.Single(because, r => r.Rule == IrNullRule.ComputedAgain);
            Assert.StartsWith("s0.sql:", again.At, StringComparison.Ordinal);
            Assert.Equal(Assert.Single(because, r => r.Rule == IrNullRule.FunctionResult).At, again.At);
        }
    }

    [Fact]
    public void An_encrypted_scalar_function_may_reach_a_clr_scalar_function()
    {
        // Its body isn't in the source, so it may call one, of another database where this one has none.
        static IrDocument Hidden(bool clr)
        {
            using var dir = new TempDirectory();
            dir.File("m.sql", Meter);
            if (clr)
                dir.File("n.sql", NextReading);
            dir.File("h.sql", "CREATE FUNCTION inv.hidden(@meter int) RETURNS int AS BEGIN RETURN @meter; END;");
            dir.File("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT x.r FROM (SELECT inv.hidden(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;");
            var model = SqlScriptFolder.Read(dir.Path).Model;
            var hidden = new DatabaseModel(
                model.Tables,
                model.UserTypes,
                model.Procedures,
                model.Functions.Select(f => f is ScalarFunction { Name.Name: "hidden" } scalar ? scalar with { Body = new EncryptedBody() } : f),
                model.Views,
                model.Synonyms,
                model.Triggers,
                model.CascadingKeys,
                model.TableRedefinitions);
            return IrInference.Infer(hidden, [.. hidden.Procedures.Select(p => p.Name)]).Value;
        }

        foreach (var clr in new[] { true, false })
        {
            ComputedAgain(Hidden(clr), "r", "inv.hidden(m.id)");
            Assert.Contains("reaches the body of inv.hidden, which the source doesn't hold", Assert.Single(Field(Hidden(clr), "r").NullableBecause, r => r.Rule == IrNullRule.ComputedAgain).Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_persisted_not_null_computed_column_over_a_clr_scalar_function_is_never_null()
    {
        // Observed: what was stored is read, and a NULL is refused when the row is written.
        var doc = Procedure("SELECT d.r FROM inv.dial AS d;", "CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, r AS inv.next_reading(id) PERSISTED NOT NULL);");

        NeverNull(doc, "r");
    }

    // ---- what still holds -------------------------------------------------------------------------------------------

    [Fact]
    public void A_filter_proves_a_column_stored_in_a_temporary_table()
    {
        var doc = Procedure("""
            SELECT inv.next_reading(m.id) AS r INTO #readings FROM inv.meter AS m;
            SELECT r.r FROM #readings AS r WHERE r.r IS NOT NULL;
            """);

        NeverNull(doc, "r");
    }

    [Fact]
    public void A_filter_proves_a_column_stored_in_a_table_variable_or_by_insert_exec()
    {
        var doc = Procedure(
            """
            DECLARE @readings TABLE (r int NULL);
            INSERT @readings (r) SELECT inv.next_reading(m.id) FROM inv.meter AS m;
            SELECT v.r FROM @readings AS v WHERE v.r IS NOT NULL;
            CREATE TABLE #got (r int NULL);
            INSERT #got EXEC dbo.q;
            SELECT g.r FROM #got AS g WHERE g.r IS NOT NULL;
            """,
            "CREATE PROCEDURE dbo.q AS SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m;");

        NeverNull(doc, "r", result: 0);
        NeverNull(doc, "r", result: 1);
    }

    [Fact]
    public void A_filter_proves_a_column_of_a_multi_statement_function_over_a_clr_scalar_function()
    {
        var doc = Procedure(
            "SELECT t.r FROM inv.meter AS m CROSS APPLY inv.kept(m.id) AS t WHERE t.r IS NOT NULL;",
            "CREATE FUNCTION inv.kept(@meter int) RETURNS @t TABLE (r int NULL) AS BEGIN INSERT @t SELECT inv.next_reading(@meter); RETURN; END;");

        NeverNull(doc, "r");
    }

    [Theory]
    [InlineData("CASE WHEN m.id > 0 THEN NEWID() END")]
    [InlineData("CASE WHEN SYSDATETIME() > '2000-01-01' THEN m.id END")]
    [InlineData("CASE WHEN m.site_id > 0 THEN m.id END")]
    [InlineData("inv.plain(m.id)")]
    public void A_filter_proves_a_column_no_clr_scalar_function_computes(string expression)
    {
        // Observed: NEWID, the runtime constants and a T-SQL function that reaches no CLR function are never computed again after the filter.
        var doc = Procedure(
            $"SELECT x.r FROM (SELECT {expression} AS r FROM inv.meter AS m) AS x WHERE x.r IS NOT NULL;",
            "CREATE FUNCTION inv.plain(@meter int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN NULLIF(@meter, 0); END;");

        NeverNull(doc, "r");
    }

    [Fact]
    public void A_filter_still_proves_the_row_of_a_column_a_clr_scalar_function_computes_is_there()
    {
        // A copy that isn't NULL proves the joined row is there, though not what the select list reads.
        var doc = Procedure("SELECT x.id, x.r FROM inv.meter AS j LEFT JOIN (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x ON x.id = j.id WHERE x.r IS NOT NULL;");

        NeverNull(doc, "id");
        ComputedAgain(doc, "r");
    }

    [Fact]
    public void A_clr_scalar_function_computed_in_the_select_list_alone_is_nullable_as_before() =>
        Assert.Equal([IrNullRule.FunctionResult], Rules(Procedure("SELECT x.r FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x;"), "r"));
}
