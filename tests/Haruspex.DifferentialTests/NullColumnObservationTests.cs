using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server makes of a column that is only NULL, which has no type (<c>BareNull</c>): it is the NULL literal to what reads it, and gives each
/// expression the type the literal gives it. Each type haruspex gives is compared with the server's, at compatibility 100, 130 and 170.
/// </summary>
public partial class NullColumnObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [100, 130, 170];

    private static readonly string[] Modules = ["CREATE VIEW dbo.hole AS SELECT NULL AS n", "CREATE FUNCTION dbo.gap() RETURNS TABLE AS RETURN SELECT NULL AS n"];

    private const string Variables = "DECLARE @i int = 0, @s varchar(9) = 'x', @d date = '2020-01-01', @b varbinary(4) = 0x01, @t tinyint = 2; ";

    /// <summary>Expressions over the value N.</summary>
    private static readonly string[] Expressions =
    [
        "N", "COALESCE(N, 1)", "COALESCE(1, N)", "COALESCE(N, N, 1)", "COALESCE(N, @i, 1)", "COALESCE(@i, N)", "COALESCE(N, 'abc')", "COALESCE('ab', N)", "COALESCE(N, @s, 'abc')", "COALESCE(N, @d)", "COALESCE(N, 5.25)", "COALESCE(N, 0x01)",
        "ISNULL(N, 1)", "ISNULL(@i, N)", "ISNULL(1, N)", "ISNULL(N, 'abc')", "ISNULL(@s, N)", "ISNULL(N, 5.25)", "ISNULL(N, @d)", "ISNULL(N, @t)", "ISNULL(ISNULL(N, N), 5)", "ISNULL(ISNULL(N, N), 'abc')", "COALESCE(ISNULL(N, N), 5)", "ISNULL(CAST(N AS int), 1)",
        "CASE WHEN 1 = 1 THEN N ELSE 1 END", "CASE WHEN 1 = 0 THEN N ELSE 1 END", "CASE WHEN @i = 1 THEN N ELSE 1 END", "CASE WHEN @i = 1 THEN N ELSE 'abc' END", "CASE WHEN 1 = 1 THEN N ELSE 'abc' END", "CASE WHEN @i = 1 THEN N ELSE 5.25 END",
        "CASE WHEN N = 1 THEN 1 ELSE 20 END", "CASE WHEN N IS NULL THEN 1 ELSE 20 END", "CASE WHEN N IS NULL THEN 'a' ELSE 'abc' END", "CASE WHEN N = 1 THEN 1 ELSE @i END", "CASE N WHEN 1 THEN 1 ELSE 20 END", "CASE WHEN @i = N THEN 1 ELSE 20 END", "CASE WHEN N IN (1, 2) THEN 1 ELSE 20 END",
        "IIF(@i = 1, N, 'abc')", "IIF(N IS NULL, 5, 100)", "IIF(N = N, 5, 100)", "CHOOSE(1, N, 5)", "CHOOSE(1, N, 'abc')", "CHOOSE(N, 5, 100)", "NULLIF(1, N)", "NULLIF(@i, N)", "NULLIF(1.5, N)", "NULLIF('abc', N)", "NULLIF(@s, N)",
        "CAST(N AS int)", "TRY_CAST(N AS int)", "CAST(N AS varchar(5))", "CONVERT(date, N)", "GREATEST(N, 5)", "LEAST(1, N, 100)", "-(N)", "~(N)", "+(N)", "N + N", "N * N", "ISNULL(N, N)", "GREATEST(N, N)", "ISNULL(N + N, 'abc')",
        "N + 1", "1 + N", "N * @t", "N - 1.5", "N + 'abc'", "@s + N", "N + @d", "N & 1", "N || 'abc'", "-N * 5", "ISNULL(N + 1, 5)",
        "CONCAT(N, 'abc')", "CONCAT('abc', 'de', N)", "CONCAT_WS(',', N, 'a')", "CONCAT_WS(N, 'b', 'a')", "CONCAT(N, N)", "CONCAT(+(N), 'abc')", "CONCAT(N + N, 'abc')", "CONCAT(ISNULL(N, N), 'abc')", "CONCAT(~(N), N'abc')",
    ];

    /// <summary>What is made of each, which shows whether the server folds it, and so counts its digits or its length.</summary>
    private static readonly string[] Around = ["{0}", "({0}) / 3.0", "({0}) + CAST(0.1 AS decimal(38,38))", "COALESCE({0}, 1.25)", "CASE WHEN @i = 1 THEN {0} ELSE 1.25 END"];

    private static readonly string[] Sources =
    [
        "(SELECT NULL AS n) AS d", "(VALUES (NULL)) AS d (n)", "(VALUES (NULL), (NULL)) AS d (n)", "(SELECT NULL AS n UNION ALL SELECT NULL) AS d", "(SELECT ISNULL(e.n, e.n) AS n FROM (SELECT NULL AS n) AS e) AS d", "(SELECT * FROM (SELECT NULL AS n) AS e) AS d",
        "(SELECT -e.n AS n FROM (SELECT NULL AS n) AS e) AS d", "(SELECT NULL AS n UNION ALL SELECT 5) AS d", "(SELECT (SELECT NULL) AS n) AS d", "(SELECT NULL AS n, 1 AS k, 2 AS v) AS s PIVOT (MAX(v) FOR k IN ([1], [2])) AS d", "(SELECT NULL AS n, 1 AS k, 2 AS v) AS s UNPIVOT (val FOR col IN (k, v)) AS d",
        "dbo.hole AS d", "dbo.gap() AS d",
    ];

    /// <summary>Queries of their own, for what a set operation, a CTE and an APPLY give.</summary>
    private static readonly string[] Whole =
    [
        "SELECT NULL AS x UNION ALL SELECT NULL", "SELECT NULL AS x EXCEPT SELECT NULL", "SELECT NULL AS x INTERSECT SELECT NULL", "SELECT d.n AS x FROM (SELECT NULL AS n) AS d UNION ALL SELECT 'abc'", "SELECT 5.25 AS x UNION SELECT d.n FROM (VALUES (NULL)) AS d (n)",
        "WITH d AS (SELECT NULL AS n) SELECT ISNULL(d.n, 'abc') AS x FROM d", "WITH d (n, i) AS (SELECT NULL, 1 UNION ALL SELECT d.n, d.i + 1 FROM d WHERE d.i < 3) SELECT ISNULL(d.n, 5) AS x FROM d", "SELECT (SELECT ISNULL(d.n, 'abc')) AS x FROM (SELECT NULL AS n) AS d",
        "SELECT v.m AS x FROM (SELECT NULL AS n) AS d CROSS APPLY (VALUES (ISNULL(d.n, 'abc'))) AS v (m)",
    ];

    [Fact]
    public async Task A_column_that_is_only_null_is_typed_as_the_null_literal_is()
    {
        await server.RequireAsync();
        var expressions = Expressions.Where(server.HasAllIn).ToArray();
        List<string> queries =
        [
            .. from expression in expressions
               from source in Sources
               select $"{Variables}SELECT {Of(expression, "d.n")} AS x FROM {source}",
            .. from expression in expressions
               from around in Around
               select $"{Variables}SELECT {string.Format(CultureInfo.InvariantCulture, around, Of(expression, "d.n"))} AS x FROM {Sources[0]}",
            .. from expression in expressions
               from around in Around
               select $"{Variables}SELECT {string.Format(CultureInfo.InvariantCulture, around, Of(expression, "NULL"))} AS x",
            .. Whole,
        ];
        var differences = new List<string>();
        foreach (var level in server.Levels([.. Levels]))
        {
            var types = await DescribedAsync(queries, level);
            var inferred = Inferred(queries, level, out var refused);
            differences.AddRange(Untrue(queries, refused, types));
            differences.AddRange(queries.Select((q, i) => (Query: q, Haruspex: inferred[i]?.Sql, Server: types[i]))
                .Where(c => c.Haruspex is not null && !IsSame(c.Haruspex, c.Server))
                .Select(c => $"{level.ToString(CultureInfo.InvariantCulture)} {c.Query.Replace(Variables, "", StringComparison.Ordinal)}: haruspex {c.Haruspex}, SQL Server {c.Server}"));

            // What the literal gives, the column does, folded or not. CONCAT counts a character for the column alone, and a minus makes an int of it alone.
            var column = expressions.Length * Sources.Length;
            var literal = column + (expressions.Length * Around.Length);
            differences.AddRange(Enumerable.Range(0, expressions.Length * Around.Length)
                .Where(i => !queries[literal + i].Contains("CONCAT", StringComparison.Ordinal) && !queries[literal + i].Contains("-(NULL)", StringComparison.Ordinal) && (inferred[column + i] != inferred[literal + i] || types[column + i] != types[literal + i]) && !types[literal + i].StartsWith('!'))
                .Select(i => $"{level.ToString(CultureInfo.InvariantCulture)} {queries[literal + i].Replace(Variables, "", StringComparison.Ordinal)}: {inferred[literal + i]}, {types[literal + i]}, and of a column {inferred[column + i]}, {types[column + i]}"));
            var unknown = expressions.Where((_, i) => inferred[i * Sources.Length] is null && !types[i * Sources.Length].StartsWith('!'));
            differences.AddRange(unknown.Select(e => $"{level.ToString(CultureInfo.InvariantCulture)} haruspex leaves unknown: {e}"));
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {queries.Count * Levels.Length} differ:\n" + string.Join("\n", differences));
    }

    [Fact]
    public async Task A_window_function_takes_null_only_where_it_ignores_nulls()
    {
        List<string> queries =
        [
            .. from call in (string[])["LAG(N)", "LAG(N, 0)", "LAG(N, 1)", "LAG(N, 1, 5)", "LEAD(N)", "LEAD(N, 0)", "LEAD(N, 1)", "LEAD(N, 1, 5)", "FIRST_VALUE(N)", "LAST_VALUE(N)"]
               from clause in (string[])["", "IGNORE NULLS", "RESPECT NULLS"]
               from value in (string[])["NULL", "d.n"]
               select $"SELECT {Of(call, value)} {clause} OVER (ORDER BY d.i) AS x FROM (SELECT NULL AS n, 1 AS i) AS d",
        ];
        foreach (var level in server.Levels([.. Levels]))
        {
            var types = await DescribedAsync(queries, level);
            var inferred = Inferred(queries, level, out var refused);
            for (var i = 0; i < queries.Count; i++)
            {
                var ignores = queries[i].Contains("IGNORE", StringComparison.Ordinal);
                var expected = !ignores ? "!8117" : queries[i].Contains(", 5)", StringComparison.Ordinal) ? "!206" : "int";
                Assert.Equal((queries[i], expected), (queries[i], types[i]));
                Assert.Equal((queries[i], expected == "int" ? expected : null), (queries[i], inferred[i]?.Sql));
                Assert.Equal((queries[i], expected == "!8117"), (queries[i], refused[i]));
            }
        }
    }

    [Fact]
    public async Task A_column_that_is_only_null_is_refused_beside_a_group_where_it_stands_alone()
    {
        string[] alone = ["d.n", "(d.n)", "+d.n"];
        string[] inside =
        [
            "ISNULL(MAX(d.k), d.n)", "ISNULL(d.n, MAX(d.k))", "ISNULL(d.n, 'a')", "COALESCE(d.n, 'a')", "CONCAT(d.n, 'a')", "ABS(d.n)", "CAST(d.n AS int)", "NULLIF(d.n, 1)", "IIF(MAX(d.k) = 1, d.n, 5)", "UPPER(d.n)", "-d.n", "d.n + 1", "d.n + d.n",
            "MAX(d.k) + d.n", "CASE WHEN d.n IS NULL THEN MAX(d.k) END", "MAX(MAX(d.k)) OVER (ORDER BY d.n)", "ROW_NUMBER() OVER (PARTITION BY d.n + 1 ORDER BY MAX(d.k))", "(SELECT d.n)", "(SELECT ISNULL(d.n, 1))", "(SELECT 1 WHERE d.n IS NULL)",
        ];
        string[] having = ["d.n IS NULL", "d.n = 1", "ISNULL(d.n, 1) = 1", "d.n IN (1, 2)", "d.n > d.n"];
        string[] sources =
        [
            "(SELECT NULL AS n, 1 AS k) AS d", "(VALUES (NULL, 1), (NULL, 2)) AS d (n, k)", "(SELECT NULL AS n, 1 AS k UNION ALL SELECT NULL, 2) AS d", "(SELECT COALESCE(e.n, e.n) AS n, 1 AS k FROM (SELECT NULL AS n) AS e) AS d",
            "(SELECT NULL AS n, 1 AS k, 1 AS a, 2 AS v) AS s PIVOT (MAX(v) FOR a IN ([1])) AS d",
            "(SELECT CAST(NULL AS int) AS n, 1 AS k) AS d", "(SELECT 5 AS n, 1 AS k) AS d", "(SELECT NULL AS n, 1 AS k UNION ALL SELECT 5, 2) AS d", "(SELECT n, 1 AS k FROM dbo.hole) AS d",
        ];
        List<string> queries =
        [
            .. from source in sources
               from grouped in (string[])["", " GROUP BY d.k"]
               from query in (string[])
               [
                   .. alone.Concat(inside).Select(e => $"SELECT MAX(d.k) AS m, {e} AS x FROM {source}{grouped}"),
                   $"SELECT d.*, MAX(d.k) AS m FROM {source}{grouped}",
                   .. having.Select(c => $"SELECT MAX(d.k) AS m FROM {source}{grouped} HAVING {c}"),
                   .. alone.Append("ISNULL(d.n, 1)").Select(e => $"SELECT MAX(d.k) AS m FROM {source}{grouped} ORDER BY {e}"),
               ]
               select query,
        ];
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var module in Modules)
            await scratch.ExecuteAsync(module, token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in server.Levels([.. Levels]))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            List<string> definitions = [.. queries.Select((q, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.g{i} AS {q};"))];
            var errors = await RefusedModules.OnlyErrors(session, definitions, token);
            var warned = RefusedModules.Warned(string.Join("\nGO\n", Modules), definitions, level);
            for (var i = 0; i < queries.Count; i++)
            {
                var said = warned.FirstOrDefault(w => w.Key.EndsWith(string.Create(CultureInfo.InvariantCulture, $".g{i}"), StringComparison.Ordinal)).Value;
                var isAlone = alone.Any(a => queries[i].Contains($", {a} AS x", StringComparison.Ordinal) || queries[i].EndsWith($"ORDER BY {a}", StringComparison.Ordinal));

                // What is said is true, and the column alone is always refused, and said to be but over a PIVOT, of which nothing is said.
                Assert.Equal((level, queries[i], said ?? errors[i]), (level, queries[i], errors[i]));
                Assert.True(errors[i] is not null || !isAlone, queries[i]);
                Assert.True(said is not null || !isAlone || queries[i].Contains(" PIVOT ", StringComparison.Ordinal), $"{queries[i]}: nothing is said, and SQL Server says {errors[i] ?? "nothing"}");
            }

            foreach (var i in Enumerable.Range(0, queries.Count).Where(i => errors[i] is null))
                await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"DROP PROCEDURE dbo.g{i};"), token);
        }
    }

    [Fact]
    public async Task What_is_never_null_over_a_column_that_is_only_null_has_a_value()
    {
        await server.RequireAsync();
        List<string> queries = [.. Expressions.Where(server.HasAllIn).Select(e => $"{Variables}SELECT {Of(e, "d.n")} AS x FROM {Sources[0]}")];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        var inferred = Inferred(queries, 170, out _);
        var checkedOnes = 0;
        for (var i = 0; i < queries.Count; i++)
        {
            if (inferred[i] is not { MayBeNull: false })
                continue;
            await using var command = session.Command(queries[i]);
            var value = await command.ExecuteScalarAsync(token);
            Assert.False(value is null or DBNull, $"{queries[i]} is claimed never null, and is NULL");
            checkedOnes++;
        }

        Assert.True(checkedOnes > 20, $"Only {checkedOnes.ToString(CultureInfo.InvariantCulture)} are claimed never null.");
    }

    /// <summary>A variable of each type an operand may have, by name.</summary>
    private const string EachType = "DECLARE @ti tinyint, @si smallint, @i int, @bi bigint, @bt bit, @d9 decimal(9,2), @d38 decimal(38,10), @d38b decimal(38,38), @m money, @sm smallmoney, @f float, @r real, @v varchar(9), @nv nvarchar(9), @c char(4), @nc nchar(4), @vm varchar(max), @nvm nvarchar(max), @b binary(4), @vb varbinary(9), @vbm varbinary(max), @d date, @t time(3), @dt datetime, @sdt smalldatetime, @dt2 datetime2(3), @dto datetimeoffset(3), @u uniqueidentifier, @x xml, @sv sql_variant, @js json;";

    private static readonly string[] Symbols = ["+", "-", "*", "/", "%", "&", "|", "^", "||"];

    private static readonly string[] Beside =
    [
        "@ti", "@si", "@i", "@bi", "@bt", "@d9", "@d38", "@d38b", "@m", "@sm", "@f", "@r", "@v", "@nv", "@c", "@nc", "@vm", "@nvm", "@b", "@vb", "@vbm", "@d",
        "@t", "@dt", "@sdt", "@dt2", "@dto", "@u", "@x", "@sv", "@js", "1", "300", "40000", "3000000000", "1.5", "1e0", "'abc'", "N'abc'", "''", "0x01", "$1",
        "(1)", "-1", "1 + 1", "UPPER('ab')",
    ];

    /// <summary>The variables above, without the one whose type 2022 lacks.</summary>
    private string EachVariable => server.Has(ServerFeature.JsonType) ? EachType : EachType.Replace(", @js json", "", StringComparison.Ordinal);

    /// <summary>Functions of the value N.</summary>
    private static readonly string[] Functions =
    [
        "ABS(N)", "CEILING(N)", "FLOOR(N)", "SIGN(N)", "RADIANS(N)", "DEGREES(N)", "ROUND(N, 1)", "ROUND(@i, N)", "ROUND(@d9, N)", "ROUND(N, N)",
        "ROUND(N, 1, 1)", "ROUND(@i, 1, N)", "POWER(N, 2)", "POWER(2, N)", "POWER(@i, N)", "POWER(N, N)", "SQRT(N)", "SQUARE(N)", "EXP(N)", "LOG(N)",
        "LOG(N, 2)", "LOG(2, N)", "SIN(N)", "ATN2(N, 1)", "RAND(N)", "UPPER(N)", "LOWER(N)", "LTRIM(N)", "RTRIM(N)", "TRIM(N)", "REVERSE(N)", "LEFT(N, 2)",
        "LEFT(@v, N)", "RIGHT(N, 2)", "RIGHT(@v, N)", "SUBSTRING(N, 1, 2)", "SUBSTRING(@v, N, 2)", "SUBSTRING(@v, 1, N)", "REPLACE(N, 'a', 'b')",
        "REPLACE(@v, N, 'b')", "REPLACE(@v, 'a', N)", "STUFF(N, 1, 1, 'a')", "STUFF(@v, 1, 1, N)", "STUFF(@v, N, 1, 'a')", "REPLICATE(N, 3)",
        "REPLICATE(@v, N)", "SPACE(N)", "LEN(N)", "DATALENGTH(N)", "CHARINDEX(N, @v)", "CHARINDEX('a', N)", "PATINDEX('%a%', N)", "ASCII(N)", "UNICODE(N)",
        "CHAR(N)", "NCHAR(N)", "QUOTENAME(N)", "SOUNDEX(N)", "DIFFERENCE(N, 'a')", "STR(N)", "TRANSLATE(N, 'a', 'b')", "PARSENAME(N, 1)", "FORMAT(N, 'd')",
        "FORMAT(@i, N)", "STRING_ESCAPE(N, 'json')", "ISNUMERIC(N)", "ISDATE(N)", "ISJSON(N)", "JSON_VALUE(N, '$.a')", "YEAR(N)", "DAY(N)",
        "DATEADD(day, N, @d)", "DATEADD(day, 1, N)", "DATEDIFF(day, N, @d)", "DATEPART(day, N)", "DATENAME(day, N)", "EOMONTH(N)", "EOMONTH(@d, N)",
        "CHECKSUM(N)", "BINARY_CHECKSUM(N)", "HASHBYTES('SHA2_256', N)", "SUM(N)", "MAX(N)", "MIN(N)", "AVG(N)", "COUNT(N)", "COUNT_BIG(N)",
        "COUNT(DISTINCT N)", "STDEV(N)", "VAR(N)", "CHECKSUM_AGG(N)", "STRING_AGG(N, ',')", "STRING_AGG(@v, N)", "GROUPING(N)", "APPROX_COUNT_DISTINCT(N)",
        "LAG(N) OVER (ORDER BY @i)", "LEAD(N) OVER (ORDER BY @i)", "LAG(@i, 1, N) OVER (ORDER BY @i)", "LAG(@i, N) OVER (ORDER BY @i)",
        "FIRST_VALUE(N) OVER (ORDER BY @i)", "LAST_VALUE(N) OVER (ORDER BY @i)", "MAX(N) OVER ()", "COUNT(N) OVER ()", "NTILE(N) OVER (ORDER BY @i)",
        "ROW_NUMBER() OVER (ORDER BY N)", "ROW_NUMBER() OVER (PARTITION BY N ORDER BY @i)",
    ];

    /// <summary>Whether an operand is a number, the only kind the functions of numbers are typed over.</summary>
    private static bool IsNumber(string operand) => operand is "@ti" or "@si" or "@i" or "@bi" or "@d9" or "@d38" or "@d38b" or "@m" or "@sm" or "@f" or "@r" || (char.IsAsciiDigit(operand[0]) && !operand.StartsWith("0x", StringComparison.Ordinal));

    /// <summary>The functions haruspex leaves unknown over NULL, though the server takes it.</summary>
    private static readonly string[] Untyped =
    [
        "LEFT(@v, N)", "RIGHT(@v, N)", "SUBSTRING(@v, 1, N)", "REPLACE(N, 'a', 'b')", "REPLACE(@v, N, 'b')", "REPLACE(@v, 'a', N)", "STUFF(N, 1, 1, 'a')", "STUFF(@v, 1, 1, N)", "STUFF(@v, N, 1, 'a')", "REPLICATE(N, 3)",
        "REPLICATE(@v, N)", "SPACE(N)", "LEN(N)", "CHARINDEX(N, @v)", "CHARINDEX('a', N)", "ASCII(N)", "UNICODE(N)", "QUOTENAME(N)", "SOUNDEX(N)", "DIFFERENCE(N, 'a')", "TRANSLATE(N, 'a', 'b')", "PARSENAME(N, 1)",
        "STRING_ESCAPE(N, 'json')", "ISJSON(N)", "JSON_VALUE(N, '$.a')", "YEAR(N)", "DAY(N)", "DATEADD(day, 1, N)", "DATEDIFF(day, N, @d)", "DATEPART(day, N)", "DATENAME(day, N)", "EOMONTH(N)",
    ];

    /// <summary>
    /// Beside a value with a type, NULL is of that type, a string's or a binary value's of length 1, so an operator gives what it gives of two such values
    /// (NULL * decimal(9,2) is a decimal(19,4)). A function that takes any number takes NULL for a float.
    /// </summary>
    [Fact]
    public async Task An_operator_and_a_function_of_null_have_the_types_the_server_gives()
    {
        await server.RequireAsync();
        string[] expressions = [.. Symbols.SelectMany(o => Beside.SelectMany(b => new[] { $"N {o} {b}", $"{b} {o} N" })), .. Beside.Where(IsNumber).SelectMany(b => new[] { $"ROUND({b}, N)", $"POWER(N, {b})", $"POWER({b}, N)" }), .. Functions];
        expressions = [.. expressions.Where(e => server.HasAllIn(e) && (server.Has(ServerFeature.JsonType) || !e.Contains("@js", StringComparison.Ordinal)))];
        List<string> queries = [.. expressions.SelectMany(e => new[] { $"{EachVariable} SELECT {Of(e, "NULL")} AS x FROM {Sources[0]}", $"{EachVariable} SELECT {Of(e, "d.n")} AS x FROM {Sources[0]}" })];
        var differences = new List<string>();
        foreach (var level in server.Levels([.. Levels]))
        {
            var types = await DescribedAsync(queries, level);
            var inferred = Inferred(queries, level, out var refused);
            differences.AddRange(Untrue(queries, refused, types));
            differences.AddRange(queries.Select((q, i) => (Query: q.Replace(EachVariable, "", StringComparison.Ordinal), Haruspex: inferred[i]?.Sql, Server: types[i]))
                .Where((c, i) => c.Haruspex is null ? !c.Server.StartsWith('!') && !Untyped.Contains(expressions[i / 2]) : !string.Equals(c.Haruspex, c.Server, StringComparison.OrdinalIgnoreCase))
                .Select(c => $"{level.ToString(CultureInfo.InvariantCulture)}{c.Query}: haruspex {c.Haruspex ?? "says nothing"}, SQL Server {c.Server}"));
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {queries.Count * Levels.Length} differ:\n" + string.Join("\n", differences));
    }

    /// <summary>
    /// Whether haruspex's type is the server's, or a numeric of as many places and more digits: beside a decimal haruspex counts an int's 10 digits where the server may
    /// have folded it to a literal of fewer, so its type holds every value.
    /// </summary>
    private static bool IsSame(string haruspex, string described) =>
        string.Equals(haruspex, described, StringComparison.OrdinalIgnoreCase)
        || (Digits().Match(haruspex) is { Success: true } own && Digits().Match(described) is { Success: true } its && own.Groups[2].Value == its.Groups[2].Value
            && int.Parse(own.Groups[1].Value, CultureInfo.InvariantCulture) > int.Parse(its.Groups[1].Value, CultureInfo.InvariantCulture));

    [GeneratedRegex(@"^numeric\((\d+),(\d+)\)$")]
    private static partial Regex Digits();

    /// <summary>An expression with its N replaced.</summary>
    private static string Of(string expression, string value) => Placeholder().Replace(expression, value);

    [GeneratedRegex(@"\bN\b(?!')")]
    private static partial Regex Placeholder();

    private async Task<string[]> DescribedAsync(List<string> queries, int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
        foreach (var module in Modules)
            await scratch.ExecuteAsync(module, token);
        await using var session = await scratch.SessionAsync(token);
        return await DescribedQueries.DescribeAsync(session, queries);
    }

    [GeneratedRegex(@"dbo\.p(\d+): ")]
    private static partial Regex Warned();

    /// <summary>The queries haruspex says the server refuses, though it takes them.</summary>
    private static IEnumerable<string> Untrue(List<string> queries, bool[] refused, string[] types) =>
        queries.Where((_, i) => refused[i] && !types[i].StartsWith('!')).Select(q => $"{q}: haruspex says it is refused, and SQL Server takes it");

    /// <summary>The type haruspex gives each query's one column, and whether it may be null; null where it is unknown.</summary>
    /// <param name="queries">The queries.</param>
    /// <param name="level">The compatibility level.</param>
    /// <param name="refused">For each query, whether haruspex warns that the server refuses it.</param>
    private static List<(string Sql, bool MayBeNull)?> Inferred(List<string> queries, int level, out bool[] refused)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-null-columns-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", Modules));
            File.WriteAllText(Path.Join(dir.FullName, "many.sql"), string.Join("\nGO\n", queries.Select((q, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {q};"))));
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            Assert.Empty(project.Diagnostics);
            var outcome = project.Infer(project.Procedures);
            var document = outcome.Expected();
            var warned = outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).Select(d => Warned().Match(d.Message).Groups[1].Value).ToHashSet(StringComparer.Ordinal);
            refused = [.. queries.Select((_, i) => warned.Contains(i.ToString(CultureInfo.InvariantCulture)))];
            var found = document.Objects.ToDictionary(
                o => o.Name[(o.Name.LastIndexOf(".p", StringComparison.Ordinal) + 2)..],
                o => o.Results is [{ Type: IrArray { Items: IrRef row } }] && document.Types[row.Name].Fields is [{ Type: IrScalar { Sql: { } sql } } field] ? ((string, bool)?)(sql, field.NullableBecause.Count > 0) : null);
            return [.. queries.Select((_, i) => found[i.ToString(CultureInfo.InvariantCulture)])];
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
