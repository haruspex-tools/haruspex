using System.Globalization;

namespace Haruspex.DifferentialTests;

// IGNORE NULLS and RESPECT NULLS (SQL Server 2022) on FIRST_VALUE, LAST_VALUE, LAG and LEAD: what each gives, at compatibility
// levels 160 and 170, and the levels and functions the server takes them at. Inference's README.md, "Window functions", gives
// the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>
    /// Rows for the null treatment: group 1's v is NULL, 7, NULL, 9, NULL; group 2's is NULL throughout; n is never NULL; s is
    /// NULL where v is, in a collation that isn't the database's.
    /// </summary>
    private const string NullRows = """
        CREATE TABLE dbo.obs_nulls (id int NOT NULL PRIMARY KEY, g int NOT NULL, n int NOT NULL, v int NULL, s varchar(10) COLLATE Latin1_General_100_CS_AS NULL);
        INSERT INTO dbo.obs_nulls VALUES (1, 1, 10, NULL, NULL), (2, 1, 20, 7, 'x'), (3, 1, 30, NULL, NULL), (4, 1, 40, 9, 'y'), (5, 1, 50, NULL, NULL),
            (6, 2, 60, NULL, NULL), (7, 2, 70, NULL, NULL);
        """;

    /// <summary>
    /// What a batch over <see cref="NullRows"/> returns at each of compatibility levels 160 and 170, in a database of the test's
    /// own: each set's rows, a row's values joined by <c>|</c>, rows by <c>;</c>, sets by <c> / </c>.
    /// </summary>
    private async Task<string[]> AtLevels160And170(string batch)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(NullRows, token);
        var seen = new List<string>();
        foreach (var level in new[] { 160, 170 })
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var session = await scratch.SessionAsync(token);
#pragma warning disable CA2100 // The test's own SQL.
            await using var command = session.Command(batch);
#pragma warning restore CA2100
            await using var reader = await command.ExecuteReaderAsync(token);
            var sets = new List<string>();
            do
            {
                var rows = new List<string>();
                while (await reader.ReadAsync(token))
                    rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))));
                sets.Add(string.Join(";", rows));
            }
            while (await reader.NextResultAsync(token));
            seen.Add(string.Join(" / ", sets));
        }

        return [.. seen];
    }

    [Fact]
    public async Task Ignore_nulls_and_respect_nulls_are_taken_at_every_compatibility_level_and_only_by_four_window_functions()
    {
        // A procedure with either clause on each function is created and runs at each level from 100: the clause needs no level.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(NullRows, token);
        var accepted = new List<string>();
        foreach (var level in new[] { 100, 110, 120, 130, 140, 150, 160, 170 })
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync(
                """
                CREATE OR ALTER PROCEDURE dbo.obs_treated AS
                SELECT FIRST_VALUE(v) IGNORE NULLS OVER (ORDER BY id) AS a, FIRST_VALUE(v) RESPECT NULLS OVER (ORDER BY id) AS b,
                       LAST_VALUE(v) IGNORE NULLS OVER (ORDER BY id) AS c, LAST_VALUE(v) RESPECT NULLS OVER (ORDER BY id) AS d,
                       LAG(v, 1, 0) IGNORE NULLS OVER (ORDER BY id) AS e, LAG(v) RESPECT NULLS OVER (ORDER BY id) AS f,
                       LEAD(v, 2) IGNORE NULLS OVER (ORDER BY id) AS g, LEAD(v, 1, 0) RESPECT NULLS OVER (ORDER BY id) AS h
                FROM dbo.obs_nulls;
                """,
                token);
            await scratch.ExecuteAsync("EXECUTE dbo.obs_treated;", token);
            accepted.Add(level.ToString(CultureInfo.InvariantCulture));
        }

        Assert.Equal("100 110 120 130 140 150 160 170", string.Join(' ', accepted));

        // On any other function the clause is refused when the procedure is created (16208); inside the parentheses, or both
        // clauses at once, it doesn't parse (102).
        foreach (var call in new[] { "MAX(v) IGNORE NULLS OVER (ORDER BY id)", "SUM(v) RESPECT NULLS OVER ()", "ROW_NUMBER() IGNORE NULLS OVER (ORDER BY id)" })
            Assert.Equal((call, 16208), (call, (await Run([NullRows], $"SELECT {call} AS x FROM dbo.obs_nulls;")).Error));
        foreach (var call in new[] { "FIRST_VALUE(v IGNORE NULLS) OVER (ORDER BY id)", "FIRST_VALUE(v) IGNORE NULLS RESPECT NULLS OVER (ORDER BY id)" })
            Assert.Equal((call, 102), (call, (await Run([NullRows], $"SELECT {call} AS x FROM dbo.obs_nulls;")).Error));
    }

    [Fact]
    public async Task Respect_nulls_is_the_call_without_it_and_ignore_nulls_keeps_the_arguments_type_and_collation()
    {
        // Described alike with either clause or none: the argument's type, its length and collation, a LAG default converted to
        // it, and each column nullable as the server describes any window function's.
        const string Calls = """
            FIRST_VALUE(s) {0} OVER (ORDER BY id) AS a, LAST_VALUE(n) {0} OVER (ORDER BY id) AS b,
            LAG(s, 1, 'a longer default') {0} OVER (ORDER BY id) AS c, LEAD(n) {0} OVER (ORDER BY id) AS d
            """;
        var described = new List<string>();
        foreach (var clause in new[] { "", "RESPECT NULLS", "IGNORE NULLS" })
        {
            var query = $"SELECT {string.Format(CultureInfo.InvariantCulture, Calls, clause)} FROM dbo.obs_nulls";
            described.AddRange(await AtLevels160And170(
                $"SELECT name, system_type_name, ISNULL(collation_name, '-'), is_nullable FROM sys.dm_exec_describe_first_result_set(N'{query.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0) ORDER BY column_ordinal;"));
        }

        Assert.All(described, d => Assert.Equal("a|varchar(10)|Latin1_General_100_CS_AS|True;b|int|-|True;c|varchar(10)|Latin1_General_100_CS_AS|True;d|int|-|True", d));

        // The values: RESPECT NULLS gives what no clause gives, for each function, with and without an offset and a default (a,
        // row 2: the next row's NULL, which IGNORE NULLS would pass over). A default too long for the column is cut, ignoring
        // NULLs or not, and keeps the column's collation (e).
        var values = await AtLevels160And170("""
            SELECT id, FIRST_VALUE(v) RESPECT NULLS OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 1 FOLLOWING) AS a,
                   FIRST_VALUE(v) OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 1 FOLLOWING) AS a0,
                   LAST_VALUE(v) RESPECT NULLS OVER (PARTITION BY g ORDER BY id) AS b, LAST_VALUE(v) OVER (PARTITION BY g ORDER BY id) AS b0,
                   LAG(v, 1, -1) RESPECT NULLS OVER (PARTITION BY g ORDER BY id) AS c, LAG(v, 1, -1) OVER (PARTITION BY g ORDER BY id) AS c0,
                   LEAD(v, 2) RESPECT NULLS OVER (PARTITION BY g ORDER BY id) AS d, LEAD(v, 2) OVER (PARTITION BY g ORDER BY id) AS d0,
                   LAG(s, 1, 'a longer default') IGNORE NULLS OVER (ORDER BY id) AS e,
                   SQL_VARIANT_PROPERTY(LAG(s, 1, 'a longer default') IGNORE NULLS OVER (ORDER BY id), 'Collation') AS ec
            FROM dbo.obs_nulls ORDER BY id;
            """);
        Assert.All(values, v => Assert.Equal(
            "1|7|7|null|null|-1|-1|null|null|a longer d|Latin1_General_100_CS_AS;"
            + "2|null|null|7|7|null|null|9|9|null|null;"
            + "3|9|9|null|null|7|7|null|null|x|Latin1_General_100_CS_AS;"
            + "4|null|null|9|9|null|null|null|null|x|Latin1_General_100_CS_AS;"
            + "5|null|null|null|null|9|9|null|null|y|Latin1_General_100_CS_AS;"
            + "6|null|null|null|null|-1|-1|null|null|y|Latin1_General_100_CS_AS;"
            + "7|null|null|null|null|null|null|null|null|y|Latin1_General_100_CS_AS",
            v));
    }

    [Fact]
    public async Task First_and_last_value_ignoring_nulls_are_null_only_when_every_value_the_frame_reaches_is_or_it_is_empty()
    {
        // The first or last value in the frame that isn't NULL: NULL where every value the frame reaches is (rows 1, 6 and 7, the
        // whole of group 2, and after row 4 in group 1), and over an empty frame (the last row, nothing following), over a
        // column never NULL too. Over a frame holding the current row, a column never NULL is never NULL.
        var seen = await AtLevels160And170("""
            SELECT id, FIRST_VALUE(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS a, LAST_VALUE(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS b,
                   FIRST_VALUE(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) AS c,
                   LAST_VALUE(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id ROWS BETWEEN 1 FOLLOWING AND UNBOUNDED FOLLOWING) AS d,
                   FIRST_VALUE(n) IGNORE NULLS OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS e,
                   LAST_VALUE(n) IGNORE NULLS OVER (ORDER BY id) AS f
            FROM dbo.obs_nulls ORDER BY id;
            """);
        Assert.All(seen, s => Assert.Equal(
            "1|null|null|7|9|20|10;2|7|7|7|9|30|20;3|7|7|7|9|40|30;4|7|9|7|null|50|40;5|7|9|7|null|60|50;6|null|null|null|null|70|60;7|null|null|null|null|null|70",
            s));
    }

    [Fact]
    public async Task Lag_and_lead_ignoring_nulls_count_rows_and_give_the_default_only_past_the_partitions_edge()
    {
        // LAG(v, k) IGNORE NULLS is the last value not NULL at or before the row k back, LEAD's the first at or after the row k
        // ahead: the offset counts rows, not values (a, row 4: row 2's 7, where counting values would find none). Past the
        // partition's edge it is NULL, or the default (b, rows 1 and 6); where that row is there but it and every row before it
        // are NULL, it is NULL, not the default (b, rows 2 and 7; d, row 4). Over a column never NULL with a default it is never
        // NULL (e). Offset 0 is not the row itself: over a NULL it reads on to an earlier row (f, rows 3 and 5), never past the
        // edge, so never the default (g, row 1); a branch that proved the current row's v NULL proves nothing of it (h).
        var seen = await AtLevels160And170("""
            SELECT id, LAG(v, 2) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS a, LAG(v, 1, -1) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS b,
                   LEAD(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS c, LEAD(v, 1, -1) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS d,
                   LAG(n, 1, -1) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS e, LAG(v, 0) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS f,
                   LAG(v, 0, -1) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS g,
                   CASE WHEN v IS NULL THEN LAG(v, 0) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) END AS h,
                   LAG(n) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS i
            FROM dbo.obs_nulls ORDER BY id;
            """);
        Assert.All(seen, s => Assert.Equal(
            "1|null|-1|7|7|-1|null|null|null|null;2|null|null|9|9|10|7|7|null|10;3|null|7|9|9|20|7|7|7|20;4|7|7|null|null|30|9|9|null|30;"
            + "5|7|9|null|-1|40|9|9|9|40;6|null|-1|null|null|-1|null|null|null|null;7|null|null|null|-1|60|null|null|null|60",
            s));

        // A NULL offset is NULL, or the default where there is one, with the clause as without it.
        Assert.All(
            await AtLevels160And170("DECLARE @k int = NULL; SELECT id, LAG(n, @k) IGNORE NULLS OVER (ORDER BY id) AS a, LAG(n, @k, -1) IGNORE NULLS OVER (ORDER BY id) AS b, LAG(n, @k, -1) OVER (ORDER BY id) AS c FROM dbo.obs_nulls WHERE id < 3 ORDER BY id;"),
            s => Assert.Equal("1|null|-1|-1;2|null|-1|-1", s));
    }
}
