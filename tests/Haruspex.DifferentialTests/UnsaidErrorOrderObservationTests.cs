using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which error SQL Server gives first where one haruspex doesn't say stands beside one it does: a column of two sources (209), of no source it can name or of one that isn't joined yet (4104), and a
/// subquery of several columns where one value is wanted (116). What haruspex says after one of these allows for it, and what it says before is said without a doubt (docs/decisions/0234).
/// </summary>
public partial class UnsaidErrorOrderObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, a int NULL, s varchar(20) NULL, d date NULL, x xml NULL);
        CREATE TABLE dbo.u (id int NOT NULL PRIMARY KEY, a int NULL, s varchar(20) NULL, d date NULL);
        CREATE TABLE dbo.w (k int NOT NULL PRIMARY KEY);
        GO
        CREATE FUNCTION dbo.tf (@i int) RETURNS TABLE AS RETURN (SELECT @i AS r);
        """;

    private const string Both = "dbo.t AS t JOIN dbo.u AS u ON u.id = t.id";

    /// <summary>An error haruspex says, over a column so that a view can hold it too.</summary>
    private static readonly string[] Known = ["ABS(t.d)", "t.d + t.d"];

    /// <summary>The kinds of module: a procedure, a view and an inline function.</summary>
    private static readonly (string Kind, string Head)[] Kinds = [("PROCEDURE", "AS"), ("VIEW", "AS"), ("FUNCTION", "() RETURNS TABLE AS RETURN")];

    /// <summary>A table of the schema and a table type, which take the columns alone.</summary>
    private static readonly (string Kind, string Head)[] Tables = [("TABLE", ""), ("TYPE", "AS TABLE")];

    /// <summary>What haruspex says a statement is refused with.</summary>
    /// <param name="Error">The error, or the first of two it may be.</param>
    /// <param name="Hedged">Whether the message allows for another before it.</param>
    private sealed record Claim(string Error, bool Hedged);

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_follows_a_column_the_server_does_not_find_is_not_surely_refused_first(int level)
    {
        string[] missing = ["a", "q.a"];
        string[] after =
        [
            "SELECT {0} AS z, {1} AS y FROM {2}", "SELECT {1} AS y FROM {2} WHERE {0} = 1", "SELECT 1 AS y FROM {2} WHERE {0} = 1 AND {1} = 1", "SELECT {1} AS y FROM {2} GROUP BY {0}", "SELECT ROW_NUMBER() OVER (ORDER BY {0}, {1}) AS z FROM {2}",
            "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z, {1} AS y FROM {2}", "SELECT SUM({1}) OVER (ORDER BY {0}) AS z FROM {2}", "SELECT (SELECT {0}) AS z, {1} AS y FROM {2}", "SELECT COALESCE({0}, 1) AS y, {1} AS z FROM {2}", "SELECT {0} AS z FROM {2} UNION SELECT {1} FROM {2}",
        ];
        string[] before =
        [
            "SELECT {1} AS y, {0} AS z FROM {2}", "SELECT {0} AS y FROM {2} WHERE {1} = 1", "SELECT 1 AS y FROM {2} WHERE {1} = 1 AND {0} = 1", "SELECT {1} AS y, (SELECT {0}) AS z FROM {2}", "SELECT {1} AS z FROM {2} UNION SELECT {0} FROM {2}",
            "SELECT ROW_NUMBER() OVER (ORDER BY {1}, {0}) AS z FROM {2}", "SELECT ROW_NUMBER() OVER (PARTITION BY {1} ORDER BY {0}) AS z FROM {2}", "SELECT ROW_NUMBER() OVER (ORDER BY (SELECT {1}), {0}) AS z FROM {2}",
        ];

        await Compared([.. Statements(after, missing)], [.. Statements(before, missing)], level);

        static IEnumerable<string> Statements(string[] forms, string[] missing) =>
            from form in forms from column in missing from known in Known select string.Format(CultureInfo.InvariantCulture, form, column, known, Both);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_follows_a_source_named_before_it_is_joined_is_not_surely_refused_first(int level)
    {
        string[] early =
        [
            "SELECT {0} AS y FROM dbo.tf(u.id) AS f, dbo.u AS u, dbo.t AS t", "SELECT {0} AS y FROM dbo.t AS t CROSS APPLY dbo.tf(u.id) AS f CROSS JOIN dbo.u AS u", "SELECT {0} AS y FROM dbo.t AS t CROSS APPLY (SELECT v.id AS k) AS f CROSS JOIN dbo.u AS v",
            "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.u AS u ON v.id = 1 JOIN dbo.u AS v ON v.id = t.id", "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.u AS u ON EXISTS (SELECT v.id) JOIN dbo.u AS v ON v.id = t.id",
            "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.u AS u ON EXISTS (SELECT 1 FROM dbo.t AS p JOIN dbo.t AS r ON v.id = 1) JOIN dbo.u AS v ON v.id = t.id", "SELECT {0} AS y FROM dbo.t AS t, dbo.u AS u JOIN dbo.u AS v ON v.id = t.id",
            "SELECT {0} AS y FROM dbo.t AS t JOIN (dbo.u AS u JOIN dbo.u AS v ON v.id = t.id) ON u.id = t.id", "SELECT 1 AS y FROM dbo.t AS t JOIN dbo.u AS w ON v.id = {0} JOIN dbo.u AS v ON 1 = 1", "SELECT {0} AS y FROM dbo.t AS t CROSS JOIN dbo.tf(t.id) AS f",
            "SELECT t.a AS y FROM dbo.t AS t JOIN dbo.u AS u ON SUM(t.a) = 1 AND {0} = 1",
        ];
        string[] joined =
        [
            "SELECT {0} AS y FROM dbo.t AS t CROSS APPLY dbo.tf(t.id) AS f CROSS APPLY dbo.tf(f.r) AS g", "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.u AS u JOIN dbo.u AS v ON v.id = u.id ON u.id = t.id", "SELECT {0} AS y FROM dbo.t AS t JOIN (dbo.u AS u JOIN dbo.u AS v ON v.id = u.id) ON u.id = t.id",
            "SELECT 1 AS y FROM dbo.t AS t JOIN dbo.u AS u ON {0} = 1 JOIN dbo.u AS w ON v.id = 1 JOIN dbo.u AS v ON v.id = t.id", "SELECT {0} AS y FROM dbo.t AS t, dbo.u AS u JOIN dbo.u AS v ON v.id = u.id WHERE u.id = t.id",
            "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.w AS w ON a IS NULL JOIN dbo.u AS u ON u.id = t.id", "SELECT 1 AS y FROM dbo.t AS t JOIN dbo.w AS w ON a IS NULL AND {0} = 1 JOIN dbo.u AS u ON u.id = t.id",
            "SELECT {0} AS y FROM dbo.t AS t JOIN dbo.w AS w ON EXISTS (SELECT a) JOIN dbo.u AS u ON u.id = t.id",
        ];
        await Compared([.. early.SelectMany(Each)], [.. joined.SelectMany(Each)], level);

        static IEnumerable<string> Each(string form) => Known.Select(k => string.Format(CultureInfo.InvariantCulture, form, k));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_follows_a_subquery_of_several_columns_is_not_surely_refused_first(int level)
    {
        string[] several = ["(SELECT 1, 2)", "(SELECT * FROM dbo.u AS u)", "(SELECT 1, 2 UNION SELECT 3, 4)"], single = ["(SELECT 1)", "(SELECT MAX(u.id) FROM dbo.u AS u)"];
        string[] forms =
        [
            "SELECT {0} AS z, {1} AS y FROM dbo.t AS t", "SELECT 1 AS y FROM dbo.t AS t WHERE 1 IN {0} AND {1} = 1", "SELECT 1 AS y FROM dbo.t AS t WHERE 1 = ANY {0} AND {1} = 1", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z, {1} AS y FROM dbo.t AS t",
            "SELECT ROW_NUMBER() OVER (PARTITION BY {0} ORDER BY {1}) AS z FROM dbo.t AS t",
        ];
        const string Exists = "SELECT 1 AS y FROM dbo.t AS t WHERE EXISTS {0} AND {1} = 1", First = "SELECT {1} AS y, {0} AS z FROM dbo.t AS t";
        await Compared([.. Statements(forms, several)], [.. Statements([Exists, First], several), .. Statements(forms, single)], level);

        static IEnumerable<string> Statements(string[] forms, string[] subqueries) =>
            from form in forms from subquery in subqueries from known in Known select string.Format(CultureInfo.InvariantCulture, form, subquery, known);
    }

    /// <summary>A part of a date, the kind <c>ISJSON</c> tests for, a column that is written, one of a <c>TOP</c>'s own query (4115) and a name of the select list are written as a column is, and aren't read as one.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_only_looks_like_a_column_leaves_what_follows_it_certain(int level)
    {
        string[] queries = ["SELECT DATEADD(day, 1, t.d) AS z, ABS(t.d) AS y FROM dbo.t AS t", "SELECT DATEDIFF(day, t.d, t.d) AS z, ABS(t.d) AS y FROM dbo.t AS t", "SELECT ISJSON(t.s, VALUE) AS z, ABS(t.d) AS y FROM dbo.t AS t", "SELECT TOP (t.id) t.id AS z FROM dbo.t AS t"];
        string[] statements = [$"UPDATE t SET a = 1, id = ABS(t.d) FROM {Both}", $"SELECT t.a AS q, ABS(t.d) AS y FROM {Both} ORDER BY q", "UPDATE dbo.t SET a = ABS(d) WHERE id = 1"];
        await Compared([], queries, level);
        await Compared([], statements, level, "PROCEDURE");
    }

    /// <summary>A table of the body with a column the server doesn't find is refused for that before what stands after it, in the table and in the body. A computed column comes before every default and check.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_follows_a_column_a_declared_table_does_not_find_is_not_surely_refused_first(int level)
    {
        string[] doubted =
        [
            "DECLARE @t TABLE (c AS q.x, dd date, n AS ABS(dd))", "DECLARE @t TABLE (e int CHECK (q.x = 1), dd date, n int CHECK (ABS(dd) = 1))", "DECLARE @t TABLE (dd date, n int CHECK (ABS(dd) = 1), c AS q.x)", "DECLARE @t TABLE (n int DEFAULT ABS(GETDATE()), c AS q.x)",
            "DECLARE @t TABLE (a int, c AS q.x); SELECT ABS(t.d) AS y FROM dbo.t AS t",
            "DECLARE @t TABLE (a int, e int CHECK (q.x = 1)); SELECT ABS(t.d) AS y FROM dbo.t AS t",
        ];
        string[] certain =
        [
            "DECLARE @t TABLE (dd date, n AS ABS(dd), c AS q.x)", "DECLARE @t TABLE (n int DEFAULT ABS(GETDATE()), e int CHECK (q.x = 1))", "DECLARE @t TABLE (e int CHECK (q.x = 1), dd date, n AS ABS(dd))",
            "DECLARE @t TABLE (a int, c AS a + 1); SELECT ABS(t.d) AS y FROM dbo.t AS t", "SELECT ABS(t.d) AS y FROM dbo.t AS t; DECLARE @t TABLE (a int, c AS q.x)",
            "DECLARE @u TABLE (dd date, n AS ABS(dd)); DECLARE @t TABLE (a int, c AS q.x)", "DECLARE @u TABLE (n int DEFAULT ABS(GETDATE())); SELECT q.a FROM dbo.t AS t",
        ];
        await Compared(doubted, certain, level, "PROCEDURE");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(120)]
    public async Task A_rowset_function_the_level_lacks_is_refused_where_it_stands_in_a_window(int level)
    {
        const string Rowset = "(SELECT COUNT(*) FROM STRING_SPLIT('a', ',') AS s)";
        string[] queries =
        [
            .. Known.Select(k => $"SELECT ROW_NUMBER() OVER (ORDER BY {Rowset}, {k}) AS z FROM dbo.t AS t"), .. Known.Select(k => $"SELECT ROW_NUMBER() OVER (ORDER BY {Rowset}) AS z, {k} AS y FROM dbo.t AS t"),
            .. Known.Select(k => $"SELECT SUM({k}) OVER (ORDER BY {Rowset}) AS z FROM dbo.t AS t"),
            $"SELECT ROW_NUMBER() OVER (ORDER BY {Rowset}, q.a) AS z FROM dbo.t AS t",
        ];
        string[] after = [.. Known.Select(k => $"SELECT ROW_NUMBER() OVER (ORDER BY {k}, {Rowset}) AS z FROM dbo.t AS t"), .. Known.Select(k => $"SELECT ROW_NUMBER() OVER (PARTITION BY {k} ORDER BY {Rowset}) AS z FROM dbo.t AS t")];
        foreach (var kind in new[] { "VIEW", "FUNCTION" })
        {
            Assert.All(await Compared([], queries, level, kind), e => Assert.Equal("208", e));
            Assert.All(await Compared([], after, level, kind), e => Assert.NotEqual("208", e));
        }
    }

    /// <summary>A table of the schema and a table type are read in the same order as a table of a body.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_follows_a_column_a_table_or_its_type_does_not_find_is_not_surely_refused_first(int level)
    {
        string[] doubted =
        [
            "(c AS q.x, dd date, n AS ABS(dd))", "(c AS q.x, n int DEFAULT ABS(GETDATE()))", "(n int DEFAULT ABS(GETDATE()), c AS q.x)", "(dd date, n int CHECK (ABS(dd) = 1), c AS q.x)", "(e int CHECK (q.x = 1), n int DEFAULT ABS(GETDATE()))",
        ];
        string[] certain = ["(dd date, n AS ABS(dd), c AS q.x)", "(n int DEFAULT ABS(GETDATE()), e int CHECK (q.x = 1))", "(e int CHECK (q.x = 1), dd date, n AS ABS(dd))"];
        await Compared(doubted, certain, level, [.. Tables.Select(t => t.Kind)]);
    }

    /// <summary>
    /// Asserts that the server gives another error first for each of <paramref name="doubted"/>, which haruspex says with a doubt, and the one haruspex says, without any, for each of <paramref name="certain"/>.
    /// </summary>
    private async Task<IReadOnlyList<string?>> Compared(string[] doubted, string[] certain, int level, params string[] kinds)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("GO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        List<string> statements = [.. doubted, .. certain];
        List<string?> errors = [];
        foreach (var (kind, head) in kinds.Length == 0 ? Kinds : [.. Kinds.Concat(Tables).Where(k => kinds.Contains(k.Kind))])
        {
            var of = new List<string?>();
            foreach (var statement in statements)
                of.Add(await RefusedModules.FirstError(session, $"CREATE {(Tables.Any(t => t.Kind == kind) ? "" : "OR ALTER ")}{kind} dbo.many_{kind} {head} {statement}", token));
            var said = RefusedModules.Messages(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE {kind} dbo.p{i} {head} {s}")), level).Select(m => Warning().Match(m)).Where(m => m.Success)
                .ToDictionary(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m => new Claim(m.Groups[2].Value, m.Groups[3].Success));
            var wrong = statements.Where((_, i) => !IsRight(said.GetValueOrDefault(i), of[i], isDoubted: i < doubted.Length))
                .Select(s => $"{kind} {s} haruspex {said.GetValueOrDefault(statements.IndexOf(s))}, SQL Server {of[statements.IndexOf(s)]}").ToList();
            Assert.True(wrong.Count == 0, $"{wrong.Count} of {statements.Count} at {level}:\n" + string.Join("\n", wrong.Take(40)));
            errors.AddRange(of);
        }

        return errors;
    }

    private static bool IsRight(Claim? claim, string? error, bool isDoubted) =>
        claim is not null && error is not null && claim.Hedged == isDoubted && (isDoubted ? claim.Error != error : claim.Error == error);

    [GeneratedRegex(@"^dbo\.p(\d+): .*\(error (\d+)(?: or \d+)?(, unless it finds another error first)?\)", RegexOptions.Singleline)]
    private static partial Regex Warning();
}
