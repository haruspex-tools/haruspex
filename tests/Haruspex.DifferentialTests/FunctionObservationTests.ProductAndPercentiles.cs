using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// PRODUCT, APPROX_PERCENTILE_CONT and APPROX_PERCENTILE_DISC: their types, when each is NULL, what each refuses, and whether two
// computations agree. Inference's README.md, "SUM, AVG and the statistical aggregates", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>A row of one value of each type these aggregates read, and some they refuse.</summary>
    private const string NumbersRow = """
        (SELECT CAST(1 AS tinyint) AS ti, CAST(1 AS smallint) AS si, CAST(1 AS int) AS i, CAST(1 AS bigint) AS bi, CAST(1 AS bit) AS bt, CAST(1 AS decimal(9,0)) AS d0,
                CAST(1 AS decimal(9,2)) AS d2, CAST(1 AS decimal(38,20)) AS d20, CAST(1 AS numeric(5,1)) AS n1, CAST(1 AS money) AS m, CAST(1 AS smallmoney) AS sm,
                CAST(1 AS float) AS f, CAST(1 AS real) AS r, CAST('1' AS varchar(5)) AS s, CAST('2026-01-01' AS date) AS da, 1 AS id) AS x
        """;

    [Fact]
    public async Task Product_is_typed_by_its_argument_and_a_decimal_with_places_has_6()
    {
        await server.NeedsAsync(ServerFeature.Product);
        const string Types = "a int, b int, c int, d bigint, e decimal(38,0), f decimal(38,6), g decimal(38,6), h numeric(38,6), i money, j money, k float, l float";
        foreach (var over in new[] { "", " OVER ()" })
        {
            Assert.Equal(
                Types,
                await Describe($"""
                    SELECT PRODUCT(ti){over} AS a, PRODUCT(si){over} AS b, PRODUCT(i){over} AS c, PRODUCT(bi){over} AS d, PRODUCT(d0){over} AS e, PRODUCT(d2){over} AS f,
                           PRODUCT(d20){over} AS g, PRODUCT(n1){over} AS h, PRODUCT(m){over} AS i, PRODUCT(sm){over} AS j, PRODUCT(f){over} AS k, PRODUCT(r){over} AS l
                    FROM {NumbersRow}
                    """));
        }

        Assert.Equal("v: 6;6", (await Run([], "SELECT PRODUCT(v) OVER () AS v FROM (VALUES (2), (3)) AS t (v);")).ToString());

        // DISTINCT and ALL keep the type, and an int product counts an int's ten digits beside a decimal.
        Assert.Equal("a int, b int, c decimal(13,2)", await Describe($"SELECT PRODUCT(DISTINCT i) AS a, PRODUCT(ALL i) AS b, PRODUCT(i) + MAX(d2) AS c FROM {NumbersRow}"));
        Assert.Equal("a,b: 24,12", (await Run([], "SELECT PRODUCT(v) AS a, PRODUCT(DISTINCT v) AS b FROM (VALUES (2), (2), (6)) AS t (v);")).ToString());

        // NULLs are skipped: NULL over none but NULLs, and over no rows, which is one row without GROUP BY and none with it.
        Assert.Equal("v: 3", (await Run([], "SELECT PRODUCT(v) AS v FROM (VALUES (3), (NULL)) AS t (v);")).ToString());
        Assert.Equal("v: null", (await Run([], "SELECT PRODUCT(v) AS v FROM (VALUES (CAST(NULL AS int))) AS t (v);")).ToString());
        Assert.Equal("v: null", (await Run([], "SELECT PRODUCT(v) AS v FROM (VALUES (1)) AS t (v) WHERE v = 0;")).ToString());
        Assert.Equal("v: ", (await Run([], "SELECT PRODUCT(v) AS v FROM (VALUES (1)) AS t (v) WHERE v = 0 GROUP BY v;")).ToString());
    }

    [Fact]
    public async Task Product_past_its_type_is_null_or_a_wrong_value_by_the_order_of_its_rows()
    {
        await server.NeedsAsync(ServerFeature.Product);
        // Past its type's range it is an error (8115) for every type, and under the caller's options the product starts again at
        // the next value: NULL when the last one read overflows it, and otherwise the product of those after, so the same
        // rows give 5 in one order and 2,000,000,000 in the other.
        const string Rows = "(VALUES (1, 2000000000), (2, 2000000000), (3, 5)) AS t (id, v)";
        static string Read(string type, string where, string order) => $"SELECT PRODUCT(v) AS v FROM (SELECT TOP (10) CAST(v AS {type}) AS v FROM {Rows} {where} ORDER BY id {order}) AS q OPTION (MAXDOP 1);";
        Assert.Equal(8115, (await Run([], Read("int", "", "ASC"))).Error);
        Assert.Equal("v: null", (await Run([], OptionsOff + Read("int", "WHERE id < 3", "ASC"))).ToString());
        Assert.Equal("v: 5", (await Run([], OptionsOff + Read("int", "", "ASC"))).ToString());
        Assert.Equal("v: 2000000000", (await Run([], OptionsOff + Read("int", "", "DESC"))).ToString());
        foreach (var (type, value) in new[] { ("bigint", "9000000000000000000"), ("decimal(38,0)", "99999999999999999999"), ("money", "900000000000000"), ("float", "1e200"), ("decimal(19,0)", "9999999999999999999") })
        {
            var many = type == "decimal(19,0)" ? 3 : 2;
            var product = $"SELECT PRODUCT(CAST({value} AS {type})) AS v FROM GENERATE_SERIES(1, {many});";
            Assert.Equal(8115, (await Run([], product)).Error);
            Assert.Equal("v: null", (await Run([], OptionsOff + product)).ToString());
        }

        // A decimal with places is rounded to six, which NUMERIC_ROUNDABORT makes an error, or NULL under the caller's options;
        // one of none, money and a float are not.
        const string Rounding = "SELECT PRODUCT(CAST(v AS decimal(3,1))) AS v FROM (VALUES (1.1), (1.1)) AS t (v);";
        Assert.Equal("v: 1.210000", (await Run([], Rounding)).ToString());
        Assert.Equal(8115, (await Run([], "SET NUMERIC_ROUNDABORT ON; " + Rounding)).Error);
        Assert.Equal("v: null", (await Run([], "SET NUMERIC_ROUNDABORT ON; " + OptionsOff + Rounding)).ToString());
        foreach (var (type, value) in new[] { ("decimal(3,0)", "7"), ("money", "1.0001"), ("float", "1.1") })
            Assert.Null((await Run([], $"SET NUMERIC_ROUNDABORT ON; SELECT PRODUCT(CAST(v AS {type})) AS v FROM (VALUES ({value}), ({value})) AS t (v);")).Error);
    }

    [Fact]
    public async Task Product_over_a_window_is_null_over_an_empty_frame_and_refuses_distinct()
    {
        await server.NeedsAsync(ServerFeature.Product);
        Assert.Equal(
            "id,r,e,p: 1,2,null,6;2,6,2,6;3,null,6,null",
            (await Run([], """
                SELECT id, PRODUCT(v) OVER (PARTITION BY g ORDER BY id) AS r, PRODUCT(w) OVER (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING) AS e,
                       PRODUCT(v) OVER (PARTITION BY g) AS p
                FROM (VALUES (1, 1, 2, 2), (2, 1, 3, 3), (3, 2, NULL, 4)) AS t (id, g, v, w) ORDER BY id;
                """)).ToString());

        // Past its type in a frame it is an error, or NULL under the caller's options.
        const string Past = "SELECT PRODUCT(v) OVER (ORDER BY id ROWS UNBOUNDED PRECEDING) AS v FROM (VALUES (1, 2000000000), (2, 2000000000)) AS t (id, v) ORDER BY id;";
        Assert.Equal(8115, (await Run([], Past)).Error);
        Assert.Equal("v: 2000000000;null", (await Run([], OptionsOff + Past)).ToString());
        Assert.Equal(10759, (await Run([], "SELECT PRODUCT(DISTINCT v) OVER () AS v FROM (VALUES (1)) AS t (v);")).Error);
    }

    [Fact]
    public async Task The_approximate_percentiles_are_float_or_their_argument_and_null_over_no_values()
    {
        Assert.Equal(
            "a float, b float, c float, d float, e float, f float",
            await Describe($"SELECT {string.Join(", ", new[] { ("i", "a"), ("d2", "b"), ("m", "c"), ("r", "d"), ("bt", "e"), ("bi", "f") }.Select(c => $"APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY {c.Item1}) AS {c.Item2}"))} FROM {NumbersRow}"));
        Assert.Equal(
            "a tinyint, b smallint, c int, d bigint, e bit, f money, g smallmoney, h float, i real",
            await Describe($"SELECT {string.Join(", ", new[] { ("ti", "a"), ("si", "b"), ("i", "c"), ("bi", "d"), ("bt", "e"), ("m", "f"), ("sm", "g"), ("f", "h"), ("r", "i") }.Select(c => $"APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY {c.Item1}) AS {c.Item2}"))} FROM {NumbersRow}"));

        // NULLs are skipped: NULL over none but NULLs, and over no rows.
        foreach (var function in new[] { "APPROX_PERCENTILE_CONT", "APPROX_PERCENTILE_DISC" })
        {
            var v = $"SELECT {function}(0.5) WITHIN GROUP (ORDER BY v) AS v FROM";
            Assert.Equal("v: 3", (await Run([], $"{v} (VALUES (3), (NULL), (NULL)) AS t (v);")).ToString());
            Assert.Equal("v: null", (await Run([], $"{v} (VALUES (CAST(NULL AS int))) AS t (v);")).ToString());
            Assert.Equal("v: null", (await Run([], $"{v} (VALUES (1)) AS t (v) WHERE v = 0;")).ToString());
            Assert.Equal("v: ", (await Run([], $"{v} (VALUES (1)) AS t (v) WHERE v = 0 GROUP BY v;")).ToString());
            Assert.Equal("v: null;3", (await Run([], $"{v} (VALUES (1, CAST(NULL AS int)), (2, 3)) AS t (g, v) GROUP BY g ORDER BY g;")).ToString());
        }
    }

    [Theory]
    [InlineData("tinyint", "n % 250")]
    [InlineData("smallint", "n % 60000 - 30000")]
    [InlineData("int", "(n % 2 * 2 - 1) * (n * 7 + 1000003 * (n % 13))")]
    [InlineData("bigint", "(n % 2 * 2 - 1) * CAST(n AS bigint) * 900000000001")]
    [InlineData("money", "(n % 2 * 2 - 1) * CAST(n AS money) / 7")]
    [InlineData("smallmoney", "(n % 2 * 2 - 1) * CAST(n AS money) / 70")]
    [InlineData("float", "(n % 2 * 2 - 1) * SQRT(CAST(n AS float)) * 1e9")]
    [InlineData("real", "(n % 2 * 2 - 1) * SQRT(CAST(n AS float)) * 1e9")]
    [InlineData("bit", "n % 2")]
    public async Task Approx_percentile_disc_gives_a_value_of_its_input(string type, string value)
    {
        // Of negatives and positives, in groups of one row, of a few and of more than the server keeps to estimate from, at
        // several percentiles: never a value between two of the group's.
        var outcome = await Run([], $"""
            SET NOCOUNT ON;
            SELECT CASE WHEN n <= 5 THEN n WHEN n <= 100 THEN 6 ELSE 7 END AS g, CAST({value} AS {type}) AS v INTO #v FROM (SELECT CAST(value AS int) AS n FROM GENERATE_SERIES(1, 200000)) AS s;
            WITH p AS (
                SELECT g, APPROX_PERCENTILE_DISC(0) WITHIN GROUP (ORDER BY v) AS a, APPROX_PERCENTILE_DISC(0.013) WITHIN GROUP (ORDER BY v) AS b, APPROX_PERCENTILE_DISC(0.37) WITHIN GROUP (ORDER BY v) AS c,
                       APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v DESC) AS d, APPROX_PERCENTILE_DISC(0.98) WITHIN GROUP (ORDER BY v) AS e, APPROX_PERCENTILE_DISC(1) WITHIN GROUP (ORDER BY v) AS f
                FROM #v GROUP BY g)
            SELECT COUNT(*) AS n, COUNT(i.v) AS found FROM p CROSS APPLY (VALUES (a), (b), (c), (d), (e), (f)) AS u (x) OUTER APPLY (SELECT TOP (1) v FROM #v AS v WHERE v.g = p.g AND v.v = u.x) AS i;
            """);
        Assert.Equal("n,found: 42,42", outcome.ToString());
    }

    [Fact]
    public async Task An_approximate_percentile_of_a_rollup_cube_or_grouping_set_may_be_another_groups_value()
    {
        // Where the server computes one grouping from another's groups, the estimate keeps the values of the groups before: 9's
        // group holds no 7, whether HAVING keeps that group alone or a CASE branch reads it. MIN of the same rows is its own.
        const string Rows = "SELECT v AS a, NULLIF(v, 5) AS b INTO #m FROM (VALUES (5), (7), (9), (10)) AS t (v); ";
        const string Discrete = "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY a)";
        const string Continuous = "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY a)";
        foreach (var grouping in new[] { "ROLLUP(a)", "CUBE(a)", "GROUPING SETS ((a), ())", "a WITH ROLLUP", "a WITH CUBE" })
        {
            Assert.Equal("a,d,c,m: 9,7,7,9", (await Run([], $"{Rows}SELECT a, {Discrete} AS d, {Continuous} AS c, MIN(a) AS m FROM #m GROUP BY {grouping} HAVING a = 9;")).ToString());
            Assert.Equal("a,d: 9,7", (await Run([], $"{Rows}SELECT * FROM (SELECT a, CASE WHEN a = 9 THEN {Discrete} END AS d FROM #m GROUP BY {grouping}) AS q WHERE d IS NOT NULL;")).ToString());

            // So a proof that the key isn't NULL doesn't say what is read of it either: 0 is the NULL group's.
            Assert.Equal(
                "b,d: 7,0;9,0;10,0",
                (await Run([], $"{Rows}SELECT b, APPROX_PERCENTILE_DISC(0) WITHIN GROUP (ORDER BY COALESCE(b, 0)) AS d FROM #m GROUP BY {grouping.Replace("a", "b", StringComparison.Ordinal)} HAVING b IS NOT NULL ORDER BY b;")).ToString());
        }

        // Grouped plainly, sorted or hashed, each group's value is its own, and so is a correlated call's.
        foreach (var option in new[] { "ORDER GROUP", "HASH GROUP" })
            Assert.Equal("a,d: 5,5;7,7;9,9;10,10", (await Run([], $"{Rows}SELECT a, {Discrete} AS d FROM #m GROUP BY a ORDER BY a OPTION ({option});")).ToString());
        Assert.Equal("a,d: 5,5;7,7;9,9;10,10", (await Run([], $"{Rows}SELECT o.a, (SELECT {Discrete} FROM #m AS m WHERE m.a = o.a) AS d FROM #m AS o ORDER BY o.a;")).ToString());

        // A group with a value of its own is never NULL, and one of NULLs alone may be another's value.
        Assert.Equal(
            "nulls,others: 0,1",
            (await Run([], """
                SET NOCOUNT ON;
                SELECT CAST(value % 7 AS int) AS g, CAST(value % 11 AS int) AS h, IIF(value % 5 = 0 OR value % 11 = 3, NULL, CAST(value % 1000 AS int)) AS v INTO #v FROM GENERATE_SERIES(1, 20000);
                SELECT SUM(IIF(d IS NULL AND n > 0, 1, 0)) AS nulls, SIGN(SUM(IIF(d IS NOT NULL AND n = 0, 1, 0))) AS others
                FROM (SELECT COUNT(v) AS n, APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v) AS d FROM #v GROUP BY CUBE(g, h)) AS q;
                """)).ToString());
    }

    [Fact]
    public async Task The_approximate_percentiles_differ_between_computations_and_a_query_computes_each_once()
    {
        // The estimate is made from rows kept at random, so two statements over the same rows may differ; the sample is large
        // enough here that ten runs alike would be a change in the server.
        foreach (var call in new[] { "APPROX_PERCENTILE_CONT(0.37) WITHIN GROUP (ORDER BY v)", "APPROX_PERCENTILE_DISC(0.37) WITHIN GROUP (ORDER BY v)" })
        {
            var runs = await Run([], $"""
                SET NOCOUNT ON;
                SELECT CAST(CAST(value AS bigint) * 7919 % 1000003 AS int) AS v INTO #v FROM GENERATE_SERIES(1, 200000);
                DECLARE @r TABLE (v float); DECLARE @n int = 0;
                WHILE @n < 10 BEGIN INSERT @r SELECT {call} FROM #v OPTION (MAXDOP 1); SET @n += 1; END;
                SELECT IIF(COUNT(DISTINCT v) > 1, 'differ', 'alike') AS runs, SUM(IIF(v IS NULL, 1, 0)) AS nulls FROM @r;
                """);
            Assert.Equal("runs,nulls: differ,0", runs.ToString());

            // Written twice in one query it is one computation: the two agree in every group, as the plan's one aggregate says.
            Assert.Equal(
                "n,apart: 40,0",
                (await Run([], $"""
                    SET NOCOUNT ON;
                    SELECT CAST(CAST(value AS bigint) * 7919 % 1000003 AS int) AS v, CAST(value % 40 AS int) AS g INTO #v FROM GENERATE_SERIES(1, 200000);
                    SELECT COUNT(*) AS n, SUM(CASE WHEN a = b AND c = a THEN 0 ELSE 1 END) AS apart
                    FROM (SELECT {call} AS a, {call} AS b, COALESCE({call}, 0) AS c FROM #v GROUP BY g HAVING {call} IS NOT NULL) AS q;
                    """)).ToString());
        }
    }

    [Fact]
    public async Task Product_and_the_approximate_percentiles_refuse_what_they_cannot_read()
    {
        await server.RequireAsync();
        foreach (var column in new[] { "bt", "s", "da" })
            Assert.Equal(server.Refusal(ServerFeature.Product, 8117), (await Run([], $"SELECT PRODUCT({column}) AS v FROM {NumbersRow};")).Error);
        foreach (var call in new[] { "PRODUCT(NULL)", "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY s)", "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY da)",
            "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY s)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY da)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY d2)",
            "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY 1)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY i, id)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY i) OVER ()" })
        {
            Assert.NotNull((await Run([], $"SELECT {call} AS v FROM {NumbersRow};")).Error);
        }

        // A percentile that is NULL or outside 0 to 1 is an error, not NULL, under the caller's options too.
        foreach (var p in new[] { "NULL", "1.5", "-0.1" })
        {
            Assert.Equal(8727, (await Run([], $"SELECT APPROX_PERCENTILE_CONT({p}) WITHIN GROUP (ORDER BY i) AS v FROM {NumbersRow};")).Error);
            Assert.Equal(8727, (await Run([], $"{OptionsOff}SELECT APPROX_PERCENTILE_DISC({p}) WITHIN GROUP (ORDER BY i) AS v FROM {NumbersRow};")).Error);
        }
    }

    [Fact]
    public async Task Product_is_there_at_every_compatibility_level_and_the_approximate_percentiles_from_110()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);

            // A connection of its own for each level: a batch that changes the level goes on being read at the old one.
            await using var connection = await scratch.OpenAsync(token);
            await using var command = connection.CreateCommand();
            if (server.Has(ServerFeature.Product))
            {
                command.CommandText = "SELECT STRING_AGG(system_type_name, ', ') FROM sys.dm_exec_describe_first_result_set(N'SELECT PRODUCT(v) AS a, PRODUCT(v) OVER () AS b FROM (VALUES (CAST(1 AS decimal(5,1)))) AS t (v) GROUP BY v', NULL, 0);";
                Assert.Equal((level, "decimal(38,6), decimal(38,6)"), (level, (string?)await command.ExecuteScalarAsync(token)));
            }

            // At 100 the two percentiles are refused (10762), as TRY_CONVERT and PERCENTILE_CONT are, so no procedure there holds one.
            command.CommandText = """
                SELECT STRING_AGG(COALESCE(system_type_name, CAST(error_number AS varchar(10))), ', ') FROM sys.dm_exec_describe_first_result_set(N'
                SELECT APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY v) AS a, APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v) AS b FROM (VALUES (1)) AS t (v)', NULL, 0);
                """;
            Assert.Equal((level, level == 100 ? "10762, 11501" : "float, int"), (level, (string?)await command.ExecuteScalarAsync(token)));
        }
    }
}
