using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// FORMAT, RAND, CHECKSUM, BINARY_CHECKSUM and ISNUMERIC: their types, when each is NULL, the values each gives and the arguments
// each refuses when the procedure is created. docs/built-in-functions.md, "Formatting, checksums and tests", and for RAND Inference's README.md,
// "Numeric functions", give the rules these rest on.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Format_is_nvarchar_4000_of_a_number_or_a_date_and_null_for_a_null_value_or_a_format_it_cannot_apply()
    {
        // nvarchar(4000) in the database's collation, whatever it formats, whatever the format or culture is.
        Assert.Equal(
            "a nvarchar(4000), b nvarchar(4000), c nvarchar(4000), d nvarchar(4000), e nvarchar(4000), f nvarchar(4000), g nvarchar(4000), "
            + "h nvarchar(4000), k nvarchar(4000), l nvarchar(4000), m nvarchar(4000), n nvarchar(4000)",
            await Describe($"""
                SELECT FORMAT(i, 'N') AS a, FORMAT(f, N'N', 'de-de') AS b, FORMAT(d, 'C') AS c, FORMAT(m, vm) AS d, FORMAT(da, nm) AS e,
                       FORMAT(dt, 'd', nm) AS f, FORMAT(d2, 'yyyy') AS g, FORMAT(tm, N'hh') AS h, FORMAT(dto, 'o') AS k, FORMAT(ti, c) AS l,
                       FORMAT(r, nc, s) AS m, FORMAT(sm, 'x') AS n
                FROM {Row}
                """));
        Assert.Equal(
            "a nvarchar(4000), b nvarchar(4000), c nvarchar(4000)",
            await Describe($"SELECT FORMAT(sdt, 'd') AS a, FORMAT(bi, 'N') AS b, FORMAT(CAST(1 AS smallint), 'N') AS c FROM {Row}"));

        // NULL for a NULL value and for a format it can't apply; a NULL format is the default one, and an empty one too.
        Assert.Equal(
            "a,b,c,d,e,f: null,1,null,1,{1},2026-01",
            (await Run([], """
                DECLARE @n int = NULL, @f nvarchar(10) = NULL;
                SELECT FORMAT(@n, 'N') AS a, FORMAT(1, @f) AS b, FORMAT(CAST('2026-01-01' AS date), 'Q') AS c, FORMAT(1, '') AS d,
                       FORMAT(CAST(1 AS float), '{0}') AS e, FORMAT(CAST('2026-01-01' AS date), 'yyyy-MM') AS f;
                """)).ToString());

        // A culture it doesn't know, a NULL one and an empty one are errors (9818), not NULL.
        Assert.Equal(9818, (await Run([], "SELECT FORMAT(1, 'N', 'not a culture!') AS a;")).Error);
        Assert.Equal(9818, (await Run([], "DECLARE @c nvarchar(10) = NULL; SELECT FORMAT(1, 'N', @c) AS a;")).Error);
        Assert.Equal(9818, (await Run([], "SELECT FORMAT(1, 'N', '') AS a;")).Error);

        // 4000 characters at most; past them it is an error (8152) under the caller's options too, never cut short or NULL.
        Assert.Equal("a: 4000", (await Run([], "SELECT LEN(FORMAT(1, REPLICATE(CAST(N'x' AS nvarchar(max)), 4000))) AS a;")).ToString());
        Assert.Equal(8152, (await Run([], "SELECT FORMAT(1, REPLICATE(CAST(N'x' AS nvarchar(max)), 4001)) AS a;")).Error);
        Assert.Equal(8152, (await Run([], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT FORMAT(1, REPLICATE(CAST(N'x' AS nvarchar(max)), 4001)) AS a;")).Error);
    }

    [Fact]
    public async Task Format_refuses_a_value_that_is_not_a_number_or_a_date_and_a_format_or_culture_that_is_not_a_string()
    {
        // When the procedure is created (8116): a value of a string, bit, binary, uniqueidentifier, xml, json or sql_variant type,
        // or the NULL literal; a format or a culture that isn't a string, or is the NULL literal.
        string[] setup = ["CREATE TABLE dbo.obs_format (id int NOT NULL PRIMARY KEY, s varchar(10) NOT NULL, bt bit NOT NULL, b varbinary(4) NOT NULL, u uniqueidentifier NOT NULL, x xml NULL, sv sql_variant NULL);"];
        foreach (var refused in new[]
        {
            "FORMAT(s, 'x')", "FORMAT(bt, 'x')", "FORMAT(b, 'x')", "FORMAT(u, 'x')", "FORMAT(x, 'x')", "FORMAT(sv, 'x')",
            "FORMAT(NULL, 'x')", "FORMAT(id, NULL)", "FORMAT(id, id)", "FORMAT(id, b)", "FORMAT(id, 'N', id)",
        })
        {
            Assert.Equal((refused, 8116), (refused, (await Run(setup, $"SELECT {refused} AS a FROM dbo.obs_format;")).Error));
        }

        Assert.Equal(server.Refusal(ServerFeature.JsonType, 8116), (await Run([], "CREATE TABLE #typed (id int NOT NULL, j json NULL, t text NULL); SELECT FORMAT(j, 'x') AS a FROM #typed;")).Error);
    }

    [Fact]
    public async Task Rand_is_a_float_null_only_for_a_null_seed_or_one_that_overflows_int()
    {
        // float, with or without a seed, of any type that converts to int implicitly.
        Assert.Equal(
            "a float, b float, c float, d float, e float, f float, g float, h float",
            await Describe($"SELECT RAND() AS a, RAND(1) AS b, RAND(i) AS c, RAND(NULL) AS d, RAND(bi) AS e, RAND(d) AS f, RAND(s) AS g, RAND(bt) AS h FROM {Row}"));

        // NULL for a NULL seed, a variable's or the literal; a seed with places is cut to its integer.
        Assert.Equal(
            "a,b,c,d: null,null,1,0",
            (await Run([], "DECLARE @n int = NULL; SELECT RAND(@n) AS a, RAND(NULL) AS b, IIF(RAND(1.5) = RAND(1), 1, 0) AS c, IIF(RAND() IS NULL, 1, 0) AS d;")).ToString());

        // A seed past int is an error by default (8115), and NULL under the caller's options, a string's too.
        Assert.Equal(8115, (await Run([], "SELECT RAND(CAST(2147483648 AS bigint)) AS a;")).Error);
        Assert.Equal(
            "a,b,c,d: null,null,null,0",
            (await Run([], "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT RAND(CAST(2147483648 AS bigint)) AS a, RAND(CAST(1e20 AS float)) AS b, RAND(CAST('99999999999' AS varchar(20))) AS c, IIF(RAND(CAST(2147483647 AS bigint)) IS NULL, 1, 0) AS d;")).ToString());

        // A seed that doesn't convert to int implicitly is refused when the procedure is created (206).
        Assert.Equal(206, (await Run([], $"SELECT RAND(da) AS a FROM {Row};")).Error);

        // From 0 and below 1 over many rows, which no claim rests on: a float's facts can't hold "below 1" exactly.
        Assert.Equal(
            "least,greatest: 1,1",
            (await Run([], "SELECT IIF(MIN(r) >= 0, 1, 0) AS least, IIF(MAX(r) < 1, 1, 0) AS greatest FROM (SELECT RAND(CAST(n.value AS int)) AS r FROM GENERATE_SERIES(-100000, 100000) AS n) AS x;")).ToString());
    }

    [Fact]
    public async Task Rand_is_computed_once_for_each_call_in_a_query_not_for_each_row()
    {
        // Every row has the same value, read through a derived table and a filter too, so the server never computes it again
        // between a filter and the select list (Inference's README.md, "CLR functions", says which calls it does).
        Assert.Equal(
            "values: 1 | values: 1",
            (await Run([Rows], """
                SELECT COUNT(DISTINCT r) AS [values] FROM (SELECT RAND() AS r FROM dbo.obs_w AS a CROSS JOIN dbo.obs_w AS b) AS x;
                SELECT COUNT(DISTINCT r) AS [values] FROM (SELECT RAND() AS r FROM dbo.obs_w) AS x WHERE r IS NOT NULL AND r < 2;
                """)).ToString());
    }

    [Fact]
    public async Task Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls()
    {
        // int, of one argument, several or every column (*).
        string[] setup = ["CREATE TABLE dbo.obs_sum (id int NOT NULL PRIMARY KEY, s varchar(10) NULL, x xml NULL);"];
        Assert.Equal(
            "a int, b int, c int, d int, e int, f int, g int",
            await Describe(
                "SELECT CHECKSUM(id) AS a, CHECKSUM(id, s) AS b, BINARY_CHECKSUM(s) AS c, BINARY_CHECKSUM(*) AS d, BINARY_CHECKSUM(x, id) AS e, CHECKSUM(CAST(NULL AS int)) AS f, BINARY_CHECKSUM(id, NULL) AS g FROM dbo.obs_sum",
                setup));
        Assert.Equal("a int", await Describe($"SELECT CHECKSUM(*) AS a FROM {Row}"));

        // Never NULL: NULL arguments give a value.
        Assert.Equal(
            "a,b,c,d,e: 2147483647,-2147483640,2147483647,-2147483640,2147483647",
            (await Run([], """
                DECLARE @n int = NULL, @s varchar(10) = NULL, @x xml = NULL;
                SELECT CHECKSUM(@n) AS a, CHECKSUM(@n, @s) AS b, BINARY_CHECKSUM(@n) AS c, BINARY_CHECKSUM(@n, @s) AS d, BINARY_CHECKSUM(@x, @n) AS e;
                """)).ToString());

        // CHECKSUM refuses xml, json, text, ntext, image, a spatial or vector type and the NULL literal (8116), CHECKSUM(*) of a
        // table holding one too; BINARY_CHECKSUM skips them, and is refused only when it is given nothing else (8184).
        string[] types = ["CREATE TABLE dbo.obs_sum (id int NOT NULL PRIMARY KEY, x xml NULL, t text NULL, nt ntext NULL, im image NULL, g geography NULL);"];
        foreach (var refused in new[] { "CHECKSUM(x)", "CHECKSUM(t)", "CHECKSUM(nt)", "CHECKSUM(im)", "CHECKSUM(g)", "CHECKSUM(NULL)", "CHECKSUM(id, NULL)", "CHECKSUM(*)" })
            Assert.Equal((refused, 8116), (refused, (await Run(types, $"SELECT {refused} AS a FROM dbo.obs_sum;")).Error));
        foreach (var refused in new[] { "BINARY_CHECKSUM(x)", "BINARY_CHECKSUM(x, t)", "BINARY_CHECKSUM(nt, im)", "BINARY_CHECKSUM(NULL)" })
            Assert.Equal((refused, 8184), (refused, (await Run(types, $"SELECT {refused} AS a FROM dbo.obs_sum;")).Error));
        Assert.Null((await Run(types, "SELECT BINARY_CHECKSUM(*) AS a, BINARY_CHECKSUM(x, t, id) AS b FROM dbo.obs_sum;")).Error);

        // The types json and vector alike.
        Assert.Equal(server.Refusal(ServerFeature.JsonType, 8116), (await Run([], "CREATE TABLE #typed (id int NOT NULL, j json NULL, t text NULL); SELECT CHECKSUM(j) AS a FROM #typed;")).Error);
        Assert.Equal(server.Refusal(ServerFeature.JsonType, 8184), (await Run([], "CREATE TABLE #typed (id int NOT NULL, j json NULL, t text NULL); SELECT BINARY_CHECKSUM(j, t) AS a FROM #typed;")).Error);
        if (server.Has(ServerFeature.JsonType))
        {
            string[] typed = ["CREATE TABLE dbo.obs_sum_json (id int NOT NULL PRIMARY KEY, x xml NULL, j json NULL);"];
            Assert.Equal(8116, (await Run(typed, "SELECT CHECKSUM(CAST('[1]' AS vector(1))) AS a FROM dbo.obs_sum_json;")).Error);
            Assert.Null((await Run(typed, "SELECT BINARY_CHECKSUM(*) AS a, BINARY_CHECKSUM(x, j, id) AS b FROM dbo.obs_sum_json;")).Error);
        }
    }

    [Fact]
    public async Task Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null()
    {
        Assert.Equal(
            "a int, b int, c int, d int, e int, f int, g int, h int, k int",
            await Describe($"SELECT ISNUMERIC(s) AS a, ISNUMERIC(NULL) AS b, ISNUMERIC(i) AS c, ISNUMERIC(vm) AS d, ISNUMERIC(m) AS e, ISNUMERIC(bt) AS f, ISNUMERIC(dt) AS g, ISNUMERIC(sdt) AS h, ISNUMERIC(nc) AS k FROM {Row}"));
        Assert.Equal(
            "a,b,c,d,e,f,g,h,k,l,m: 0,0,1,1,1,1,0,1,0,0,1",
            (await Run([], """
                DECLARE @s varchar(10) = NULL;
                SELECT ISNUMERIC(@s) AS a, ISNUMERIC(NULL) AS b, ISNUMERIC('1') AS c, ISNUMERIC('$') AS d, ISNUMERIC('1e5') AS e, ISNUMERIC(1) AS f,
                       ISNUMERIC(0x1) AS g, ISNUMERIC(CAST(1 AS bit)) AS h, ISNUMERIC(NEWID()) AS k, ISNUMERIC(N'') AS l, ISNUMERIC(CAST(1.5 AS float)) AS m;
                """)).ToString());

        // Refused when the procedure is created (8116): date, time, datetime2, datetimeoffset, xml, json, sql_variant and text.
        string[] setup = ["CREATE TABLE dbo.obs_numeric (id int NOT NULL PRIMARY KEY, x xml NULL, sv sql_variant NULL, t text NULL);"];
        foreach (var refused in new[] { "ISNUMERIC(CAST(GETDATE() AS date))", "ISNUMERIC(CAST(GETDATE() AS time))", "ISNUMERIC(SYSDATETIME())", "ISNUMERIC(SYSDATETIMEOFFSET())", "ISNUMERIC(x)", "ISNUMERIC(sv)", "ISNUMERIC(t)" })
            Assert.Equal((refused, 8116), (refused, (await Run(setup, $"SELECT {refused} AS a FROM dbo.obs_numeric;")).Error));
        Assert.Equal(server.Refusal(ServerFeature.JsonType, 8116), (await Run([], "CREATE TABLE #typed (id int NOT NULL, j json NULL, t text NULL); SELECT ISNUMERIC(j) AS a FROM #typed;")).Error);
    }

    [Fact]
    public async Task Format_rand_checksum_binary_checksum_and_isnumeric_are_there_at_every_compatibility_level()
    {
        // From 100 to 170, in a query and in a procedure that runs one. A test can't change the shared database's level inside its
        // transaction, so this uses its own.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        const string Calls = "FORMAT(1, 'N') AS a, RAND() AS b, CHECKSUM(1) AS c, BINARY_CHECKSUM(1) AS d, ISNUMERIC('1') AS e";
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.obs_level AS SELECT {Calls};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, $"SELECT {Calls};", token)} {await Outcome(scratch, "EXEC dbo.obs_level;", token)}");
        }

        Assert.Equal(server.Levels(100, 130, 160, 170).Select(level => $"{level}: ok ok"), outcomes);
    }
}
