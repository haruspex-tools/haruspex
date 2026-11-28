using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Where FOR JSON AUTO places a column that is an expression, over two tables: by what it simplifies to when the query compiles.
public partial class ForJsonObservationTests
{
    private const string TwoTables = $"""
        CREATE TABLE #t ({AutoPlacement.Columns});
        CREATE TABLE #u ({AutoPlacement.Columns});
        INSERT INTO #t VALUES (1, 1, 1, 3, 3, N'a', N'a', 1, 1, '2026-01-01', '2026-01-01', N'[1]', 0x01, 1, N'<a>1</a>');
        INSERT INTO #u VALUES (1, 1, 1, 4, 4, N'b', N'b', 2, 2, '2026-01-02', '2026-01-02', N'[2]', 0x02, 2, N'<a>2</a>');
        {AutoPlacement.Parameters}

        """;

    public static TheoryData<string, string> TwoTableQueries => new()
    {
        { "FROM #t AS t JOIN #u AS u ON u.t_id = t.id", "" },
        { "FROM #t AS t LEFT JOIN #u AS u ON u.t_id = t.id", "" },
        { "FROM (SELECT * FROM #t) AS t JOIN (SELECT * FROM #u) AS u ON u.t_id = t.id", "" },
        { "FROM #t AS t CROSS APPLY (SELECT TOP (5) * FROM #u AS x WHERE x.t_id = t.id) AS u", "" },
        { "FROM #t AS t JOIN #u AS u ON u.t_id = t.id", " OPTION (RECOMPILE)" },
        { "FROM #t AS t JOIN #u AS u ON u.t_id = t.id WHERE u.n = 4 AND t.n IS NOT NULL AND t.n = 3 AND u.n IS NOT NULL", "" },
    };

    /// <summary>
    /// One table's columns as constants, which the server may fold through: a NULL literal and a value, in a derived table, an
    /// <c>APPLY</c> and <c>VALUES</c>. The other table's are stored, and each expression is written both ways round.
    /// </summary>
    public static TheoryData<string> ConstantQueries => [.. NullQueries, $"FROM {Constant(Values)} AS t JOIN #u AS u ON u.t_id = t.id"];

    /// <summary>The same, with NULL literals only.</summary>
    public static TheoryData<string> NullQueries =>
    [
        $"FROM {Constant(Nulls)} AS t JOIN #u AS u ON u.t_id = t.id",
        $"FROM #t AS t0 CROSS APPLY (SELECT t0.id, t0.t_id, t0.k, {Nulls}) AS t JOIN #u AS u ON u.t_id = t.id",
        $"FROM (VALUES (1, 1, 1, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)) AS t (id, t_id, k, n, nn, s, sn, de, f, d2, bg, dto, mx, vb, x) JOIN #u AS u ON u.t_id = t.id",
        $"WITH c AS (SELECT id, t_id, k, {Nulls} FROM #t) SELECT t.id FROM c AS t JOIN #u AS u ON u.t_id = t.id",
    ];

    /// <summary>A NULL literal for each column the forms read.</summary>
    private const string Nulls = "NULL AS n, NULL AS nn, NULL AS s, NULL AS sn, NULL AS de, NULL AS f, NULL AS d2, NULL AS bg, NULL AS dto, NULL AS mx, NULL AS vb, NULL AS x";

    /// <summary>A literal of each of the same columns' types.</summary>
    private const string Values = "4 AS n, 4 AS nn, N'b' AS s, N'b' AS sn, 2.00 AS de, 2e0 AS f, CAST('2026-01-02' AS datetime2(3)) AS d2, "
        + "CAST(2 AS bigint) AS bg, CAST('2026-01-02' AS datetimeoffset(3)) AS dto, N'[2]' AS mx, 0x02 AS vb, CAST(N'<a>2</a>' AS xml) AS x";

    private static string Constant(string columns) => $"(SELECT id, t_id, k, {columns} FROM #t)";

    private const string Grouped = "FROM #t AS t LEFT JOIN #u AS u ON u.t_id = t.id GROUP BY t.id, u.k, t.n, u.n, t.s, u.s";

    /// <summary>
    /// Where the server writes each expression as <c>z</c>: <c>flat</c> when it is a column of no table wherever it stands and
    /// whichever table is which; <c>column</c> when it moves; or the number of the error that refuses it, so that it writes nothing.
    /// Each is written before <c>u</c> opens, where becoming one of <c>u</c>'s columns would open it, and after, where becoming one
    /// of <c>t</c>'s would move it out. <paramref name="from"/> may begin with a <c>WITH</c>, whose query's select list is replaced.
    /// </summary>
    private async Task<IReadOnlyList<string>> Placed(string[] expressions, string from, string option)
    {
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var session = await server.ReadAsync(token);
        await using (var setup = session.Command(TwoTables.Replace(AutoPlacement.Parameters, "", StringComparison.Ordinal)))
            await setup.ExecuteNonQueryAsync(token);

        var placed = new List<string>();
        foreach (var expression in expressions)
        {
            var outcome = "flat";
            foreach (var (a, b) in new[] { ("u.", "t."), ("t.", "u."), })
            {
                var z = expression.Replace("A.", a, StringComparison.Ordinal).Replace("B.", b, StringComparison.Ordinal);
                foreach (var (select, flat) in new[] { ("t.id", """[{"id":1,"z":"""), ("t.id, u.k", """[{"id":1,"u":[{"k":1,"z":""") })
                {
                    var query = from.StartsWith("WITH", StringComparison.Ordinal)
                        ? from.Replace("SELECT t.id FROM", $"SELECT {select}, {z} AS z FROM", StringComparison.Ordinal)
                        : $"SELECT {select}, {z} AS z {from}";
                    try
                    {
                        await using var command = session.Command($"{AutoPlacement.Parameters} {query} FOR JSON AUTO, INCLUDE_NULL_VALUES{option};");
                        await using var reader = await command.ExecuteReaderAsync(token);
                        var text = new StringBuilder();
                        while (await reader.ReadAsync(token))
                            text.Append(reader.GetString(0));
                        if (outcome == "flat" && !text.ToString().StartsWith(flat, StringComparison.Ordinal))
                            outcome = "column";
                    }
                    catch (SqlException error)
                    {
                        outcome = outcome == "column" ? outcome : $"refused {error.Number.ToString(CultureInfo.InvariantCulture)}";
                    }
                }
            }

            placed.Add($"{expression}: {outcome}");
        }

        return placed;
    }

    [Theory]
    [MemberData(nameof(TwoTableQueries))]
    public async Task An_expression_of_a_kept_form_is_a_column_of_no_table_with_operands_from_one_table_or_both(string from, string option) =>
        Assert.Equal(AutoPlacement.Flat.Select(e => $"{e}: flat"), await Placed(AutoPlacement.Flat, from, option));

    [Theory]
    [MemberData(nameof(ConstantQueries))]
    public async Task An_expression_of_a_kept_form_is_a_column_of_no_table_over_a_column_that_is_a_constant(string from) =>
        // A NULL literal leaves some forms untyped, which the server refuses; refused, nothing is written, so nothing is misplaced.
        // COALESCE drops a NULL literal, so with one first (in parentheses or after a plus too) it is the next argument (the test
        // below), and is left out here.
        Assert.DoesNotContain(
            await Placed([.. AutoPlacement.Flat.Where(e => !Regex.IsMatch(e, @"^COALESCE\([(+]*A\."))], from, ""),
            p => p.EndsWith(": column", StringComparison.Ordinal));

    [Theory]
    [MemberData(nameof(NullQueries))]
    public async Task Coalesce_of_a_column_that_is_a_null_literal_is_placed_as_its_next_argument(string from) =>
        Assert.Equal(AutoPlacement.CoalesceOverAConstant.Select(e => $"{e}: column"), await Placed(AutoPlacement.CoalesceOverAConstant, from, ""));

    [Fact]
    public async Task An_aggregate_is_a_column_of_no_table() =>
        Assert.Equal(AutoPlacement.FlatGrouped.Select(e => $"{e}: flat"), await Placed(AutoPlacement.FlatGrouped, Grouped, ""));

    [Theory]
    [MemberData(nameof(TwoTableQueries))]
    public async Task An_expression_the_server_simplifies_to_a_column_is_placed_as_that_column(string from, string option) =>
        Assert.Equal(AutoPlacement.BecomesTheColumn.Select(e => $"{e}: column"), await Placed(AutoPlacement.BecomesTheColumn, from, option));

    [Theory]
    [MemberData(nameof(TwoTableQueries))]
    public async Task The_same_forms_are_columns_of_no_table_where_they_change_the_value(string from, string option) =>
        Assert.Equal(AutoPlacement.FlatButNotKept.Select(e => $"{e}: flat"), await Placed(AutoPlacement.FlatButNotKept, from, option));

    [Theory]
    [InlineData("CAST(u.n AS int)", """[{"id":1,"u":[{"z":4}]}]""")]
    [InlineData("u.s COLLATE database_default", """[{"id":1,"u":[{"z":"b"}]}]""")]
    [InlineData("IIF(1=1, u.n, 0)", """[{"id":1,"u":[{"z":4}]}]""")]
    [InlineData("CAST(u.n AS bigint)", """[{"id":1,"z":4}]""")]
    // A cast of a NOT NULL column to its own type stays a conversion under a JOIN and goes under a LEFT JOIN.
    [InlineData("CAST(u.nn AS int)", """[{"id":1,"z":4}]""")]
    public async Task A_conversion_collation_or_condition_that_changes_nothing_nests_under_its_columns_table(string expression, string expected) =>
        Assert.Equal(expected, await Json(TwoTables + $"SELECT t.id, {expression} AS z FROM #t AS t JOIN #u AS u ON u.t_id = t.id FOR JSON AUTO;"));

    [Fact]
    public async Task A_cast_of_a_not_null_column_to_its_own_type_nests_under_an_outer_join() =>
        Assert.Equal("""[{"id":1,"u":[{"z":4}]}]""", await Json(TwoTables + "SELECT t.id, CAST(u.nn AS int) AS z FROM #t AS t LEFT JOIN #u AS u ON u.t_id = t.id FOR JSON AUTO;"));

    [Theory]
    [InlineData("SELECT t.id, CAST(t.n AS int) AS z, IIF(1=1, t.n, 0) AS y FROM #t AS t FOR JSON AUTO;", """[{"id":1,"z":3,"y":3}]""")]
    [InlineData("SELECT t.id, j.value, CAST(j.value AS nvarchar(max)) AS z, IIF(1=1, t.n, 0) AS y FROM #t AS t CROSS APPLY OPENJSON(N'[1]') AS j FOR JSON AUTO;", """[{"id":1,"value":"1","z":"1","y":3}]""")]
    public async Task With_one_table_every_expression_is_in_the_one_object(string query, string expected) =>
        Assert.Equal(expected, await Json(TwoTables + query));
}
