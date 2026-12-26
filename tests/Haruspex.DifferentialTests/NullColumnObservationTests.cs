using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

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

    /// <summary>Expressions over a column that is only NULL that haruspex leaves unknown, though the server types them: an operator beside a typed value.</summary>
    private const string Unknown = "N + 1; 1 + N; N * @t; N - 1.5; N + 'abc'; @s + N; N & 1; N || 'abc'; -N * 5; ISNULL(N + 1, 5)";

    [Fact]
    public async Task A_column_that_is_only_null_is_typed_as_the_null_literal_is()
    {
        List<string> queries =
        [
            .. from expression in Expressions
               from source in Sources
               select $"{Variables}SELECT {Of(expression, "d.n")} AS x FROM {source}",
            .. from expression in Expressions
               from around in Around
               select $"{Variables}SELECT {string.Format(CultureInfo.InvariantCulture, around, Of(expression, "d.n"))} AS x FROM {Sources[0]}",
            .. from expression in Expressions
               from around in Around
               select $"{Variables}SELECT {string.Format(CultureInfo.InvariantCulture, around, Of(expression, "NULL"))} AS x",
            .. Whole,
        ];
        var differences = new List<string>();
        foreach (var level in Levels)
        {
            var types = await DescribedAsync(queries, level);
            var inferred = Inferred(queries, level);
            differences.AddRange(queries.Select((q, i) => (Query: q, Haruspex: inferred[i]?.Sql, Server: types[i]))
                .Where(c => c.Haruspex is not null && !IsSame(c.Haruspex, c.Server))
                .Select(c => $"{level.ToString(CultureInfo.InvariantCulture)} {c.Query.Replace(Variables, "", StringComparison.Ordinal)}: haruspex {c.Haruspex}, SQL Server {c.Server}"));

            // What the literal gives, the column does, folded or not. CONCAT counts a character for the column alone, and a minus makes an int of it alone.
            var column = Expressions.Length * Sources.Length;
            var literal = column + (Expressions.Length * Around.Length);
            differences.AddRange(Enumerable.Range(0, Expressions.Length * Around.Length)
                .Where(i => !queries[literal + i].Contains("CONCAT", StringComparison.Ordinal) && !queries[literal + i].Contains("-(NULL)", StringComparison.Ordinal) && (inferred[column + i] != inferred[literal + i] || types[column + i] != types[literal + i]) && !types[literal + i].StartsWith('!'))
                .Select(i => $"{level.ToString(CultureInfo.InvariantCulture)} {queries[literal + i].Replace(Variables, "", StringComparison.Ordinal)}: {inferred[literal + i]}, {types[literal + i]}, and of a column {inferred[column + i]}, {types[column + i]}"));
            var unknown = Expressions.Where((_, i) => inferred[i * Sources.Length] is null && !types[i * Sources.Length].StartsWith('!'));
            if (string.Join("; ", unknown) is var left && left != Unknown)
                differences.Add($"{level.ToString(CultureInfo.InvariantCulture)} haruspex leaves unknown: {left}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {queries.Count * Levels.Length} differ:\n" + string.Join("\n", differences));
    }

    [Fact]
    public async Task What_is_never_null_over_a_column_that_is_only_null_has_a_value()
    {
        List<string> queries = [.. Expressions.Select(e => $"{Variables}SELECT {Of(e, "d.n")} AS x FROM {Sources[0]}")];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        var inferred = Inferred(queries, 170);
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

    /// <summary>The type haruspex gives each query's one column, and whether it may be null; null where it is unknown.</summary>
    private static List<(string Sql, bool MayBeNull)?> Inferred(List<string> queries, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-null-columns-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", Modules));
            File.WriteAllText(Path.Join(dir.FullName, "many.sql"), string.Join("\nGO\n", queries.Select((q, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {q};"))));
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            Assert.Empty(project.Diagnostics);
            var document = project.Infer(project.Procedures).Expected();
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
