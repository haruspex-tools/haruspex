using System.Text.RegularExpressions;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// Where FOR JSON AUTO places an expression over two tables (ForJsonObservationTests.AutoPlacement.cs runs the same lists).
public partial class ForJsonAutoTests
{
    private const string TwoTables = "FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.id";

    private const string Grouped = TwoTables + " GROUP BY t.id, u.k, t.n, u.n, t.s, u.s";

    public static TheoryData<string> Flat => [.. AutoPlacement.Flat];

    public static TheoryData<string> FlatGrouped => [.. AutoPlacement.FlatGrouped];

    public static TheoryData<string> NotPlaced => [.. AutoPlacement.BecomesTheColumn, .. AutoPlacement.FlatButNotKept];

    private static IrDocument Over(string query) => InferProcedure.Infer(
        "*.*",
        ("tables.sql", $"CREATE TABLE dbo.t ({AutoPlacement.Columns});\nGO\nCREATE TABLE dbo.u ({AutoPlacement.Columns});"),
        ("f.sql", "CREATE FUNCTION dbo.same (@x int) RETURNS int AS BEGIN RETURN @x; END"),
        ("v.sql", "CREATE VIEW dbo.v AS SELECT id, t_id, k, n FROM dbo.t;"),
        ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{AutoPlacement.Parameters}\n{query}"));

    private static IEnumerable<string> BothWays(string expression) =>
        new[] { ("u.", "t."), ("t.", "u.") }.Select(way => expression.Replace("A.", way.Item1, StringComparison.Ordinal).Replace("B.", way.Item2, StringComparison.Ordinal));

    /// <summary>The keys of the first result's objects, the outermost's and then, after a colon, each one inside.</summary>
    private static string Keys(IrDocument doc)
    {
        var levels = new List<string>();
        for (var type = Results(doc)[0].Type; type is IrArray { Items: IrRef row };)
        {
            var fields = doc.Types[row.Name].Fields;
            levels.Add(string.Join(",", fields.Select(f => f.Name)));
            type = fields[^1].Name == "u" ? fields[^1].Type : row;
        }

        return string.Join(":", levels);
    }

    private static void AssertFlat(string expression, string from)
    {
        foreach (var z in BothWays(expression))
        {
            Assert.Equal("id,z", Keys(Over($"SELECT t.id, {z} AS z {from} FOR JSON AUTO;")));
            Assert.Equal("id,u:k,z", Keys(Over($"SELECT t.id, u.k, {z} AS z {from} FOR JSON AUTO;")));
        }
    }

    [Theory]
    [MemberData(nameof(Flat))]
    public void An_expression_of_a_kept_form_is_a_column_of_no_table(string expression) => AssertFlat(expression, TwoTables);

    [Theory]
    [MemberData(nameof(FlatGrouped))]
    public void An_aggregate_is_a_column_of_no_table(string expression) => AssertFlat(expression, Grouped);

    [Theory]
    [MemberData(nameof(NotPlaced))]
    [InlineData("dbo.same(A.n)")]
    [InlineData("CAST(A.nn AS int)")]
    public void An_expression_the_server_may_simplify_to_a_column_makes_the_result_unknown_saying_so(string expression)
    {
        // An_expression_the_server_simplifies_to_a_column_is_placed_as_that_column: claimed flat before this rule.
        foreach (var z in BothWays(expression))
        {
            var unknown = Unknown(Over($"SELECT t.id, {z} AS z {TwoTables} FOR JSON AUTO;"), "results[0]");

            Assert.Equal(IrUnknownReason.UnsupportedQuery, unknown.Reason);
            Assert.Contains("simplifies", unknown.Detail, StringComparison.Ordinal);
            Assert.Contains("p.sql:3:14", unknown.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("(SELECT id, t_id, k, NULL AS n FROM dbo.t) AS t")]
    [InlineData("(SELECT d.id, d.t_id, d.k, d.n FROM (SELECT id, t_id, k, NULL AS n FROM dbo.t) AS d) AS t")]
    [InlineData("c AS t")]
    [InlineData("(VALUES (1, 1, 1, NULL)) AS t (id, t_id, k, n)")]
    [InlineData("dbo.t AS t0 CROSS APPLY (SELECT t0.id, t0.t_id, t0.k, NULL AS n) AS t")]
    [InlineData("dbo.v AS t")]
    public void Coalesce_of_a_column_no_table_stores_makes_the_result_unknown(string source)
    {
        // Coalesce_of_a_column_that_is_a_null_literal_is_placed_as_its_next_argument. A view's column may be one too.
        foreach (var z in new[] { "COALESCE(t.n, u.n)", "COALESCE(t.n, NULL, u.n)", "COALESCE((t.n), u.n)", "COALESCE(+t.n, u.n)" })
        {
            var unknown = Unknown(Over($"WITH c AS (SELECT id, t_id, k, NULL AS n FROM dbo.t) SELECT u.id, {z} AS z, t.id AS tid FROM dbo.u AS u JOIN {source} ON t.id = u.t_id FOR JSON AUTO;"), "results[0]");
            Assert.Contains("simplifies", unknown.Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("CREATE TABLE #s (id int NOT NULL, n int NULL);", "#s")]
    [InlineData("DECLARE @s TABLE (id int NOT NULL, n int NULL);", "@s")]
    public void Coalesce_of_a_temporary_tables_or_a_table_variables_column_first_is_a_column_of_no_table(string declared, string table) =>
        Assert.Equal(
            "id,z",
            Keys(Over($"{declared} SELECT t.id, COALESCE(s.n, t.n) AS z FROM dbo.t AS t JOIN {table} AS s ON s.id = t.id FOR JSON AUTO;")));

    [Theory]
    [MemberData(nameof(NotPlaced))]
    public void With_one_table_or_under_path_an_expression_is_placed_as_before(string expression)
    {
        // With_one_table_every_expression_is_in_the_one_object.
        var z = expression.Replace("A.", "t.", StringComparison.Ordinal).Replace("B.", "t.", StringComparison.Ordinal);
        Assert.Equal("id,z", Keys(Over($"SELECT t.id, {z} AS z FROM dbo.t AS t FOR JSON AUTO;")));
        Assert.Equal("id,value,z", Keys(Over($"SELECT t.id, j.value, {z} AS z FROM dbo.t AS t CROSS APPLY OPENJSON(N'[1]') AS j FOR JSON AUTO;")));
        Assert.Equal("id,z", Keys(Over($"SELECT t.id, {BothWays(expression).First()} AS z {TwoTables} FOR JSON PATH;")));
    }

    [Fact]
    public void Every_function_the_catalogue_writes_as_a_call_is_among_the_forms_observed()
    {
        // The rule keeps a call of any of them, so a function added to the catalogue needs a probe before this passes.
        var kept = string.Join("\n", AutoPlacement.Flat);
        var grouped = string.Join("\n", AutoPlacement.FlatGrouped);
        static bool Called(string probes, BuiltInFunction f, string after) =>
            Regex.IsMatch(probes, $@"(?m)(?<![\w@]){Regex.Escape(f.Name)}{after}", RegexOptions.IgnoreCase);

        Assert.Empty(ScalarFunctions.All.Where(f => f != ScalarFunctions.NextValueFor && !Called(kept, f, @"(?!\w)")).Select(f => f.Code));
        Assert.Empty(AggregateFunctions.All.Where(f => !Called(grouped, f, @"\(")).Select(f => f.Code));
        Assert.Empty(WindowFunctions.All.Where(f => !Called(kept, f, @"\([^\n]*\bOVER\b")).Select(f => f.Code));
    }
}
