using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a module for because of the collations of the strings it compares (468) or combines (457) is what haruspex warns of, for each
/// pair of strings in each place where two meet (docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md).
/// </summary>
public class RefusedCollationObservationTests(SqlServerFixture server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    private const string Schema = """
        CREATE TABLE dbo.t (
            id int NOT NULL,
            a varchar(20) COLLATE Latin1_General_CI_AI NOT NULL,
            k varchar(20) COLLATE Latin1_General_CS_AS NULL,
            n nvarchar(20) COLLATE Latin1_General_CS_AS NULL,
            d varchar(20) NULL,
            dd varchar(20) COLLATE DATABASE_DEFAULT NULL,
            u varchar(20) COLLATE Latin1_General_100_CI_AI_SC_UTF8 NULL,
            u0 varchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            un nvarchar(20) COLLATE Latin1_General_100_CI_AI_SC NULL,
            m varchar(max) COLLATE Latin1_General_CS_AS NULL,
            x text COLLATE Latin1_General_CS_AS NULL,
            v sql_variant NULL,
            ca AS UPPER(a),
            ci AS CAST(id AS varchar(9)),
            on_day date NULL);
        GO
        CREATE VIEW dbo.vw AS SELECT id, a, 'x' AS l, k COLLATE Latin1_General_CI_AI AS e, k + 'x' AS kx FROM dbo.t;
        GO
        CREATE VIEW dbo.vu AS SELECT 'x' AS u UNION ALL SELECT a FROM dbo.t;
        GO
        CREATE FUNCTION dbo.scalar_of(@x varchar(9)) RETURNS varchar(9) AS BEGIN RETURN @x END;
        GO
        CREATE FUNCTION dbo.inline_of(@x varchar(9)) RETURNS TABLE AS RETURN SELECT @x AS p, a, k FROM dbo.t;
        GO
        CREATE FUNCTION dbo.table_of() RETURNS @r TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, d varchar(9)) AS BEGIN RETURN END;
        """;

    /// <summary>What every statement reads, so that each expression below can stand on either side.</summary>
    private const string From = """
         FROM dbo.t AS t CROSS JOIN dbo.vw AS vw CROSS JOIN dbo.vu AS vu CROSS JOIN dbo.inline_of('x') AS f CROSS JOIN dbo.table_of() AS g
        """;

    /// <summary>Strings of each strength, each way haruspex follows one.</summary>
    private static readonly string[] Strings =
    [
        "'x'", "N'x'", "NULL", "t.a", "t.k", "t.n", "t.d", "t.dd", "t.u", "t.u0", "t.un", "t.m", "t.ca", "t.ci", "t.id", "t.on_day", "t.v",
        "t.a COLLATE Latin1_General_CS_AS", "'x' COLLATE Latin1_General_CI_AI", "t.d COLLATE DATABASE_DEFAULT", "vw.a", "vw.l", "vw.e", "vw.kx", "vu.u", "f.p", "f.a", "g.a", "g.d",
        "dbo.scalar_of(t.a)", "UPPER(t.a)", "LEFT(t.k, 2)", "CAST(t.a AS nvarchar(9))", "CONVERT(varchar(9), t.k)", "CAST(t.id AS varchar(9))", "(t.a + 'x')", "('x' + t.n)", "ISNULL(t.a, t.k)", "ISNULL('x', t.k)",
        "NULLIF(t.a, 'x')", "COALESCE('x', t.k)", "CASE WHEN t.id = 1 THEN t.a ELSE 'x' END", "IIF(t.id = 1, 'x', 'y')", "CHOOSE(t.id, t.k, 'x')", "(SELECT TOP (1) i.k FROM dbo.t AS i)", "DB_NAME()",
        "FORMAT(t.id, t.a)", "REPLACE('x', t.k, 'y')", "TRIM(t.a)", "RTRIM(t.k)", "SUBSTRING(t.a, 1, 2)", "REVERSE(t.k)", "REPLICATE(t.a, 2)", "STUFF(t.a, 1, 1, 'x')", "CONCAT(t.a, 'x')", "QUOTENAME(t.k)",
        "JSON_VALUE(t.a, '$.x')", "CHAR(65)", "NCHAR(65)", "STR(t.id)", "SPACE(2)", "DATENAME(month, t.on_day)", "SOUNDEX(t.a)", "TRANSLATE(t.a, 'x', 'y')", "ERROR_MESSAGE()", "OBJECT_NAME(t.id)",
        "PARSENAME(t.a, 1)", "FORMATMESSAGE(t.a)", "STRING_ESCAPE(t.k, 'json')", "MAX(t.a) OVER ()", "LAG(t.k, 1) OVER (ORDER BY t.id)", "CONCAT(t.a, t.k)", "CONCAT(t.a, t.n)", "CAST(t.v AS varchar(9))",
    ];

    /// <summary>What each of <see cref="Strings"/> is set beside, on either side.</summary>
    private static readonly string[] Beside = ["'x'", "t.a", "t.k", "t.n", "t.d", "t.u0", "'x' COLLATE Latin1_General_CS_AS"];

    /// <summary>The places where two strings meet, as a select list's column.</summary>
    private static readonly string[] Places =
    [
        "CASE WHEN {0} = {1} THEN 1 END", "CASE WHEN {0} <> {1} THEN 1 END", "CASE WHEN {0} > {1} THEN 1 END", "CASE WHEN {0} LIKE {1} THEN 1 END", "CASE WHEN {0} IN ('y', {1}) THEN 1 END",
        "CASE WHEN {0} BETWEEN 'a' AND {1} THEN 1 END", "CASE WHEN {0} BETWEEN {1} AND 'z' THEN 1 END", "CASE WHEN 'x' BETWEEN {0} AND {1} THEN 1 END", "CASE WHEN {0} IN (SELECT {1}) THEN 1 END",
        "CASE WHEN {0} = ANY (SELECT {1}) THEN 1 END", "CASE {0} WHEN {1} THEN 1 END", "NULLIF({0}, {1})", "{0} + {1}", "CASE WHEN t.id = 1 THEN {0} ELSE {1} END", "IIF(t.id = 1, {0}, {1})", "COALESCE({0}, {1})",
        "CHOOSE(t.id, {0}, {1})", "ISNULL({0}, {1})", "CHARINDEX({0}, {1})", "PATINDEX({0}, {1})", "REPLACE({0}, {1}, 'y')", "REPLACE({0}, 'y', {1})", "TRANSLATE({0}, {1}, 'y')", "STUFF({0}, 1, 1, {1})",
        "DIFFERENCE({0}, {1})", "TRIM({0} FROM {1})", "FORMAT(t.id, {0}, {1})", "CONCAT({0}, {1})", "JSON_VALUE({0}, {1})",
        "(SELECT TOP (1) q.c FROM (VALUES ({0}), ({1})) AS q (c))", "(SELECT COUNT(*) FROM (SELECT {0} AS c UNION SELECT {1}) AS q)", "(SELECT COUNT(*) FROM (SELECT {0} AS c UNION ALL SELECT {1}) AS q)",
        "(SELECT COUNT(*) FROM (SELECT {0} AS c EXCEPT SELECT {1}) AS q)", "(SELECT COUNT(*) FROM (SELECT {0} AS c INTERSECT SELECT {1}) AS q)",
    ];

    /// <summary>
    /// The errors haruspex says nothing of here (docs/decisions/0257-strings-whose-collations-conflict-refuse-their-module.md): those of a string left without a collation, and of what isn't
    /// a collation's fault, a path that isn't a literal's, characters of a <c>max</c> type or a window function in a <c>VALUES</c> list.
    /// </summary>
    private static readonly string?[] NotSaid = ["446", "451", "456", "4191", "5335", "536", "13607", "4108"];

    /// <summary>
    /// Whether haruspex may miss that a statement is refused with 457: one that reads a string left without a collation, or a <c>JSON_VALUE</c> of a value whose exact type isn't known, which
    /// may be a <c>max</c> one.
    /// </summary>
    private static bool MayMiss(string statement) => statement.Contains("CONCAT(t.a, t.", StringComparison.Ordinal) || statement.StartsWith("SELECT JSON_VALUE(", StringComparison.Ordinal);

    /// <summary>
    /// Two collations that differ in <c>_UTF8</c> alone beside a national string, cast from one or given to a function that makes them national. The server refuses some of these, of which haruspex says nothing.
    /// </summary>
    private static readonly string[] MayBeOne =
    [
        .. from call in new[] { "REPLACE({0}, {1}, {2})", "TRANSLATE({0}, {1}, {2})", "{0} + {1} + {2}", "COALESCE({0}, {1}, {2})", "CONCAT({0}, {1}, {2})", "CASE WHEN {0} IN ({1}, {2}) THEN 1 END", "CASE WHEN {0} BETWEEN {1} AND {2} THEN 1 END", "CASE WHEN {0} LIKE {1} ESCAPE {2} THEN 1 END", "(SELECT COUNT(*) FROM (SELECT {0} AS c UNION SELECT {1} UNION SELECT {2}) AS q)" }
           from three in new[] { ("t.u", "t.u0", "N'x'"), ("t.u", "N'x'", "t.u0"), ("N'x'", "t.u", "t.u0"), ("t.u", "t.u0", "t.un"), ("t.u", "t.un", "t.u0") }
           select string.Format(CultureInfo.InvariantCulture, call, three.Item1, three.Item2, three.Item3),
        .. from name in new[] { "Latin1_General_100_CI_AI_SC", "Latin1_General_100_CI_AI_SC_UTF8" }
           from other in new[] { "t.u", "t.u0", "t.d COLLATE Latin1_General_100_CI_AI_SC_UTF8", "t.d COLLATE Latin1_General_100_CI_AI_SC" }
           select $"CASE WHEN CAST(t.un COLLATE {name} AS varchar(9)) = {other} THEN 1 END",
        .. from call in new[] { "JSON_MODIFY({0}, '$.x', {1})", "JSON_QUERY({0}, {1})", "QUOTENAME({0}, {1})", "STRING_ESCAPE({0}, {1})" }
           from pair in new[] { ("t.d COLLATE Latin1_General_100_CI_AI_SC_UTF8", "t.d COLLATE Latin1_General_100_CI_AI_SC"), ("t.u", "t.u0") }
           select string.Format(CultureInfo.InvariantCulture, call, pair.Item1, pair.Item2),
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_is_refused_for_the_collations_of_two_strings_as_haruspex_warns(int level)
    {
        // Every pair at one level; at the others each string beside two, which is enough to see a level that differs.
        var beside = level == 170 ? Beside : ["t.a", "t.k"];
        List<string> statements =
        [
            .. from place in Places
               from one in Strings
               from other in beside
               from pair in new[] { (one, other), (other, one) }.Distinct()
               select $"SELECT {string.Format(CultureInfo.InvariantCulture, place, pair.Item1, pair.Item2)} AS r{From.Trim('\n')};",
        ];
        statements.AddRange(MayBeOne.Select(m => $"SELECT {m} AS r{From.Trim('\n')};"));
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
        var wrong = new List<string>();
        var missed = new List<string>();
        for (var i = 0; i < statements.Count; i++)
        {
            var said = warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"));
            if (said == errors[i] || (said == "257 or 260" && errors[i] is "257" or "260"))
                continue;
            (said is null ? missed : wrong).Add($"{statements[i][..statements[i].IndexOf(" FROM dbo.t AS t CROSS", StringComparison.Ordinal)]} haruspex {said ?? "says nothing"}, SQL Server {errors[i] ?? "takes it"}");
        }

        var unsaid = missed.Where(m => !MayBeOne.Any(o => m.StartsWith($"SELECT {o} AS r", StringComparison.Ordinal)) && !NotSaid.Any(e => m.EndsWith($"SQL Server {e}", StringComparison.Ordinal)) && !(m.EndsWith("SQL Server 457", StringComparison.Ordinal) && MayMiss(m))).ToList();
        Assert.True(
            wrong.Count + unsaid.Count == 0,
            $"Of {statements.Count} at {level}, {wrong.Count} are warned of wrongly:\n{string.Join('\n', wrong)}\nand {unsaid.Count} aren't warned of:\n{string.Join('\n', unsaid)}");
        Assert.Contains("468", errors);
        Assert.Contains("457", errors);
        Assert.True(errors.Count(e => e is null) > statements.Count / 4);
    }

    /// <summary>Strings of each strength, for the queries of a set operation.</summary>
    private static readonly string[] Queried =
    [
        "'x'", "N'x'", "NULL", "t.a", "t.k", "t.n", "t.d", "t.u", "t.u0", "t.un", "t.m", "t.id", "t.a COLLATE DATABASE_DEFAULT", "t.d COLLATE Latin1_General_CI_AI", "N'x' COLLATE Latin1_General_CS_AS",
        "CONCAT(t.a, t.k)", "CAST(t.a AS char(30))", "t.m COLLATE Latin1_General_CS_AS", "CAST(t.d AS varchar(90)) COLLATE Latin1_General_CI_AI", "CAST(t.d AS nvarchar(9))",
    ];

    [Theory]
    // Of a window function where none may stand (4108) and a conflict beside it, the server gives the one that stands first, and haruspex says nothing.
    [InlineData("SELECT 1 AS r FROM dbo.t AS t WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1 AND t.a = t.k;", "4108", null)]
    [InlineData("SELECT 1 AS r FROM dbo.t AS t WHERE t.a = t.k AND ROW_NUMBER() OVER (ORDER BY t.id) = 1;", "468", null)]
    [InlineData("DELETE t FROM dbo.t AS t WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1 AND t.a = t.k;", "4108", null)]
    [InlineData("UPDATE t SET id = 1 FROM dbo.t AS t WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1 AND t.a = t.k;", "4108", null)]
    [InlineData("UPDATE t SET id = 1 FROM dbo.t AS t WHERE t.a = t.k AND ROW_NUMBER() OVER (ORDER BY t.id) = 1;", "468", null)]
    [InlineData("MERGE dbo.t AS t USING dbo.t AS s ON t.id = s.id WHEN MATCHED AND ROW_NUMBER() OVER (ORDER BY s.id) = 1 AND t.a = s.k THEN DELETE;", "4108", null)]
    [InlineData("INSERT INTO dbo.t (id, a) VALUES (ROW_NUMBER() OVER (ORDER BY (SELECT 1)), NULLIF('x' COLLATE Latin1_General_CI_AI, 'y' COLLATE Latin1_General_CS_AS));", "4108", null)]
    [InlineData("INSERT INTO dbo.t (id, a) VALUES (ROW_NUMBER() OVER (ORDER BY NULLIF('x' COLLATE Latin1_General_CI_AI, 'y' COLLATE Latin1_General_CS_AS)), 'x');", "468", null)]
    // A CTE that reads itself has its first query's string.
    [InlineData("WITH c (a) AS (SELECT t.a FROM dbo.t AS t UNION ALL SELECT c.a FROM c) SELECT 1 AS r FROM c JOIN dbo.t AS o ON c.a = o.k;", "468", "468")]
    [InlineData("WITH c (a) AS (SELECT t.a FROM dbo.t AS t UNION ALL SELECT c.a FROM c) SELECT 1 AS r FROM c JOIN dbo.t AS o ON c.a = o.a;", null, null)]
    public async Task A_statement_is_refused_as_haruspex_says_where_a_collation_isn_t_all_that_counts(string statement, string? error, string? named)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        var definition = $"CREATE PROCEDURE dbo.p0 AS {statement}";

        Assert.Equal(error, await RefusedModules.FirstError(session, definition, token));
        Assert.Equal(named, RefusedModules.Warned(Schema, [definition], 170).GetValueOrDefault("dbo.p0"));
    }

    /// <summary>The operations that give their first query's rows.</summary>
    private static readonly string[] KeepsFirst = ["EXCEPT", "INTERSECT"];

    /// <summary>What reads the string a set operation gives, <c>{0}</c>.</summary>
    private static readonly string[] ReadsResult =
    [
        "SELECT COUNT(*) AS r FROM ({0} UNION SELECT t.a FROM dbo.t AS t) AS q (c);", "SELECT COUNT(*) AS r FROM ({0} UNION SELECT t.d FROM dbo.t AS t) AS q (c);",
        "SELECT COUNT(*) AS r FROM ({0} UNION SELECT 'x' COLLATE Latin1_General_BIN) AS q (c);", "SELECT 1 AS r FROM dbo.t AS o WHERE o.k IN ({0});", "SELECT 1 AS r FROM dbo.t AS o WHERE o.u = ANY ({0});",
        "WITH q (c) AS ({0}) SELECT 1 AS r FROM q JOIN dbo.t AS o ON o.a = q.c;",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_except_and_an_intersect_give_their_first_query_s_string(int level)
    {
        List<string> statements =
        [
            .. from read in ReadsResult
               from operation in KeepsFirst
               from first in Queried
               from second in Queried
               select string.Format(CultureInfo.InvariantCulture, read, $"SELECT {first} FROM dbo.t AS t {operation} SELECT {second} FROM dbo.t AS t"),
        ];

        // Nothing is said of a string without a collation, of a national string beside one whose collation differs in _UTF8 alone, or of a NULL, which has no type
        // of its own and is converted where a literal isn't.
        static bool Unsaid(string statement, string? error) =>
            statement.Contains("CONCAT(", StringComparison.Ordinal)
            || (error == "468" && (statement.Contains("SELECT NULL FROM", StringComparison.Ordinal) || (statement.Contains("SELECT t.u FROM", StringComparison.Ordinal) && statement.Contains("SELECT t.un FROM", StringComparison.Ordinal))));

        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
        var wrong = new List<string>();
        for (var i = 0; i < statements.Count; i++)
        {
            var error = await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statements[i]}", token);
            var said = warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"));
            if (said != error && !(said is null && Unsaid(statements[i], error)))
                wrong.Add($"{statements[i]} haruspex {said ?? "says nothing"}, SQL Server {error ?? "takes it"}");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {statements.Count} differ at {level}:\n{string.Join('\n', wrong)}");
    }

    /// <summary>Strings of each strength, for the three of a <c>LIKE</c> with an <c>ESCAPE</c>.</summary>
    private static readonly string[] LikeStrings =
        ["t.a", "t.k", "t.d", "t.n", "'x'", "N'x'", "t.a COLLATE Latin1_General_BIN", "'x' COLLATE Latin1_General_CS_AS", "CONCAT(t.a, t.k)", "(t.a + t.n)"];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_like_combines_its_strings_and_its_escape_at_once(int level)
    {
        List<string> statements = [.. from first in LikeStrings from second in LikeStrings from third in LikeStrings select $"SELECT 1 AS r FROM dbo.t AS t WHERE {first} LIKE {second} ESCAPE {third};"];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
        var wrong = new List<string>();
        for (var i = 0; i < statements.Count; i++)
        {
            var error = await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statements[i]}", token);
            var said = warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"));

            // Nothing is said of a string without a collation.
            if (said != error && !(said is null && error is "4191" or "456"))
                wrong.Add($"{statements[i]} haruspex {said ?? "says nothing"}, SQL Server {error ?? "takes it"}");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {statements.Count} differ at {level}:\n{string.Join('\n', wrong)}");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_statement_is_refused_first_for_what_haruspex_names(int level)
    {
        const string Conflict = "NULLIF(t.a, t.k)";
        const string Combined = "t.a + t.k";
        const string Date = "CAST(1 AS date)";
        await RefusedModules.Compared(
            server,
            Schema,
            [
                // What a chain of one set operator combines at once, and what it doesn't.
                "SELECT a FROM dbo.t UNION SELECT k FROM dbo.t UNION SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT a FROM dbo.t UNION ALL SELECT k FROM dbo.t UNION ALL SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT a FROM dbo.t UNION SELECT k FROM dbo.t UNION SELECT 1;",
                "SELECT a FROM dbo.t UNION ALL SELECT k FROM dbo.t UNION ALL SELECT 1;",
                "SELECT a FROM dbo.t UNION ALL (SELECT k FROM dbo.t UNION SELECT 'x' COLLATE Latin1_General_BIN);",
                "SELECT a FROM dbo.t UNION SELECT k FROM dbo.t UNION ALL SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT a FROM dbo.t UNION ALL SELECT k FROM dbo.t UNION SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT a FROM dbo.t EXCEPT SELECT k FROM dbo.t EXCEPT SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT a FROM dbo.t INTERSECT SELECT k FROM dbo.t INTERSECT SELECT 'x' COLLATE Latin1_General_BIN;",
                "SELECT 'x' COLLATE Latin1_General_BIN EXCEPT (SELECT a FROM dbo.t UNION SELECT k FROM dbo.t);",
                "SELECT id, a FROM dbo.t UNION ALL SELECT id, k FROM dbo.t;",
                "SELECT on_day, a FROM dbo.t UNION ALL SELECT id, k FROM dbo.t;",
                "SELECT a, on_day FROM dbo.t UNION ALL SELECT k, id FROM dbo.t;",
                "SELECT on_day, a FROM dbo.t UNION SELECT id, k FROM dbo.t;",
                "SELECT a, on_day FROM dbo.t UNION SELECT k, id FROM dbo.t;",
                "SELECT on_day, a FROM dbo.t INTERSECT SELECT id, k FROM dbo.t;",
                "SELECT a, on_day FROM dbo.t INTERSECT SELECT k, id FROM dbo.t;",

                "SELECT x, a FROM dbo.t UNION SELECT x, k FROM dbo.t;",
                "SELECT a, x FROM dbo.t UNION SELECT k, x FROM dbo.t;",
                "SELECT x, a FROM dbo.t INTERSECT SELECT x, k FROM dbo.t;",
                "SELECT id, a FROM dbo.t UNION SELECT k FROM dbo.t;",
                "SELECT 1 AS r FROM (SELECT a, CAST(1 AS date) AS d FROM dbo.t UNION ALL SELECT k, on_day FROM dbo.t) AS q;",

                // Each with another refusal, both ways round.
                $"SELECT {Conflict} AS r, {Date} AS s FROM dbo.t AS t;",
                $"SELECT {Date} AS s, {Conflict} AS r FROM dbo.t AS t;",
                $"SELECT {Combined} AS r, {Date} AS s FROM dbo.t AS t;",
                $"SELECT {Date} AS s, {Combined} AS r FROM dbo.t AS t;",
                $"SELECT {Conflict} AS r, {Combined} AS s FROM dbo.t AS t;",
                $"SELECT {Combined} AS s, {Conflict} AS r FROM dbo.t AS t;",
                $"SELECT {Date} AS r FROM dbo.t AS t WHERE t.a = t.k;",
                "SELECT t.a + t.k AS r FROM dbo.t AS t WHERE t.a = t.k;",
                $"SELECT 1 AS r FROM dbo.t AS t JOIN dbo.t AS u ON u.a = t.k WHERE {Date} IS NULL;",
                "SELECT CASE t.a WHEN t.k THEN t.a + t.k END AS r FROM dbo.t AS t;",
                "SELECT CASE t.a WHEN 'x' THEN t.a + t.k WHEN t.k THEN 'y' END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (t.a + t.k, t.a) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (t.a, t.a + t.k) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k BETWEEN t.a AND t.a + t.k THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k BETWEEN t.a + t.k AND t.a THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (t.a + t.k, 'x', t.a, 'y') THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (t.a, 'x', t.a + t.k) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (t.a, CAST(1 AS date)) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.k IN (CAST(1 AS date), t.a) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE t.a WHEN 'x' THEN CAST(1 AS date) WHEN t.k THEN NULL END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.x = t.a THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.a IN ('y', t.x) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.a IN (t.x, t.k) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.a IN (t.k, t.x) THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT CASE WHEN t.x LIKE t.a THEN 1 END AS r FROM dbo.t AS t;",
                "SELECT t.id, COUNT(*) AS n FROM dbo.t AS t WHERE t.a = t.k GROUP BY t.a;",
                "SELECT t.id, NULLIF(t.a, MAX(t.k)) AS r FROM dbo.t AS t GROUP BY t.a;",
                "SELECT NULLIF(t.a, MAX(t.k)) AS r, t.id FROM dbo.t AS t GROUP BY t.a;",

                // Each place a statement reads a string in.
                "UPDATE t SET d = t.a + t.k FROM dbo.t AS t;",
                "UPDATE t SET d = 'x' FROM dbo.t AS t WHERE t.a = t.k;",
                "UPDATE dbo.t SET d = 'x' OUTPUT inserted.a + deleted.k WHERE id = 1;",
                "UPDATE dbo.t SET d = 'x' OUTPUT NULLIF(inserted.a, deleted.k) WHERE a + k = 'x';",
                "DELETE dbo.t OUTPUT NULLIF(deleted.a, deleted.k);",
                "INSERT dbo.t (id, a) SELECT id, a FROM dbo.t UNION ALL SELECT id, k FROM dbo.t;",
                "INSERT dbo.t (id, a) SELECT id, k FROM dbo.t;",
                "MERGE dbo.t AS t USING dbo.t AS s ON s.a = t.k WHEN MATCHED THEN DELETE;",
                "MERGE dbo.t AS t USING dbo.t AS s ON s.id = t.id WHEN MATCHED AND s.a = t.k THEN DELETE;",
                "DECLARE @v varchar(9) = 'x'; SELECT 1 AS r FROM dbo.t AS t WHERE t.a = @v AND t.k = @v;",
                "DECLARE @w TABLE (a varchar(9), k varchar(9) COLLATE Latin1_General_CS_AS); SELECT 1 AS r FROM @w AS w WHERE w.a = w.k;",
                "DECLARE @w TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, k varchar(9) COLLATE Latin1_General_CS_AS, CHECK (a = k)); SELECT 1 AS r;",
                "DECLARE @w TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, k varchar(9) COLLATE Latin1_General_CS_AS, c AS a + k); SELECT 1 AS r;",
                "DECLARE @w TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, k varchar(9) COLLATE Latin1_General_CS_AS, CHECK (a = 'x' AND k = 'x')); SELECT 1 AS r;",
                "WITH q AS (SELECT a, k FROM dbo.t) SELECT 1 AS r FROM q WHERE q.a = q.k;",
                "SELECT t.id FROM dbo.t AS t ORDER BY t.a + t.k;",
                "SELECT t.a FROM dbo.t AS t GROUP BY t.a, t.k HAVING t.a = t.k;",
                "IF EXISTS (SELECT 1 FROM dbo.t WHERE a = k) SELECT 1 AS r;",
                "CREATE TABLE #q (z varchar(9) COLLATE Latin1_General_CS_AS); SELECT 1 AS r FROM #q AS q JOIN dbo.t AS t ON t.a = q.z;",
                "SELECT s.value FROM dbo.t AS t CROSS APPLY OPENJSON(t.d) AS s WHERE s.value = t.a;",
                "SELECT p.x FROM (SELECT t.id, t.a, t.d FROM dbo.t AS t) AS s PIVOT (MAX(a) FOR d IN ([x])) AS p WHERE p.x = 'y';",
            ],
            level,
            10);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task Each_kind_of_module_is_refused_for_its_collations(int level)
    {
        string[] definitions =
        [
            "CREATE VIEW dbo.m0 AS SELECT id FROM dbo.t WHERE a = k;",
            "CREATE FUNCTION dbo.m1() RETURNS TABLE AS RETURN SELECT a + k AS r FROM dbo.t;",
            "CREATE FUNCTION dbo.m2() RETURNS @r TABLE (z int) AS BEGIN INSERT @r (z) SELECT id FROM dbo.t WHERE a = k; RETURN END;",
            "CREATE FUNCTION dbo.m3() RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.t WHERE a LIKE k) END;",
            "CREATE TRIGGER dbo.m4 ON dbo.t AFTER UPDATE AS SELECT 1 AS r FROM inserted AS i JOIN deleted AS d ON d.a = i.k;",
            "CREATE TRIGGER dbo.m5 ON dbo.t AFTER UPDATE AS SELECT i.a + i.k AS r FROM inserted AS i;",
            "CREATE TRIGGER dbo.m6 ON dbo.t AFTER UPDATE AS SELECT 1 AS r FROM inserted AS i JOIN deleted AS d ON d.a = i.a;",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, definitions, level);
        var errors = new List<string?>();
        foreach (var definition in definitions)
            errors.Add(await RefusedModules.FirstError(session, definition, token));

        Assert.Equal(["468", "457", "468", "468", "468", "457", null], errors);
        Assert.Equal(errors, definitions.Select((_, i) => warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}"))));
    }
}
