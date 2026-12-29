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

    /// <summary>Computed again it is another value, but not NULL, so nothing depends on the <c>ISNULL</c>.</summary>
    [Theory]
    [InlineData("SELECT ISNULL(COUNT_BIG(inv.next_reading(m.id)), 0) AS r FROM inv.meter AS m GROUP BY m.id HAVING COUNT_BIG(inv.next_reading(m.id)) > 0;")]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM (SELECT CASE WHEN inv.next_reading(m.id) = 1 THEN 1 ELSE 0 END AS r FROM inv.meter AS m) AS x WHERE x.r = 1;")]
    public void Isnull_of_a_value_never_null_is_never_null_though_it_may_be_computed_again(string query) =>
        NeverNull(Procedure(query), "r");

    [Fact]
    public void Isnull_of_a_value_stored_first_is_never_null() =>
        NeverNull(Procedure("SELECT inv.next_reading(m.id) AS r INTO #seen FROM inv.meter AS m; SELECT ISNULL(s.r, -1) AS r FROM #seen AS s WHERE s.r IS NOT NULL;"), "r");

    /// <summary>
    /// Whatever tests the value, or nothing: it can come from an <c>APPLY</c>, another column of the same call or a join the plan makes a loop, so no list of the tests is whole. The
    /// last forms, with no test or the <c>ISNULL</c> inside it, gave no NULL on the server and are marked all the same (decision 0150).
    /// </summary>
    [Theory]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM {0} WHERE x.r IS NOT NULL")]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM {0} WHERE x.r + 1 > 0")]
    [InlineData("SELECT ISNULL(x.s, -1) AS r FROM {0} WHERE x.r IS NOT NULL")]
    [InlineData("SELECT ISNULL((x.r), -1) AS r FROM {0} WHERE x.r = 1")]
    [InlineData("SELECT ISNULL(ISNULL(x.r, NULL), -1) AS r FROM {0} WHERE x.r = 1")]
    [InlineData("SELECT ISNULL(CAST(x.r AS int), -1) AS r FROM {0} WHERE x.r = 1")]
    [InlineData("SELECT COALESCE(ISNULL(x.r, -1), 0) AS r FROM {0} WHERE x.r = 1")]
    [InlineData("SELECT MAX(ISNULL(x.r, -1)) AS r FROM {0} WHERE x.r = 1 GROUP BY x.id")]
    [InlineData("SELECT MAX(ISNULL(x.r, -1)) OVER (PARTITION BY x.id) AS r FROM {0} WHERE x.r = 1")]
    [InlineData("SELECT ISNULL(y.r, -1) AS r FROM (SELECT x.r FROM {0} WHERE x.r = 1) AS y")]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM {0} CROSS APPLY (SELECT TOP (1) j.id FROM inv.meter AS j WHERE j.id = x.r) AS a")]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM {0} JOIN inv.meter AS j ON j.id = x.r OPTION (LOOP JOIN)")]
    [InlineData("SELECT ISNULL(x.r, -1) AS r FROM {0}")]
    [InlineData("SELECT ISNULL(inv.next_reading(m.id), -1) AS r FROM inv.meter AS m")]
    [InlineData("SELECT y.i AS r FROM (SELECT x.r, ISNULL(x.r, -1) AS i FROM {0}) AS y WHERE y.r IS NOT NULL")]
    public void Isnull_of_a_clr_scalar_functions_value_can_be_null(string query) =>
        ComputedAgain(Procedure(query.Replace("{0}", "(SELECT m.id, inv.next_reading(m.id) AS r, inv.next_reading(m.id) AS s FROM inv.meter AS m) AS x", StringComparison.Ordinal) + ";"), "r");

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

    // ---- what a test of an aggregate no longer proves ------------------------------------------------------------------

    /// <summary>
    /// Where a group is one row, the server may compute the aggregate's argument again after the test (observed:
    /// <c>A_test_of_an_aggregate_proves_nothing_of_one_over_a_marked_clr_function</c>). Which groups those are is the server's to work out, so any grouping counts, and none.
    /// </summary>
    [Theory]
    [InlineData("MAX(inv.next_reading(m.id))")]
    [InlineData("MIN(DISTINCT inv.next_reading(m.id))")]
    [InlineData("SUM(inv.next_reading(m.id))")]
    [InlineData("AVG(inv.next_reading(m.id))")]
    [InlineData("STDEV(inv.next_reading(m.id))")]
    [InlineData("PRODUCT(inv.next_reading(m.id))")]
    [InlineData("STRING_AGG(CAST(inv.next_reading(m.id) AS varchar(9)), ',')")]
    [InlineData("SUM(CASE WHEN inv.next_reading(m.id) = 1 THEN 1 END)")]
    [InlineData("APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY inv.next_reading(m.id))")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY inv.next_reading(m.id))")]
    public void Having_proves_nothing_of_an_aggregate_over_a_clr_scalar_functions_value(string aggregate)
    {
        foreach (var group in new[] { "GROUP BY m.id", "GROUP BY m.site_id", "GROUP BY ROLLUP (m.id)", "GROUP BY ()", "" })
            ComputedAgain(Procedure($"SELECT {aggregate} AS r FROM inv.meter AS m {group} HAVING {aggregate} IS NOT NULL;"), "r");
    }

    [Theory]
    [InlineData("MAX(inv.next_reading(m.id))")]
    [InlineData("MIN(DISTINCT inv.next_reading(m.id))")]
    [InlineData("SUM(inv.next_reading(m.id))")]
    [InlineData("AVG(inv.next_reading(m.id))")]
    [InlineData("STDEV(inv.next_reading(m.id))")]
    [InlineData("PRODUCT(inv.next_reading(m.id))")]
    [InlineData("STRING_AGG(CAST(inv.next_reading(m.id) AS varchar(9)), ',')")]
    [InlineData("SUM(CASE WHEN inv.next_reading(m.id) = 1 THEN 1 END)")]
    [InlineData("APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY inv.next_reading(m.id))")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY inv.next_reading(m.id))")]
    public void A_case_proves_nothing_of_an_aggregate_over_a_clr_scalar_functions_value(string aggregate)
    {
        var other = aggregate.StartsWith("STRING", StringComparison.Ordinal) ? "'a'" : "0";
        foreach (var group in new[] { "GROUP BY m.id", "GROUP BY m.site_id", "GROUP BY ROLLUP (m.id)", "GROUP BY ()", "" })
        {
            ComputedAgain(Procedure($"SELECT CASE WHEN {aggregate} IS NOT NULL THEN {aggregate} ELSE {other} END AS r FROM inv.meter AS m {group};"), "r");
            ComputedAgain(Procedure($"SELECT CASE WHEN {aggregate} IS NULL THEN {other} ELSE {aggregate} END AS r FROM inv.meter AS m {group};"), "r");
        }
    }

    [Theory]
    [InlineData("SELECT MAX(x.r) AS r FROM (SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x GROUP BY x.id HAVING MAX(x.r) = 1;", "inv.next_reading(m.id)")]
    [InlineData("SELECT MAX(v.r) AS r FROM inv.readings AS v GROUP BY v.id HAVING MAX(v.r) > 0;", "inv.next_reading(m.id)")]
    [InlineData("SELECT MAX(d.r) AS r FROM inv.dial AS d GROUP BY d.id HAVING MAX(d.r) IS NOT NULL;", "inv.next_reading(id)")]
    [InlineData("SELECT MAX(CASE WHEN g.r = 1 THEN 1 END) AS r FROM far.dbo.v AS g GROUP BY g.id HAVING MAX(CASE WHEN g.r = 1 THEN 1 END) IS NOT NULL;", "g.r reaches far.dbo.v")]
    public void A_test_proves_nothing_of_an_aggregate_over_a_column_the_server_may_compute_again(string query, string named) =>
        ComputedAgain(Procedure(query, Readings, "CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, r AS inv.next_reading(id));"), "r", named);

    /// <summary>With <c>GROUP BY</c> they are never NULL, whatever they hold, so only a query without one has anything to prove.</summary>
    [Theory]
    [InlineData("JSON_ARRAYAGG({0})")]
    [InlineData("JSON_OBJECTAGG(CAST(m.id AS varchar(9)) : {0})")]
    public void Having_proves_a_json_aggregate_unless_the_server_may_compute_its_argument_again(string aggregate)
    {
        string Query(string argument, string group) => $"SELECT {aggregate} AS r FROM inv.meter AS m {group} HAVING {aggregate} IS NOT NULL;".Replace("{0}", argument, StringComparison.Ordinal);

        ComputedAgain(Procedure(Query("inv.next_reading(m.id)", "")), "r");
        NeverNull(Procedure(Query("inv.next_reading(m.id)", "GROUP BY m.id")), "r");
        NeverNull(Procedure(Query("m.site_id", "")), "r");
    }

    /// <summary>A test proves an aggregate over a stored column, or over a function that reaches no CLR function, and a count, whose value may differ but isn't NULL.</summary>
    [Theory]
    [InlineData("MAX(d.seen)")]
    [InlineData("SUM(d.seen)")]
    [InlineData("AVG(d.seen)")]
    [InlineData("STDEV(d.seen)")]
    [InlineData("MAX(inv.plain(d.id))")]
    [InlineData("COUNT(inv.next_reading(d.id))")]
    [InlineData("COUNT_BIG(inv.next_reading(d.id))")]
    public void A_test_still_proves_an_aggregate_the_server_does_not_compute_again_and_a_count(string aggregate)
    {
        string[] schema = ["CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, seen int NULL);", "CREATE FUNCTION inv.plain(@meter int) RETURNS int AS BEGIN RETURN NULLIF(@meter, 0); END;"];
        foreach (var group in new[] { "GROUP BY d.id", "" })
        {
            NeverNull(Procedure($"SELECT {aggregate} AS r FROM inv.dial AS d {group} HAVING {aggregate} > 0;", schema), "r");
            NeverNull(Procedure($"SELECT CASE WHEN {aggregate} > 0 THEN {aggregate} ELSE 0 END AS r FROM inv.dial AS d {group};", schema), "r");
        }
    }

    [Fact]
    public void Isnull_of_an_aggregate_over_a_clr_scalar_functions_value_can_be_null()
    {
        foreach (var having in new[] { "HAVING MAX(inv.next_reading(m.id)) IS NOT NULL", "" })
            ComputedAgain(Procedure($"SELECT ISNULL(MAX(inv.next_reading(m.id)), 0) AS r FROM inv.meter AS m GROUP BY m.id {having};"), "r");
    }

    // ---- filters the server has of its own ------------------------------------------------------------------------------

    private const string Shelf = "CREATE TABLE inv.dial (id int NOT NULL PRIMARY KEY, seen int NULL, read_again AS inv.next_reading(id));";

    /// <summary><c>UNPIVOT</c> leaves out a NULL as a filter does, so one listed column that may be computed again is enough.</summary>
    [Theory]
    [InlineData("SELECT u.r FROM %D% UNPIVOT (r FOR c IN (a, b)) AS u;")]
    [InlineData("SELECT u.r FROM %D% UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT u.r FROM %D% UNPIVOT (r FOR c IN (b, a)) AS u WHERE u.r IS NOT NULL;")]
    [InlineData("SELECT CASE WHEN u.r IS NOT NULL THEN u.r ELSE 0 END AS r FROM %D% UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT ISNULL(u.r, 0) AS r FROM %D% UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT COALESCE(u.r, 0) AS r FROM %D% UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT MAX(u.r) AS r FROM %D% UNPIVOT (r FOR c IN (a)) AS u GROUP BY u.id;")]
    [InlineData("WITH d AS (SELECT m.id, inv.next_reading(m.id) AS a FROM inv.meter AS m WHERE inv.next_reading(m.id) > 0) SELECT u.r FROM d UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT w.r FROM (SELECT u.id, u.v FROM %D% UNPIVOT (v FOR c IN (a)) AS u) AS e UNPIVOT (r FOR c IN (v)) AS w;")]
    [InlineData("SELECT u.r FROM (SELECT m.id, ISNULL(inv.next_reading(m.id), 0) AS a FROM inv.meter AS m) AS d UNPIVOT (r FOR c IN (a)) AS u;")]
    public void The_value_of_an_unpivot_can_be_null_where_a_clr_scalar_function_computes_one(string query) =>
        ComputedAgain(Procedure(query.Replace("%D%", "(SELECT m.id, inv.next_reading(m.id) AS a, m.site_id AS b FROM inv.meter AS m) AS d", StringComparison.Ordinal)), "r");

    [Fact]
    public void The_value_of_an_unpivot_can_be_null_where_a_view_or_a_computed_column_holds_the_call()
    {
        ComputedAgain(Procedure("SELECT u.v FROM inv.readings AS d UNPIVOT (v FOR c IN (r)) AS u;", Readings), "v");
        ComputedAgain(Procedure("SELECT u.v FROM inv.dial AS d UNPIVOT (v FOR c IN (read_again)) AS u;", Shelf), "v", "inv.next_reading(id)");
    }

    [Theory]
    [InlineData("SELECT u.r FROM inv.dial AS d UNPIVOT (r FOR c IN (seen)) AS u;")]
    [InlineData("SELECT u.r FROM (SELECT d.seen, inv.next_reading(d.id) AS other FROM inv.dial AS d) AS d UNPIVOT (r FOR c IN (seen)) AS u;")]
    [InlineData("SELECT u.r FROM (SELECT GREATEST(inv.next_reading(d.id), 0) AS a FROM inv.dial AS d) AS d UNPIVOT (r FOR c IN (a)) AS u;")]
    [InlineData("SELECT u.id AS r FROM inv.dial AS d UNPIVOT (v FOR c IN (read_again)) AS u;")]
    [InlineData("SELECT u.c AS r FROM inv.dial AS d UNPIVOT (v FOR c IN (read_again)) AS u;")]
    [InlineData("SELECT d.id, inv.next_reading(d.id) AS a INTO #kept FROM inv.dial AS d; SELECT u.r FROM #kept AS k UNPIVOT (r FOR c IN (a)) AS u;")]
    public void The_other_values_of_an_unpivot_are_never_null(string query) =>
        NeverNull(Procedure(query, Shelf), "r");

    /// <summary>A right side never null keeps a NULL out by comparing the left value, which the server may compute again after it.</summary>
    [Theory]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %ONE%) AS x;")]
    [InlineData("WITH x AS (%CALL% INTERSECT %ONE%) SELECT x.r FROM x;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %ONE% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %CALL% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %ONE% UNION ALL %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%ONE% UNION ALL %CALL% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM ((%ONE% UNION ALL %CALL%) INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %ONE% EXCEPT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %ONE%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT ISNULL(x.r, 0) AS r FROM (%CALL% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT a.r FROM inv.meter AS m CROSS APPLY (SELECT inv.next_reading(m.id) AS r INTERSECT SELECT 1) AS a;")]
    public void An_intersects_value_can_be_null_where_a_clr_scalar_function_computes_the_left_one(string query) =>
        ComputedAgain(Procedure(Sets(query)), "r");

    [Theory]
    [InlineData("SELECT x.r FROM (%ONE% INTERSECT %CALL%) AS x;")]
    [InlineData("SELECT x.r FROM (%SEEN% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%SEEN% INTERSECT %CALL% INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (SELECT d.id, GREATEST(inv.next_reading(d.id), 0) AS r FROM inv.dial AS d INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (SELECT inv.next_reading(d.id) AS other, d.seen AS r FROM inv.dial AS d INTERSECT SELECT 1, 1) AS x;")]
    [InlineData("SELECT d.id, inv.next_reading(d.id) AS a INTO #kept FROM inv.dial AS d; SELECT x.r FROM (SELECT k.id, k.a AS r FROM #kept AS k INTERSECT %ONE%) AS x;")]
    public void An_intersects_other_values_are_never_null(string query) =>
        NeverNull(Procedure(Sets(query), Shelf), "r");

    [Theory]
    [InlineData("SELECT x.r FROM (%CALL% UNION ALL %BIG%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (%BIG% UNION ALL %CALL%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (%CALL% UNION %BIG%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (%CALL% EXCEPT %BIG%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("WITH x AS (%CALL% UNION ALL %BIG%) SELECT CASE WHEN x.r IS NOT NULL THEN x.r ELSE 0 END AS r FROM x;")]
    [InlineData("SELECT COALESCE(x.r, 0) AS r FROM (%CALL% UNION ALL %BIG%) AS x;")]
    [InlineData("SELECT p.v AS r FROM (%CALL% UNION ALL %BIG%) AS x UNPIVOT (v FOR c IN (r)) AS p;")]
    [InlineData("SELECT x.r FROM (%CALL% INTERSECT %BIG%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM ((%TEXT% EXCEPT SELECT d.id, 5 FROM inv.dial AS d) INTERSECT %ONE%) AS x;")]
    [InlineData("SELECT x.r FROM (%CALL% UNION ALL SELECT d.id, N'1' FROM inv.dial AS d) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT a.r FROM inv.meter AS m CROSS APPLY (VALUES (inv.next_reading(m.id)), (CAST(1 AS bigint))) AS a(r) WHERE a.r IS NOT NULL;")]
    [InlineData("SELECT a.r FROM inv.meter AS m CROSS APPLY (VALUES (CAST(1 AS bigint)), (inv.next_reading(m.id))) AS a(r) WHERE a.r IS NOT NULL;")]
    public void A_test_proves_nothing_of_a_clr_scalar_functions_value_a_set_operation_or_a_values_list_converts(string query) =>
        ComputedAgain(Procedure(Converted(query), Shelf), "r", "inv.next_reading(");

    [Theory]
    [InlineData("SELECT x.r FROM (%SEEN% UNION ALL %BIG%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (%SEEN% EXCEPT %WIDE%) AS x WHERE x.r IS NOT NULL;")]
    [InlineData("SELECT x.r FROM (%SEEN% INTERSECT %WIDE%) AS x WHERE x.r IS NOT NULL;")]
    public void A_test_still_proves_a_converted_column_whose_values_no_clr_scalar_function_computes(string query) =>
        NeverNull(Procedure(Converted(query), Shelf), "r");

    private static string Converted(string query) => Sets(query
        .Replace("%BIG%", "SELECT d.id, CAST(1 AS bigint) AS r FROM inv.dial AS d", StringComparison.Ordinal)
        .Replace("%WIDE%", "SELECT d.id, CAST(inv.next_reading(d.id) AS bigint) AS r FROM inv.dial AS d", StringComparison.Ordinal)
        .Replace("%TEXT%", "SELECT d.id, CAST(inv.next_reading(d.id) AS varchar(9)) AS r FROM inv.dial AS d", StringComparison.Ordinal));

    [Fact]
    public void An_except_proves_nothing_of_its_left_value_whatever_it_is()
    {
        foreach (var left in new[] { "%CALL%", "%SEEN%" })
            Assert.NotEmpty(Rules(Procedure(Sets($"SELECT x.r FROM ({left} EXCEPT SELECT m.id, NULL FROM inv.meter AS m) AS x;"), Shelf), "r"));
    }

    private static string Sets(string query) => query
        .Replace("%CALL%", "SELECT m.id, inv.next_reading(m.id) AS r FROM inv.meter AS m", StringComparison.Ordinal)
        .Replace("%ONE%", "SELECT m.id, 1 AS r FROM inv.meter AS m", StringComparison.Ordinal)
        .Replace("%SEEN%", "SELECT d.id, d.seen AS r FROM inv.dial AS d", StringComparison.Ordinal);

    /// <summary>The queries of an inline function that test its parameter and give it.</summary>
    public static TheoryData<string> TestedParameters =>
    [
        "SELECT @v AS r WHERE @v IS NOT NULL",
        "SELECT @v AS r WHERE @v = 1",
        "SELECT CASE WHEN @v IS NOT NULL THEN @v ELSE 0 END AS r",
        "SELECT CASE WHEN @v IS NULL THEN 0 ELSE @v END AS r",
        "SELECT IIF(@v IS NULL, 0, @v) AS r",
        "SELECT ISNULL(@v, 0) AS r WHERE @v IS NOT NULL",
        "SELECT MAX(@v) AS r FROM inv.meter AS k WHERE @v IS NOT NULL GROUP BY k.id",
        "SELECT @v AS r FROM inv.meter AS k GROUP BY k.id HAVING @v IS NOT NULL",
        "SELECT d.r FROM (SELECT @v AS r WHERE @v IS NOT NULL) AS d",
        "SELECT @v AS r WHERE @v IS NOT NULL UNION ALL SELECT 0",
        "SELECT t.r FROM inv.given(@v) AS t",
        "SELECT t.r FROM inv.given_on(@v) AS t",
    ];

    /// <summary>The server puts the argument in place of the parameter, so it copies the call into the test and into what is given.</summary>
    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_nothing_of_an_inline_functions_parameter_given_a_clr_scalar_functions_value(string body)
    {
        ComputedAgain(Procedure("SELECT t.r FROM inv.meter AS m CROSS APPLY inv.tested(inv.next_reading(m.id)) AS t;", Tested(body)), "r");
        ComputedAgain(Procedure("SELECT t.r FROM (SELECT inv.next_reading(m.id) AS v FROM inv.meter AS m) AS x CROSS APPLY inv.tested(x.v) AS t;", Tested(body)), "r");
    }

    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_an_inline_functions_parameter_given_a_constant(string body) =>
        NeverNull(Procedure("SELECT t.r FROM inv.tested(1) AS t;", Tested(body)), "r");

    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_an_inline_functions_parameter_given_a_variable(string body) =>
        NeverNull(Procedure("DECLARE @held int = inv.next_reading(1); SELECT t.r FROM inv.tested(@held) AS t;", Tested(body)), "r");

    [Theory]
    [MemberData(nameof(TestedParameters))]
    public void A_test_proves_an_inline_functions_parameter_given_a_stored_column(string body) =>
        NeverNull(Procedure("SELECT t.r FROM inv.dial AS d CROSS APPLY inv.tested(d.seen) AS t;", Tested(body)), "r");

    private static string[] Tested(string body) =>
    [
        Shelf,
        "CREATE FUNCTION inv.given(@w int) RETURNS TABLE AS RETURN SELECT @w AS r WHERE @w IS NOT NULL;",
        "CREATE FUNCTION inv.given_on(@w int) RETURNS TABLE AS RETURN SELECT t.r FROM inv.given(@w) AS t;",
        $"CREATE FUNCTION inv.tested(@v int) RETURNS TABLE AS RETURN {body};",
    ];

    /// <summary>A variable holds what was stored in it, so a test of one still proves it.</summary>
    [Theory]
    [InlineData("DECLARE @held int = inv.next_reading(1); IF @held IS NOT NULL SELECT @held AS r;")]
    [InlineData("DECLARE @held int = inv.next_reading(1); SELECT CASE WHEN @held IS NOT NULL THEN @held ELSE 0 END AS r;")]
    [InlineData("DECLARE @held int; SELECT @held = x.v FROM (SELECT inv.next_reading(m.id) AS v FROM inv.meter AS m WHERE m.id = 1) AS x; SELECT @held AS r WHERE @held IS NOT NULL;")]
    public void A_test_proves_a_variable_a_clr_scalar_functions_value_was_stored_in(string body) =>
        NeverNull(Procedure(body), "r");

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
