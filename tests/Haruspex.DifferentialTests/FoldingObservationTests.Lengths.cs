using System.Globalization;
namespace Haruspex.DifferentialTests;

/// <summary>
/// A string function's length the server folds when it derives the type. Folded, the length sets the type as a literal does; never
/// folded, the type is 8000 bytes, or the string's own. A length haruspex can't place gives an unknown, since a width too large is
/// no safe answer: ISNULL cuts to the server's (Haruspex.SqlServer.Inference's README.md, "What the server folds").
/// </summary>
public partial class FoldingObservationTests
{
    /// <summary>The types of <c>REPLICATE('abc', n)</c> and <c>LEFT(k.kind_name, n)</c>, a <c>varchar(20)</c>, for each length.</summary>
    private async Task<string[]> Lengths(params string[] lengths)
    {
        var types = await FoldedTypes(Kinds, [.. lengths.SelectMany(n => new[] { $"REPLICATE('abc', {n})", $"LEFT(k.serial, {n})" })]);
        return [.. types.Chunk(2).Zip(lengths, (t, n) => $"{n}: {Width(t[0])}, {Width(t[1])}")];
    }

    /// <summary>The type without whether it may be NULL.</summary>
    private static string Width(string type) => type.Replace(" not null", "", StringComparison.Ordinal).Replace(" null", "", StringComparison.Ordinal);

    [Fact]
    public async Task A_length_that_reads_a_column_a_variable_or_a_subquery_is_never_folded_unless_a_constant_decides_past_it()
    {
        string[] never =
        [
            "k.id", "k.id * 0 + 2", "k.id % 1", "k.id + NULL", "-k.id + 5", "@n", "@n + 1", "@n - 1 + 2", "LEN(@s)", "LEN(@s) - 1", "LEN(k.serial) - 1",
            "10 - LEN(k.kind_name)", "DATALENGTH(k.serial) / 2", "CHARINDEX('-', k.serial) - 1", "CHARINDEX('x', @s) + 1", "PATINDEX('%x%', k.serial)",
            "ABS(k.id)", "DATEPART(month, k.at)", "CAST(k.id AS int)", "CONVERT(int, @n)", "TRY_CAST(k.serial AS int)", "(SELECT 2)",
            "(SELECT MAX(t.id) FROM k2.tag AS t)", "ISNULL(k.id, 2)", "ISNULL(NULLIF(CHARINDEX('x', @s), 0) - 1, LEN(@s))", "NULLIF(k.id, 0)", "COALESCE(k.id, 2)",
            "CASE WHEN k.id > 0 THEN 2 ELSE 2 END", "IIF(k.id IS NULL, 5, 2)", "IIF(@n = 1, 2, 3)", "IIF(LEN(@s) > 5, 5, LEN(@s))",
            "CASE WHEN CHARINDEX('x', k.serial) > 0 THEN CHARINDEX('x', k.serial) - 1 ELSE LEN(k.serial) END", "ROW_NUMBER() OVER (ORDER BY k.id) * 0",
        ];

        Assert.Equal(never.Select(n => $"{n}: varchar(8000), varchar(20)"), await Lengths(never));
    }

    [Fact]
    public async Task A_length_a_constant_decides_may_be_folded_though_it_reads_a_column_and_which_constants_fold_follows_no_simple_rule()
    {
        // The answers of two columns: 'abc' twice and two characters where it folds to 2, 8000 bytes and the string's own where it doesn't.
        string[] folded =
        [
            "1 + 1", "3 - 1", "2 * 1", "7 / 3", "5 % 3", "6 & 3", "~(-3)", "CAST('2' AS int)", "ABS(-2)", "LEN('ab')", "DATEPART(day, '20200102')",
            "IIF(1 = 1, 2, k.id)", "CASE WHEN k.id = NULL THEN k.id ELSE 2 END", "COALESCE(2, k.id)", "COALESCE(NULL, 2)", "@@DATEFIRST * 0 + 2",
        ];
        Assert.Equal(folded.Select(n => $"{n}: varchar(6), varchar(2)"), await Lengths(folded));

        string[] not =
        [
            "CONVERT(tinyint, 2)", "CAST(2 AS bigint)", "ISNULL(2, 5)", "NULLIF(2, 5)", "CHOOSE(1, 2, 5)", "@@NESTLEVEL * 0 + 2", "@@SPID * 0 + 2",
            "@@TRANCOUNT * 0 + 2", "DATEPART(year, GETDATE()) * 0 + 2", "LEN(DB_NAME()) * 0 + 2",
        ];
        Assert.Equal(not.Select(n => $"{n}: varchar(8000), varchar(20)"), await Lengths(not));
    }

    [Fact]
    public async Task Isnull_cuts_to_the_length_a_folded_sum_gives_and_a_number_too_long_for_it_is_an_error_or_null()
    {
        // The IIF takes the literal and drops REPLICATE, whose width it still has: ISNULL's second argument is cut to it.
        Assert.Equal(
            ["o", "o", "o", "a", "error 8115", "NULL"],
            await Everywhere(Scalar,
            [
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), REPLICATE(N'', 0 - 1)), 'order') AS v{0}",
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), STUFF(N'a', 1, 1 + 0, N'x')), 'order') AS v{0}",
                "SELECT ISNULL(IIF(1 = 1, NULLIF('a', 'a'), LEFT(k.note, IIF(1 = 1, 1, k.id))), 'order') AS v FROM k2.kind AS k{0}",
                "SELECT ISNULL(SPACE(0 - 1), 'abcdef') AS v{0}",
                "SELECT ISNULL(SPACE(0 - 1), 12.5) AS v{0}",
                "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT ISNULL(SPACE(0 - 1), 12.5) AS v{0}",
            ]));
    }

    [Fact]
    public async Task Every_function_that_takes_a_length_takes_a_folded_ones_width()
    {
        Assert.Equal(
            [
                "varchar(6) null", "varchar(5) null", "varchar(1) null", "varchar(18) null", "varchar(18) null", "varchar(6) null",
                "varchar(3) null", "varchar(3) null", "varchar(3) null", "varbinary(3) null",
            ],
            await FoldedTypes(Kinds,
                "REPLICATE(k.serial, 0 + 0) + REPLICATE(NULLIF('ab', 'a'), 1 + 1)", "SPACE(2 + 3)", "SPACE(0 % 9)", "STUFF(k.serial, 1, 1 + 2, 'x')", "STUFF(k.serial, 2 - 1, 3, 'x')",
                "STR(1.5, 3 + 3)", "LEFT(k.serial, 1 + 2)", "RIGHT(k.serial, 1 + 2)", "SUBSTRING(k.serial, 1, 1 + 2)", "SUBSTRING(k.tag, 1, 1 + 2)"));
    }

    [Fact]
    public async Task A_max_string_stays_max_whatever_its_length_folds_to()
    {
        string[] max =
        [
            "REPLICATE(CAST(k.serial AS varchar(max)), 0 % 5)", "REPLICATE(CAST(k.serial AS varchar(max)), 1 + 1)", "STUFF(CAST(k.serial AS varchar(max)), 0 % 5, 1, 'x')",
            "STUFF(k.serial, 1 + 0, 1, CAST('x' AS varchar(max)))", "LEFT(CAST(k.serial AS varchar(max)), 1 + 1)", "RIGHT(CAST(k.serial AS varchar(max)), 1 + 1)",
            "SUBSTRING(CAST(k.serial AS varchar(max)), 1, 1 + 1)",
        ];
        Assert.All(await FoldedTypes(Kinds, max), t => Assert.Equal("varchar(max)", Width(t)));
    }

    [Fact]
    public async Task A_scalar_function_the_server_inlines_is_folded_from_level_150_where_its_one_return_is()
    {
        // dbo.f(@x int, @y int = 2) with each body, called as given; two is RETURN 2 and same is RETURN @x.
        (string Options, string Body, string Call)[] folded =
        [
            ("", "RETURN 2;", "dbo.f(@n, 2)"), ("", "RETURN 2;", "dbo.f(k.id, 2)"), ("", "RETURN (2);", "dbo.f(@n, 2)"), ("", "RETURN 1 + 1;", "dbo.f(@n, 2)"),
            ("", "BEGIN RETURN 2; END", "dbo.f(@n, 2)"), ("", "DECLARE @z int; RETURN 2;", "dbo.f(@n, 2)"), ("", "RETURN IIF(1 = 1, 2, @x);", "dbo.f(@n, 2)"),
            ("", "RETURN IIF(1 = 1, @y, @x);", "dbo.f(@n, 2)"), ("", "RETURN COALESCE(NULL, 2, @x);", "dbo.f(@n, 2)"), ("", "RETURN LEN('ab');", "dbo.f(@n, 2)"),
            ("", "RETURN @y;", "dbo.f(@n, 2)"), ("", "RETURN @y;", "dbo.f(@n, 1 + 1)"), ("", "RETURN @x;", "dbo.f(dbo.two(@n), @n)"),
            ("", "RETURN 1;", "dbo.f(@n, 2) + 1"), ("", "RETURN 2;", "ABS(dbo.f(@n, 2))"), ("", "RETURN 2;", "dbo.same(dbo.f(@n, 2))"),
            ("WITH SCHEMABINDING", "RETURN 2;", "dbo.f(@n, 2)"), ("WITH INLINE = ON", "RETURN 2;", "dbo.f(@n, 2)"), ("WITH EXECUTE AS CALLER", "RETURN 2;", "dbo.f(@n, 2)"),
            ("", "RETURN +@y;", "dbo.f(@n, 2)"), ("", "RETURN CAST(@y AS int);", "dbo.f(@n, 2)"),
            ("", "RETURN CONVERT(int, @y);", "dbo.f(@n, 2)"), ("", "RETURN TRY_CAST(@y AS int);", "dbo.f(@n, 2)"),
            ("", "RETURN TRY_CONVERT(int, @y);", "dbo.f(@n, 2)"), ("", "RETURN NULLIF(@y, NULL);", "dbo.f(@n, 2)"),
            ("", "RETURN CAST(+NULLIF(@y, NULL) AS int);", "dbo.f(@n, 2)"), ("", "DECLARE @z int; RETURN COALESCE(@z, 2);", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int; RETURN IIF(@z IS NULL, 2, 3);", "dbo.f(@n, 2)"), ("", "DECLARE @z int, @w int; RETURN COALESCE(@z, @w, @y);", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int; RETURN NULLIF(@y, @z);", "dbo.f(@n, 2)"), ("", "DECLARE @z int; RETURN CASE WHEN @x = @z THEN 3 ELSE 2 END;", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int; RETURN CASE WHEN @x > 0 OR @z IS NULL THEN 2 ELSE 3 END;", "dbo.f(@n, 2)"), ("", "BEGIN DECLARE @z int; END BEGIN RETURN 2; END", "dbo.f(@n, 2)"),
            ("", "DECLARE @c CURSOR; RETURN 2;", "dbo.f(@n, 2)"),
        ];
        (string Options, string Body, string Call)[] never =
        [
            ("", "RETURN @x;", "dbo.f(@n, 2)"), ("", "RETURN @x;", "dbo.f(k.id, 2)"), ("", "RETURN @y;", "dbo.f(@n, DEFAULT)"), ("", "RETURN @x * 0 + 2;", "dbo.f(@n, 2)"),
            ("", "RETURN @y * 1;", "dbo.f(@n, 2)"), ("", "RETURN COALESCE(@y, @x);", "dbo.f(@n, 2)"), ("", "RETURN ISNULL(@y, @x);", "dbo.f(@n, 2)"),
            ("", "RETURN CASE WHEN @y = 2 THEN 2 ELSE @x END;", "dbo.f(@n, 2)"), ("", "RETURN CASE WHEN @x > 0 THEN 2 ELSE 2 END;", "dbo.f(@n, 2)"),
            ("", "RETURN CASE WHEN EXISTS (SELECT 1 FROM k2.kind AS t WHERE t.id = @x) THEN 2 ELSE 2 END;", "dbo.f(@n, 2)"), ("", "RETURN (SELECT 2);", "dbo.f(@n, 2)"),
            ("", "RETURN (SELECT MAX(t.id) + 1 FROM k2.kind AS t);", "dbo.f(@n, 2)"), ("", "DECLARE @z int = 2; RETURN @z;", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int; SELECT @z = 2; RETURN @z;", "dbo.f(@n, 2)"), ("", "SET @x = 2; RETURN 2;", "dbo.f(@n, 2)"), ("", "IF @x > 0 RETURN 2; RETURN 2;", "dbo.f(@n, 2)"),
            ("", "IF 1 = 1 RETURN 2; RETURN 3;", "dbo.f(@n, 2)"), ("", "RETURN 2; RETURN 3;", "dbo.f(@n, 2)"), ("", "RETURN dbo.two(@x);", "dbo.f(@n, 2)"),
            ("", "RETURN 2;", "dbo.f(@n, 2) + @n"), ("WITH INLINE = OFF", "RETURN 2;", "dbo.f(@n, 2)"), ("WITH RETURNS NULL ON NULL INPUT", "RETURN 2;", "dbo.f(@n, 2)"),
            ("", "RETURN -@y;", "dbo.f(@n, 2)"), ("", "RETURN ISNULL(NULL, @y);", "dbo.f(@n, 2)"),
            ("", "RETURN CASE WHEN @x > @y THEN 2 ELSE 2 END;", "dbo.f(@n, 2)"), ("", "DECLARE @z int; RETURN ISNULL(@z, 2);", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int = 2; RETURN 2;", "dbo.f(@n, 2)"), ("", "DECLARE @z int = NULL; RETURN @z;", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int, @w int = 1; RETURN 2;", "dbo.f(@n, 2)"), ("", "DECLARE @z int; SET @z = NULL; RETURN @z;", "dbo.f(@n, 2)"),
            ("", "IF @x > 0 SET @x = 1; RETURN 2;", "dbo.f(@n, 2)"), ("", "IF 1 = 1 SET @x = 1; RETURN 2;", "dbo.f(@n, 2)"),
            ("", "WHILE @x > 9 SET @x = 1; RETURN 2;", "dbo.f(@n, 2)"), ("", "DECLARE @t TABLE (a int); RETURN 2;", "dbo.f(@n, 2)"),
            ("", "a: RETURN 2;", "dbo.f(@n, 2)"), ("", "RETURN dbo.two(2);", "dbo.f(@n, 2)"),
            ("", "RETURN dbo.same(@y);", "dbo.f(@n, 2)"), ("", "RETURN IIF(1 = 1, dbo.two(@x), 3);", "dbo.f(@n, 2)"),
            ("", "RETURN COALESCE(NULL, dbo.two(@x));", "dbo.f(@n, 2)"), ("", "RETURN CASE WHEN dbo.two(@x) = 2 THEN 2 ELSE 3 END;", "dbo.f(@n, 2)"),
            ("", "DECLARE @z int; RETURN COALESCE(@z, dbo.two(@x));", "dbo.f(@n, 2)"),
        ];
        Assert.All(await InlinedWidths(folded), w => Assert.Equal(Here("20 @ 130, 140; 2 @ 150, 160, 170")[0], w));
        Assert.All(await InlinedWidths(never), w => Assert.Equal("20", w));

        // A variable never set is NULL, which LEFT takes as one character.
        Assert.Equal(Here("20 @ 130, 140; 1 @ 150, 160, 170", "20 @ 130, 140; 1 @ 150, 160, 170"), await InlinedWidths([("", "DECLARE @z int; RETURN @z;", "dbo.f(@n, 2)"), ("", "DECLARE @z int; RETURN @z + 1;", "dbo.f(@n, 2)")]));
    }

    [Fact]
    public async Task A_scalar_function_that_compares_with_the_time_is_never_folded()
    {
        string[] times = ["GETDATE()", "GETUTCDATE()", "SYSDATETIME()", "SYSUTCDATETIME()", "SYSDATETIMEOFFSET()", "CURRENT_TIMESTAMP", "CAST(GETDATE() AS date)", "CONVERT(date, GETDATE())"];
        Assert.All(
            await InlinedWidths([.. times.Select(t => ("", $"RETURN CASE WHEN DATEADD(day, @x, 0) < {t} THEN 2 ELSE 2 END;", "dbo.f(@n, 2)")), ("", "RETURN CASE WHEN DATEADD(day, @x, 0) BETWEEN '20200101' AND GETDATE() THEN 2 ELSE 2 END;", "dbo.f(@n, 2)")]),
            w => Assert.Equal("20", w));

        // Unless a constant decides past it.
        Assert.All(
            await InlinedWidths([("", "RETURN CASE WHEN DATEADD(day, @x, 0) < GETDATE() OR 1 = 1 THEN 2 ELSE 3 END;", "dbo.f(@n, 2)"), ("", "RETURN IIF(1 = 1, 2, CASE WHEN DATEADD(day, @x, 0) < GETDATE() THEN 1 ELSE 0 END);", "dbo.f(@n, 2)")]),
            w => Assert.Equal(Here("20 @ 130, 140; 2 @ 150, 160, 170")[0], w));
    }

    [Fact]
    public async Task A_level_hint_inlines_a_scalar_function_below_level_150()
    {
        (string, string, string)[] two = [("", "RETURN 2;", "dbo.f(@n, 2)")];
        // cspell:disable (the hint's name)
        Assert.Equal(["2"], await InlinedWidths(two, " OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_160'))"));
        Assert.Equal(["20"], await InlinedWidths(two, " OPTION (USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_140'))"));
        // cspell:enable
    }

    [Fact]
    public async Task A_scalar_function_called_with_its_databases_name_is_folded_too()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END", token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.site (id int NOT NULL, shape geometry NOT NULL); INSERT dbo.site VALUES (1, geometry::Point(0, 0, 0));", token);
        await using var function = Command(connection, "EXEC sp_executesql @q;", $"SELECT ISNULL(IIF([{connection.Database}].dbo.two(s.id) = 2, NULLIF('a', 'a'), 'crate'), 'order') FROM dbo.site AS s;");
        Assert.Equal("o", await function.ExecuteScalarAsync(token));

        // A column's method, written alike, isn't.
        await using var method = Command(connection, "EXEC sp_executesql @q;", "SELECT ISNULL(IIF(s.shape.STDistance(s.shape) = 0, NULLIF('a', 'a'), 'crate'), 'order') FROM dbo.site AS s;");
        Assert.Equal("order", await method.ExecuteScalarAsync(token));
    }

    [Fact]
    public async Task Isnull_cuts_to_the_type_an_inlined_function_gives()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END", token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT CONCAT(ISNULL(IIF(1 = 1, NULLIF('a', 'a'), LEFT(k.note, dbo.two(k.id))), 'order'), ' ', ISNULL(IIF(dbo.two(k.id) = 2, NULLIF('a', 'a'), 'crate'), 'order'))
            FROM (VALUES (1, CAST(N'blue' AS nvarchar(40)))) AS k (id, note);
            """;
        Assert.Equal("or o", await command.ExecuteScalarAsync(token));
    }

    /// <summary>
    /// The width of <c>LEFT(k.serial, {call})</c> over <c>varchar(20)</c> as the driver is told it when the query runs, at each level and plan:
    /// alone where all agree; with <paramref name="hint"/> in place of each plan's option where it is given. The server's describe functions don't show
    /// an inlined function folded.
    /// </summary>
    private async Task<string[]> InlinedWidths((string Options, string Body, string Call)[] functions, string? hint = null)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in Schema)
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END", token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.same(@x int) RETURNS int AS BEGIN RETURN @x; END", token);
        var widths = new List<string>();
        foreach (var (options, body, call) in functions)
        {
            await scratch.ExecuteAsync($"CREATE OR ALTER FUNCTION dbo.f(@x int, @y int = 2) RETURNS int {options} AS BEGIN {body} END", token);
            var seen = new List<(int Level, int? Width)>();
            foreach (var level in server.Levels(Levels))
            {
                await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
                await using var connection = await scratch.OpenAsync(token);
                foreach (var (_, option) in Plans)
                {
                    await using var command = Command(connection, "EXEC sp_executesql @q;", $"DECLARE @n int = 2; SELECT LEFT(k.serial, {call}) AS v {Kinds}{hint ?? option};");
                    await using var reader = await command.ExecuteReaderAsync(token);
                    seen.Add((level, (await reader.GetColumnSchemaAsync(token))[0].ColumnSize));
                }
            }

            var groups = seen.Distinct().GroupBy(s => s.Width).ToList();
            widths.Add(groups.Count == 1 ? $"{groups[0].Key}" : string.Join("; ", groups.Select(g => $"{g.Key} @ {string.Join(", ", g.Select(s => s.Level))}")));
        }

        return [.. widths];
    }
}
