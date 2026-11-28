using System.Globalization;
using System.Text;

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

    private const string Grouped = "FROM #t AS t LEFT JOIN #u AS u ON u.t_id = t.id GROUP BY t.id, u.k, t.n, u.n, t.s, u.s";

    /// <summary>
    /// Where the server writes each expression as <c>z</c>: <c>flat</c> when it is a column of no table wherever it stands and
    /// whichever table is which, or else <c>column</c>. Each is written before <c>u</c> opens, where becoming one of <c>u</c>'s
    /// columns would open it, and after, where becoming one of <c>t</c>'s would move it out.
    /// </summary>
    private async Task<IReadOnlyList<string>> Placed(string[] expressions, string from, string option)
    {
        var batch = new StringBuilder(TwoTables);
        foreach (var expression in expressions)
        {
            foreach (var (a, b) in new[] { ("u.", "t."), ("t.", "u.") })
            {
                var z = expression.Replace("A.", a, StringComparison.Ordinal).Replace("B.", b, StringComparison.Ordinal);
                batch.Append(CultureInfo.InvariantCulture, $"SELECT t.id, {z} AS z {from} FOR JSON AUTO, INCLUDE_NULL_VALUES{option};\n");
                batch.Append(CultureInfo.InvariantCulture, $"SELECT t.id, u.k, {z} AS z {from} FOR JSON AUTO, INCLUDE_NULL_VALUES{option};\n");
            }
        }

        var written = (await Query(batch.ToString())).Select(set => string.Concat(set)).ToList();
        Assert.Equal(expressions.Length * 4, written.Count);
        return [.. expressions.Select((e, i) =>
            Enumerable.Range(i * 4, 4).All(n => written[n].StartsWith(n % 2 == 0 ? """[{"id":1,"z":""" : """[{"id":1,"u":[{"k":1,"z":""", StringComparison.Ordinal))
                ? $"{e}: flat"
                : $"{e}: column")];
    }

    [Theory]
    [MemberData(nameof(TwoTableQueries))]
    public async Task An_expression_of_a_kept_form_is_a_column_of_no_table_with_operands_from_one_table_or_both(string from, string option) =>
        Assert.Equal(AutoPlacement.Flat.Select(e => $"{e}: flat"), await Placed(AutoPlacement.Flat, from, option));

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
