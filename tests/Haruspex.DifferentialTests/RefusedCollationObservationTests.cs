using System.Globalization;
using System.Text.RegularExpressions;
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
        CREATE VIEW dbo.vw AS SELECT id, a, 'x' AS l FROM dbo.t;
        GO
        CREATE VIEW dbo.vk AS SELECT k + 'x' AS kx FROM dbo.t;
        GO
        CREATE VIEW dbo.vu AS SELECT 'x' AS u UNION ALL SELECT a FROM dbo.t;
        GO
        CREATE FUNCTION dbo.scalar_of(@x varchar(9)) RETURNS varchar(9) AS BEGIN RETURN @x END;
        GO
        CREATE FUNCTION dbo.inline_of(@x varchar(9)) RETURNS TABLE AS RETURN SELECT @x AS p, a FROM dbo.t;
        GO
        CREATE TABLE dbo.te (e varchar(20) COLLATE Latin1_General_CI_AI NULL);
        GO
        CREATE TABLE dbo.g (a varchar(9) COLLATE Latin1_General_CI_AI, d varchar(9));
        GO
        CREATE VIEW dbo.doubted AS SELECT id, a, 'x' AS l, k COLLATE Latin1_General_CI_AI AS e, k + 'x' AS kx FROM dbo.t;
        GO
        CREATE FUNCTION dbo.doubted_inline(@x varchar(9)) RETURNS TABLE AS RETURN SELECT @x AS p, a, k + 'x' AS kx, k COLLATE Latin1_General_CI_AI AS e FROM dbo.t;
        GO
        CREATE FUNCTION dbo.listed_inline(@x varchar(9)) RETURNS TABLE AS RETURN SELECT @x AS p, a, k FROM dbo.t;
        GO
        CREATE VIEW dbo.listed AS SELECT a, k FROM dbo.t;
        GO
        CREATE FUNCTION dbo.doubted_table() RETURNS @r TABLE (a varchar(9) COLLATE Latin1_General_CI_AI, d varchar(9)) AS BEGIN RETURN END;
        """;

    /// <summary>What the strings are columns of besides the table, by the name each is read by: all surely created, since each view and function reads strings of one collation.</summary>
    private static readonly (string Name, string Source)[] Others =
    [
        ("vw", "dbo.vw AS vw"), ("vk", "dbo.vk AS vk"), ("te", "dbo.te AS te"), ("vu", "dbo.vu AS vu"), ("f", "dbo.inline_of('x') AS f"), ("g", "dbo.g AS g"),
    ];

    /// <summary>What a statement reads that has these expressions: the table, and those of the others that they name.</summary>
    private static string From(params string[] expressions) =>
        " FROM dbo.t AS t" + string.Concat(Others.Where(o => expressions.Any(e => Names(e, o.Name))).Select(o => " CROSS JOIN " + o.Source));

    private static bool Names(string expression, string source) => Regex.IsMatch(expression, $@"(?<![\w.]){source}\.");

    /// <summary>Strings of each strength, each way haruspex follows one.</summary>
    private static readonly string[] Strings =
    [
        "'x'", "N'x'", "NULL", "t.a", "t.k", "t.n", "t.d", "t.dd", "t.u", "t.u0", "t.un", "t.m", "t.ca", "t.ci", "t.id", "t.on_day", "t.v",
        "t.a COLLATE Latin1_General_CS_AS", "'x' COLLATE Latin1_General_CI_AI", "t.d COLLATE DATABASE_DEFAULT", "vw.a", "vw.l", "te.e", "vk.kx", "vu.u", "f.p", "f.a", "g.a", "g.d",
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
        List<string> expressions =
        [
            .. from place in Places
               from one in Strings
               from other in beside
               from pair in new[] { (one, other), (other, one) }.Distinct()
               select string.Format(CultureInfo.InvariantCulture, place, pair.Item1, pair.Item2),
            .. MayBeOne,
        ];
        List<string> statements = [.. expressions.Select(e => $"SELECT {e} AS r{From(e)};")];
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
            (said is null ? missed : wrong).Add($"SELECT {expressions[i]} AS r haruspex {said ?? "says nothing"}, SQL Server {errors[i] ?? "takes it"}");
        }

        var unsaid = missed.Where(m => !RefusedModules.MayHaveNoKnownType(m) && !MayBeOne.Any(o => m.StartsWith($"SELECT {o} AS r", StringComparison.Ordinal)) && !NotSaid.Any(e => m.EndsWith($"SQL Server {e}", StringComparison.Ordinal)) && !(m.EndsWith("SQL Server 457", StringComparison.Ordinal) && MayMiss(m))).ToList();
        Assert.True(
            wrong.Count + unsaid.Count == 0,
            $"Of {statements.Count} at {level}, {wrong.Count} are warned of wrongly:\n{string.Join('\n', wrong)}\nand {unsaid.Count} aren't warned of:\n{string.Join('\n', unsaid)}");
        Assert.Contains("468", errors);
        Assert.Contains("457", errors);
        Assert.True(errors.Count(e => e is null) > statements.Count / 4);
        Assert.True(warned.Count >= (level == 170 ? 10_600 : 3_450), $"{warned.Count} are warned of at {level}.");
    }

    /// <summary>Strings made of columns of two collations: without a collation, or refused where they are made.</summary>
    private static readonly string[] Without =
    [
        "CONCAT(t.a, t.k)", "CONCAT(t.a, t.n)", "CONCAT(t.a, ' ', t.k)", "CONCAT_WS(',', t.a, t.k)", "CONCAT_WS(',', t.a, t.n)", "QUOTENAME(t.a, t.k)", "STRING_ESCAPE(t.a, t.k)", "JSON_QUERY(t.a, t.k)",
        "JSON_MODIFY(t.a, '$.x', t.k)", "(t.a + t.n)", "(t.n + t.a)", "CASE WHEN t.id = 1 THEN t.a ELSE t.n END", "COALESCE(t.a, t.n)", "IIF(t.id = 1, t.a, t.n)", "CHOOSE(t.id, t.a, t.n)", "JSON_VALUE(t.n, t.a)",
        "(t.a + t.n + 'x')", "(t.a + STRING_ESCAPE(t.k, 'json'))", "CAST(CONCAT(t.a, t.k) AS nvarchar(9))", "REPLICATE(CONCAT(t.a, t.k), 2)", "REPLICATE(CONCAT(t.a, t.n), 2)", "CONCAT(CONCAT(t.a, t.n), 'x')", "CONCAT(CONCAT(t.a, t.k), 'x')",
        "ISNULL(CONCAT(t.a, t.n), 'x')", "ISNULL(CONCAT(t.a, t.k), 'x')", "QUOTENAME(CONCAT(t.a, t.n))", "(SELECT TOP (1) CONCAT(i.a, i.n) FROM dbo.t AS i)", "COALESCE(CONCAT(t.a, t.n), 'x')", "(CONCAT(t.a, t.n) + t.k)",
        "UPPER(CONCAT(t.a, t.k))", "NULLIF(CONCAT(t.a, t.n), 'x')", "(CONCAT(t.a, t.n) COLLATE Latin1_General_BIN)", "(CONCAT(t.a, t.k) COLLATE Latin1_General_BIN)", "CASE WHEN t.id = 1 THEN CONCAT(t.a, t.n) END",
        "CASE WHEN t.id = 1 THEN CONCAT(t.a, t.k) END", "CONCAT(t.a, t.k COLLATE Latin1_General_BIN)", "CONCAT(t.a, vw.a)", "(t.a + t.k)", "CONCAT(t.u, t.u0)", "MAX(CONCAT(t.a, t.n)) OVER ()", "LAG(CONCAT(t.a, t.n), 1) OVER (ORDER BY t.id)",
    ];

    /// <summary>What reads such a string: whole statements but for what they read.</summary>
    private static readonly string[] Read =
    [
        "SELECT {0} AS r", "SELECT t.id, {0}", "SELECT DISTINCT {0} AS r", "SELECT TOP (1) {0} AS r INTO #x", "SELECT UPPER({0}) AS r", "SELECT LOWER({0}) AS r", "SELECT LEN({0}) AS r", "SELECT LEFT({0}, 2) AS r",
        "SELECT RIGHT({0}, 2) AS r", "SELECT SUBSTRING({0}, 1, 2) AS r", "SELECT LTRIM({0}) AS r", "SELECT RTRIM({0}) AS r", "SELECT TRIM({0}) AS r", "SELECT TRIM('x' FROM {0}) AS r", "SELECT REVERSE({0}) AS r",
        "SELECT REPLICATE({0}, 2) AS r", "SELECT STUFF({0}, 1, 1, 'x') AS r", "SELECT STUFF('x', 1, 1, {0}) AS r", "SELECT REPLACE({0}, 'x', 'y') AS r", "SELECT REPLACE('x', {0}, 'y') AS r", "SELECT REPLACE('x', 'y', {0}) AS r",
        "SELECT TRANSLATE({0}, 'x', 'y') AS r", "SELECT CHARINDEX('x', {0}) AS r", "SELECT CHARINDEX({0}, t.a) AS r", "SELECT PATINDEX('x', {0}) AS r", "SELECT UNICODE({0}) AS r", "SELECT ASCII({0}) AS r", "SELECT SOUNDEX({0}) AS r",
        "SELECT ISNUMERIC({0}) AS r", "SELECT DATALENGTH({0}) AS r", "SELECT CHECKSUM({0}) AS r", "SELECT QUOTENAME({0}) AS r", "SELECT JSON_VALUE({0}, '$.x') AS r", "SELECT FORMAT(t.id, {0}) AS r", "SELECT dbo.scalar_of({0}) AS r",
        "SELECT CAST({0} AS varchar(9)) AS r", "SELECT CAST({0} AS char(9)) AS r", "SELECT CAST({0} AS varchar(max)) AS r", "SELECT CAST({0} AS nvarchar(9)) AS r", "SELECT CAST({0} AS nvarchar(max)) AS r", "SELECT CAST({0} AS int) AS r",
        "SELECT CONVERT(varchar(9), {0}) AS r", "SELECT TRY_CAST({0} AS varchar(9)) AS r", "SELECT CAST({0} AS varbinary(9)) AS r", "SELECT {0} + 'x' AS r", "SELECT 'x' + {0} AS r", "SELECT {0} + N'x' AS r", "SELECT {0} + t.k AS r",
        "SELECT {0} + 1 AS r", "SELECT CONCAT({0}, 'x') AS r", "SELECT CONCAT({0}, 'x' COLLATE Latin1_General_BIN) AS r", "SELECT ISNULL({0}, 'x') AS r", "SELECT ISNULL('x', {0}) AS r", "SELECT COALESCE({0}, 'x') AS r",
        "SELECT COALESCE('x', {0}) AS r", "SELECT COALESCE({0}, 'x' COLLATE Latin1_General_BIN) AS r", "SELECT NULLIF({0}, 'x') AS r", "SELECT NULLIF('x', {0}) AS r", "SELECT CASE WHEN t.id = 1 THEN {0} END AS r",
        "SELECT CASE WHEN t.id = 1 THEN {0} ELSE 'x' END AS r", "SELECT IIF(t.id = 1, 'x', {0}) AS r", "SELECT CASE {0} WHEN 'x' THEN 1 END AS r", "SELECT CASE WHEN {0} IS NULL THEN 1 END AS r", "SELECT CASE WHEN {0} IS NOT NULL THEN 1 END AS r",
        "SELECT CASE WHEN {0} = 'x' THEN 1 END AS r", "SELECT CASE WHEN {0} = t.a THEN 1 END AS r", "SELECT CASE WHEN t.d > {0} THEN 1 END AS r", "SELECT CASE WHEN {0} = 'x' COLLATE Latin1_General_BIN THEN 1 END AS r",
        "SELECT CASE WHEN {0} > 'x' COLLATE Latin1_General_BIN THEN 1 END AS r", "SELECT CASE WHEN {0} <> 'x' COLLATE Latin1_General_BIN THEN 1 END AS r", "SELECT CASE WHEN {0} = t.id THEN 1 END AS r", "SELECT CASE WHEN {0} LIKE 'x' THEN 1 END AS r",
        "SELECT CASE WHEN t.a LIKE {0} THEN 1 END AS r", "SELECT CASE WHEN {0} LIKE 'x' COLLATE Latin1_General_BIN THEN 1 END AS r", "SELECT CASE WHEN {0} IN ('x', 'y') THEN 1 END AS r", "SELECT CASE WHEN 'x' IN ('y', {0}) THEN 1 END AS r",
        "SELECT CASE WHEN {0} IN ('x' COLLATE Latin1_General_BIN) THEN 1 END AS r", "SELECT CASE WHEN {0} IN ('x', 'x' COLLATE Latin1_General_BIN) THEN 1 END AS r", "SELECT CASE WHEN {0} BETWEEN 'a' AND 'b' THEN 1 END AS r", "SELECT CASE WHEN 'x' IN (SELECT {0}) THEN 1 END AS r",
        "SELECT CASE WHEN 'x' = ANY (SELECT {0}) THEN 1 END AS r", "SELECT CASE WHEN {0} IS DISTINCT FROM 'x' THEN 1 END AS r", "SELECT CASE WHEN EXISTS (SELECT {0}) THEN 1 END AS r", "SELECT (SELECT {0}) AS r",
        "SELECT (SELECT {0} AS z FOR JSON PATH) AS r", "SELECT (SELECT {0} AS z FOR XML PATH) AS r", "SELECT q.c AS r FROM (SELECT {0} AS c", "SELECT 1 AS r FROM (SELECT {0} AS c", "SELECT * FROM (SELECT {0} AS c", "DECLARE @v varchar(9); SELECT @v = {0}",
        "DECLARE @v nvarchar(9); SELECT @v = {0}", "DECLARE @v int; SELECT @v = {0}", "DECLARE @v varchar(9); SET @v = (SELECT TOP (1) {0}", "DECLARE @v varchar(9) = (SELECT TOP (1) {0}",
    ];

    /// <summary>What reads such a string after the statement's <c>FROM</c>.</summary>
    private static readonly string[] ReadAfter =
    [
        "SELECT t.id{1} ORDER BY {0}", "SELECT {0} AS r{1} ORDER BY r", "SELECT {0} AS r{1} FOR JSON PATH", "SELECT {0} AS r{1} FOR XML RAW", "SELECT {0} AS r{1} FOR XML RAW, TYPE", "SELECT 1 AS r{1} WHERE {0} = 'x'", "SELECT 1 AS r{1} WHERE LEN({0}) = 1",
        "SELECT {0} AS r{1} UNION ALL SELECT 'x'", "SELECT 'x'{1} UNION ALL SELECT N'x' UNION ALL SELECT {0}{1}", "SELECT {0} AS r{1} UNION ALL SELECT t.k{1}", "SELECT {0} AS r{1} UNION SELECT 'x'", "SELECT {0} AS r{1} UNION ALL SELECT 'x' COLLATE Latin1_General_BIN",
        "SELECT {0} AS r{1} UNION ALL SELECT 1", "SELECT 'x'{1} UNION ALL SELECT {0}{1}", "SELECT t.k{1} UNION ALL SELECT {0}{1}", "SELECT t.n{1} UNION ALL SELECT {0}{1}", "SELECT 'x' UNION SELECT {0}{1}",
        "SELECT {0} AS r{1} INTERSECT SELECT 'x'", "SELECT {0} AS r{1} EXCEPT SELECT 'x'", "SELECT CASE t.id WHEN 1 THEN t.k WHEN 2 THEN 'x' ELSE {0} END AS r{1}", "SELECT CASE t.id WHEN 1 THEN {0} ELSE t.k END AS r{1}",
        "SELECT CASE t.id WHEN 1 THEN t.a WHEN 2 THEN t.k ELSE {0} END AS r{1}", "SELECT COALESCE(t.k, {0}){1}", "SELECT COALESCE(N'x', {0}){1}", "SELECT N'x' + {0}{1}", "SELECT t.k + {0}{1}", "SELECT COALESCE('x', {0}, 'y'){1}",
        "SELECT CASE WHEN t.id = 1 THEN NULL ELSE {0} END{1}", "SELECT CASE t.id WHEN 1 THEN 'x' WHEN 2 THEN N'x' ELSE {0} END{1}", "SELECT CASE t.id WHEN 1 THEN N'x' WHEN 2 THEN 'x' ELSE {0} END{1}",
        "SELECT 'x' + N'x' + {0}{1}", "SELECT COALESCE('x', N'x', {0}){1}", "SELECT CASE t.id WHEN 1 THEN 1 WHEN 2 THEN 'x' ELSE {0} END{1}", "SELECT COALESCE('x' COLLATE Latin1_General_BIN, 'x', {0}){1}",
        "SELECT 'x' INTERSECT SELECT {0}{1}", "SELECT 'x' EXCEPT SELECT {0}{1}", "SELECT N'x' UNION SELECT {0}{1}", "SELECT {0}{1} UNION SELECT N'x'", "SELECT {0}{1} UNION SELECT t.k{1}", "SELECT t.k{1} UNION SELECT {0}{1}",
        "SELECT 'x' UNION SELECT 'y' UNION SELECT {0}{1}", "SELECT {0}{1} UNION SELECT 1", "SELECT {0}{1} INTERSECT SELECT 1", "SELECT 'x' COLLATE Latin1_General_BIN UNION SELECT {0}{1}",
        "SELECT {0}{1} INTERSECT SELECT 'x' COLLATE Latin1_General_BIN", "SELECT {0} AS r{1} WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1", "SELECT DISTINCT {0} AS r{1} WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1",
        "SELECT 'x' UNION ALL SELECT {0}{1} WHERE ROW_NUMBER() OVER (ORDER BY t.id) = 1",
        "SELECT t.a{1} UNION ALL SELECT t.n{1}", "SELECT NULL + {0}{1}", "SELECT {0} + NULL{1}", "SELECT CASE WHEN t.a IN (t.k, {0}) THEN 1 END{1}", "SELECT CASE WHEN t.a IN ({0}, t.k) THEN 1 END{1}", "SELECT dbo.scalar_of({0}) + t.a{1}", "WITH q AS (SELECT {0} AS c{1}) SELECT q.c FROM q", "WITH q AS (SELECT {0} AS c{1}) SELECT 1 AS r FROM q", "WITH q AS (SELECT {0} AS c{1}) SELECT UPPER(q.c) AS r FROM q",
        "INSERT dbo.t (id, d) SELECT 1, {0}{1}", "INSERT dbo.t (id, n) SELECT 1, {0}{1}", "DECLARE c CURSOR FOR SELECT {0} AS r{1}", "IF EXISTS (SELECT {0}{1}) SELECT 1 AS r", "IF (SELECT TOP (1) {0}{1}) = 'x' SELECT 1 AS r",
    ];

    /// <summary>What reads such a string over groups.</summary>
    private static readonly string[] ReadGrouped =
    [
        "SELECT MAX({0}) AS r", "SELECT MIN({0}) AS r", "SELECT STRING_AGG({0}, ',') AS r", "SELECT COUNT({0}) AS r", "SELECT COUNT(DISTINCT {0}) AS r", "SELECT COUNT(*) AS r{1} GROUP BY {0}", "SELECT {0} AS r{1} GROUP BY {0}",
    ];

    /// <summary>
    /// Whether haruspex may say nothing of a refusal: a window function in a <c>WHERE</c> (4108), a column beside its group (8120), an aggregate over a window, what an <c>INSERT</c> stores, a
    /// <c>UNION</c> whose first error depends on more than was observed, a <c>CASE</c> of two columns before the string, and anything over a scalar function, which may not be created.
    /// </summary>
    private static bool Unsaid(string reader, string value, string error) =>
        error is "4108" or "8120" || reader.Contains("dbo.scalar_of(", StringComparison.Ordinal) || value.StartsWith("MAX(", StringComparison.Ordinal) || reader.StartsWith("INSERT", StringComparison.Ordinal) || reader.Contains(" UNION SELECT", StringComparison.Ordinal)
        || (error == "456" && reader.Contains(" INTERSECT SELECT ", StringComparison.Ordinal)) || reader.Contains("THEN t.a WHEN 2 THEN t.k", StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT {0} AS r, LEN(t.a, 1) AS s FROM dbo.t AS t;", "451", "174")]
    [InlineData("SELECT {0} AS r, 1 COLLATE Latin1_General_BIN AS s FROM dbo.t AS t;", "451", "447")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t;", "451", "451")]
    [InlineData("SELECT DISTINCT {0} AS r, LEN(t.a, 1) AS s FROM dbo.t AS t;", "446", "174")]
    [InlineData("SELECT DISTINCT {0} AS r, 1 AS s FROM dbo.t AS t;", "446", "446")]
    [InlineData("SELECT {0} AS r, LEN(t.a, 1) AS s FROM dbo.t AS t INTERSECT SELECT 'x', 1;", "4191", "174")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t INTERSECT SELECT 'x', LEN('x', 1);", "4191", "174")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t INTERSECT SELECT 'x', 1;", "4191", "4191")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t EXCEPT SELECT 'x', LEN('x', 1);", "4191", "174")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t EXCEPT SELECT 'x', 1;", "4191", "4191")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t UNION SELECT 'x', LEN('x', 1);", "5335", "174")]
    [InlineData("SELECT {0} AS r, 1 AS s FROM dbo.t AS t UNION SELECT 'x', 1;", "5335", "5335")]
    public async Task Another_error_comes_before_a_late_one_which_is_given_without_it(string statement, string named, string first)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);
        var definition = "CREATE PROCEDURE dbo.p0 AS " + string.Format(CultureInfo.InvariantCulture, statement, "CONCAT(t.a, t.k)");

        Assert.Equal(first, await RefusedModules.FirstError(session, definition, token));
        var alone = definition.Replace("LEN(t.a, 1)", "LEN(t.a)", StringComparison.Ordinal).Replace("LEN('x', 1)", "LEN('x')", StringComparison.Ordinal).Replace("1 COLLATE Latin1_General_BIN", "1", StringComparison.Ordinal);
        Assert.Equal(named, await RefusedModules.FirstError(session, alone, token));
        Assert.Contains(
            $"which SQL Server refuses (error {named}), so the procedure cannot be created",
            Assert.Single(RefusedModules.Messages(Schema, [definition], 170)),
            StringComparison.Ordinal);
    }

    /// <summary>What a string is converted to: a type that needs its collation, or doesn't.</summary>
    private static readonly string[] ConvertedTo =
    [
        "int", "bigint", "smallint", "tinyint", "float", "real", "money", "smallmoney", "uniqueidentifier", "date", "datetime", "datetime2", "smalldatetime", "time", "datetimeoffset", "bit", "decimal(9, 2)",
        "numeric(9, 2)", "varchar(9)", "nvarchar(9)", "char(9)",
    ];

    /// <summary>A string without a collation that isn't national, and one that is.</summary>
    private static readonly string[] EitherWithout = ["CONCAT(t.a, t.k)", "(t.a + t.n)"];

    /// <summary>What converts one.</summary>
    private static readonly string[] Converting =
    [
        "DECLARE @v {0}; SELECT @v = {1} FROM dbo.t AS t;", "DECLARE @v {0}; SET @v = (SELECT TOP (1) {1} FROM dbo.t AS t);", "DECLARE @v {0} = (SELECT TOP (1) {1} FROM dbo.t AS t);",
        "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE @v = {1};", "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE {1} < @v;", "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE @v IN ({1});",
        "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE @v BETWEEN {1} AND {1};", "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE @v IS DISTINCT FROM {1};", "DECLARE @v {0}; SELECT 1 AS r FROM dbo.t AS t WHERE {1} LIKE @v;",
        "DECLARE @v {0}; SELECT NULLIF(@v, {1}) AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT CASE @v WHEN {1} THEN 1 END AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT DATALENGTH(CASE WHEN t.id = 1 THEN @v ELSE {1} END) AS r FROM dbo.t AS t;",
        "DECLARE @v {0}; SELECT DATALENGTH(CASE t.id WHEN 1 THEN t.a WHEN 2 THEN {1} ELSE @v END) AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT DATALENGTH(COALESCE(@v, {1})) AS r FROM dbo.t AS t;",
        "DECLARE @v {0}; SELECT DATALENGTH(ISNULL(@v, {1})) AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT DATALENGTH(ISNULL({1}, @v)) AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT DATALENGTH(@v + {1}) AS r FROM dbo.t AS t;",
        "DECLARE @v {0}; SELECT DATALENGTH({1} + @v) AS r FROM dbo.t AS t;", "DECLARE @v {0}; SELECT COUNT(*) AS r FROM (SELECT @v AS c UNION ALL SELECT {1} FROM dbo.t AS t) AS q;",
        "DECLARE @v {0}; SELECT DATALENGTH(LEAD(t.id) OVER (ORDER BY t.id)) AS r FROM dbo.t AS t WHERE @v = {1};",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_is_refused_for_a_string_without_a_collation_only_where_its_type_needs_one(int level)
    {
        List<string> statements =
        [
            .. from form in Converting
               from type in ConvertedTo
               from value in EitherWithout
               select string.Format(CultureInfo.InvariantCulture, form, type, value),
            .. from first in LikeStrings
               from second in LikeStrings
               from third in LikeStrings
               select $"SELECT 1 AS r FROM dbo.t AS t WHERE {first} LIKE {second} ESCAPE {third};",
        ];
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
            if (said != error && !(said is null && (error is "402" or "206" or "257" or "8114" || RefusedModules.MayHaveNoKnownType(statements[i]))))
                wrong.Add($"{statements[i]} haruspex {said ?? "says nothing"}, SQL Server {error ?? "takes it"}");
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {statements.Count} differ at {level}:\n{string.Join('\n', wrong)}");
        Assert.True(warned.Count >= 840, $"{warned.Count} are warned of at {level}.");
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
    // A $PARTITION counts for its own statement alone.
    [InlineData("SELECT $PARTITION.missing(1) AS y FROM dbo.t AS t; SELECT CONCAT(t.a, t.k) AS r FROM dbo.t AS t;", "451", "451")]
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

        // Nothing is said of a string without a collation beside a COLLATE or a number (456), of a national string beside one whose collation differs in _UTF8 alone, or of a NULL, which has no type
        // of its own and is converted where a literal isn't.
        static bool Unsaid(string statement, string? error) =>
            (error == "456" && statement.Contains("CONCAT(", StringComparison.Ordinal))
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
    [InlineData("468", "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.listed_inline('x') AS o WHERE t.k = o.a;")]
    [InlineData("468", "SELECT 1 AS r FROM dbo.listed AS o WHERE o.k = o.a;")]
    [InlineData(null, "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.listed AS o WHERE t.k = o.k AND t.a = o.a;")]
    public async Task What_lists_strings_of_two_collations_by_name_is_read_as_surely_created(string? error, string statement)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p0 AS {statement}", token));
        Assert.Equal(error, RefusedModules.Warned(Schema, [$"CREATE PROCEDURE dbo.p0 AS {statement}"], 170).GetValueOrDefault("dbo.p0"));
    }

    [Theory]
    [InlineData("468", "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.doubted AS o WHERE t.k = t.a;")]
    [InlineData("468", "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.doubted AS o WHERE t.k = o.e;")]
    [InlineData("468", "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.doubted_inline('x') AS o WHERE t.k = o.a;")]
    [InlineData("468", "SELECT 1 AS r FROM dbo.t AS t CROSS JOIN dbo.doubted_table() AS o WHERE t.k = o.a;")]
    [InlineData("451", "SELECT CONCAT(t.k, o.a) AS r FROM dbo.t AS t CROSS JOIN dbo.doubted AS o;")]
    [InlineData("451", "SELECT CONCAT(t.k, o.a) AS r FROM dbo.t AS t CROSS JOIN dbo.doubted_table() AS o;")]
    public async Task Nothing_is_said_of_collations_over_what_may_not_be_created(string error, string statement)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p0 AS {statement}", token));
        Assert.Empty(RefusedModules.Warned(Schema, [$"CREATE PROCEDURE dbo.p0 AS {statement}"], 170));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_statement_is_refused_first_for_what_reads_a_string_without_a_collation(int level)
    {
        const string None = "CONCAT(t.a, t.k)";
        const string National = "(t.a + t.n)";
        const string Date = "CAST(1 AS date)";
        await RefusedModules.Compared(
            server,
            Schema,
            [
                // A string the statement returns comes after anything else that is refused in it, and before the next statement.
                $"SELECT {None} AS r, {Date} AS s FROM dbo.t AS t;",
                $"SELECT {None} AS r, UPPER({National}) AS s FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t WHERE {Date} IS NULL;",
                $"SELECT {None} AS r FROM dbo.t AS t WHERE t.a = t.k;",
                $"SELECT {None} AS r FROM dbo.t AS t ORDER BY t.a + t.k;",
                $"SELECT {None} AS r, t.id FROM dbo.t AS t GROUP BY t.id;",
                $"SELECT {None} AS r, {None} AS r INTO #q FROM dbo.t AS t;",
                $"SELECT {None} INTO #q FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t; SELECT 1 AS r FROM dbo.t AS t WHERE t.a = t.k;",
                $"SELECT TOP (1.5) {None} AS r FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t UNION ALL SELECT t.id FROM dbo.t AS t WHERE t.a = t.k;",
                $"SELECT {National} AS r, t.a AS s FROM dbo.t AS t UNION ALL SELECT N'x', t.k FROM dbo.t AS t;",

                // Two that are refused, both ways round.
                $"SELECT UPPER({None}) AS r, {Date} AS s FROM dbo.t AS t;",
                $"SELECT {Date} AS s, UPPER({None}) AS r FROM dbo.t AS t;",
                $"SELECT {None} + 'x' AS r, NULLIF(t.a, t.k) AS s FROM dbo.t AS t;",
                $"SELECT NULLIF(t.a, t.k) AS s, {None} + 'x' AS r FROM dbo.t AS t;",
                $"SELECT CHECKSUM({None}) AS r, UPPER({None}) AS s FROM dbo.t AS t;",
                $"SELECT DISTINCT {None} AS r, UPPER({None}) AS s FROM dbo.t AS t;",
                $"SELECT DISTINCT {None} AS r FROM dbo.t AS t WHERE t.a = t.k;",
                $"SELECT DISTINCT {None} AS r FROM dbo.t AS t ORDER BY t.id;",
                $"SELECT REPLACE({None}, t.a, t.k) AS r FROM dbo.t AS t;",
                $"SELECT REPLACE(t.a, t.k, {None}) AS r FROM dbo.t AS t;",
                $"SELECT UPPER({None}) AS r, t.id FROM dbo.t AS t GROUP BY t.d;",
                $"SELECT 1 AS r FROM dbo.t AS t WHERE {None} = 'x' AND t.a = t.k;",
                $"SELECT 1 AS r FROM dbo.t AS t WHERE t.a = t.k AND {None} = 'x';",
                $"SELECT CASE WHEN {None} IN ({Date}, 'x') THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT CASE WHEN {None} IN ('x', {Date}) THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT CASE WHEN {None} = {Date} THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT CASE {None} WHEN 'x' THEN t.a + t.k END AS r FROM dbo.t AS t;",

                // Each place a statement reads one in.
                $"UPDATE t SET d = {None} + 'x' FROM dbo.t AS t;",
                $"UPDATE t SET d = 'x' FROM dbo.t AS t WHERE {None} = 'x';",
                $"UPDATE t SET id = UPPER({None}), a = {Date} FROM dbo.t AS t;",
                "UPDATE dbo.t SET d = 'x' OUTPUT UPPER(CONCAT(inserted.a, deleted.k)) WHERE a + n = 'x';",
                "DELETE dbo.t WHERE a + n LIKE 'x';",
                "INSERT dbo.t (id, d) SELECT id, UPPER(CONCAT(a, k)) FROM dbo.t;",
                "INSERT dbo.t (id, d) SELECT DISTINCT id, CONCAT(a, k) FROM dbo.t;",
                "MERGE dbo.t AS t USING dbo.t AS s ON s.a + s.n = t.d WHEN MATCHED THEN DELETE;",
                "MERGE dbo.t AS t USING dbo.t AS s ON s.id = t.id WHEN MATCHED THEN UPDATE SET d = 'x' + CONCAT(s.a, t.k);",
                $"SELECT t.d FROM dbo.t AS t GROUP BY t.d HAVING MAX({None}) = 'x';",
                $"SELECT 1 AS r FROM dbo.t AS t JOIN dbo.t AS u ON CONCAT(u.a, u.k) = t.d;",
                $"PRINT CONCAT('x' COLLATE Latin1_General_BIN, 'y');",
                $"SELECT 1 AS r FROM dbo.t AS t WHERE EXISTS (SELECT {National} INTERSECT SELECT 'x' COLLATE Latin1_General_BIN);",
                $"SELECT COALESCE(COALESCE({National}, 'x'), 'x') AS r FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t INTERSECT SELECT t.x FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t EXCEPT SELECT t.x FROM dbo.t AS t;",
                $"SELECT t.x FROM dbo.t AS t INTERSECT SELECT {None} FROM dbo.t AS t;",
                $"SELECT CASE WHEN t.x LIKE {None} THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT CASE WHEN {None} IN (t.x, 'x') THEN 1 END AS r FROM dbo.t AS t;",
            ],
            level,
            0);

        // What haruspex says nothing of (docs/decisions/0257).
        await RefusedModules.Compared(
            server,
            Schema,
            [
                $"WITH q AS (SELECT {None} AS c FROM dbo.t AS t) SELECT DISTINCT q.c FROM q;",
                $"SELECT q.c FROM (SELECT {None} AS c, 1 AS o FROM dbo.t AS t) AS q ORDER BY q.o;",
                $"SELECT TOP (1) {None} AS r FROM dbo.t AS t ORDER BY t.id OFFSET 1 ROWS;",
                $"UPDATE t SET d = {None} FROM dbo.t AS t;",
                "UPDATE dbo.t SET d = 'x' OUTPUT CONCAT(inserted.a, inserted.k);",
                "DELETE dbo.t OUTPUT CONCAT(deleted.a, deleted.k);",
                $"SELECT ROW_NUMBER() OVER (PARTITION BY {None} ORDER BY t.id) AS r FROM dbo.t AS t;",
                $"SELECT ROW_NUMBER() OVER (ORDER BY {None}) AS r FROM dbo.t AS t;",
                "SELECT s.value FROM dbo.t AS t CROSS APPLY STRING_SPLIT(CONCAT(t.a, t.k), ',') AS s;",
                $"SELECT JSON_VALUE(t.a, {National}) AS r FROM dbo.t AS t;",
                "SELECT (SELECT TOP (1) q.c FROM (VALUES (MAX(t.a) OVER ()), (t.n)) AS q (c)) AS r FROM dbo.t AS t;",
                $"SELECT CASE WHEN {None} = t.x THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT CASE WHEN {None} IN ('x', t.x) THEN 1 END AS r FROM dbo.t AS t;",
                $"SELECT {None} AS r FROM dbo.t AS t UNION SELECT t.x FROM dbo.t AS t;",
            ],
            level,
            0,
            "402", "446", "451", "456", "457", "4191", "4108", "10741");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_is_refused_for_what_reads_a_string_without_a_collation_as_haruspex_warns(int level)
    {
        static string Whole(string reader, string value) =>
            reader.Contains("{1}", StringComparison.Ordinal) ? string.Format(CultureInfo.InvariantCulture, reader, value, From(reader, value)) + ";"
            : string.Format(CultureInfo.InvariantCulture, reader, value) + From(reader, value) + (reader.Contains("FROM (SELECT", StringComparison.Ordinal) ? ") AS q" : reader.Contains("(SELECT TOP (1) {0}", StringComparison.Ordinal) ? ")" : "") + ";";
        List<(string Reader, string Value, string Statement)> cases =
        [
            .. from reader in Read.Concat(ReadAfter)
               from value in Without
               select (reader, value, Whole(reader, value)),
            .. from reader in ReadGrouped
               from value in Without.Where(w => !w.Contains(" OVER ", StringComparison.Ordinal) && !w.Contains("SELECT", StringComparison.Ordinal))
               select (reader, value, Whole(reader, value)),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, cases.Select((c, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {c.Statement}")), level);
        var wrong = new List<string>();
        var missed = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < cases.Count; i++)
        {
            var error = await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {cases[i].Statement}", token);
            var said = warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"));
            if (said is not null && said != error)
                wrong.Add($"{cases[i].Reader} || {cases[i].Value} haruspex {said}, SQL Server {error ?? "takes it"}");
            else if (said is null && error is not null && !Unsaid(cases[i].Reader, cases[i].Value, error) && !RefusedModules.MayHaveNoKnownType(cases[i].Statement))
                (missed.TryGetValue($"{cases[i].Reader} SQL Server {error}", out var some) ? some : missed[$"{cases[i].Reader} SQL Server {error}"] = []).Add(cases[i].Value);
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count} of {cases.Count} are warned of wrongly at {level}:\n{string.Join('\n', wrong)}\nMISSED\n{string.Join('\n', missed.Select(m => $"{m.Key}: {string.Join(" | ", m.Value)}"))}");
        Assert.True(missed.Count == 0, $"{warned.Count} of {cases.Count} are warned of at {level}.\nMISSED\n{string.Join('\n', missed.Select(m => $"{m.Key}: {string.Join(" | ", m.Value)}"))}");

        // 26 fewer than there would be if haruspex could be sure that the server creates dbo.scalar_of (docs/decisions/0260).
        Assert.True(warned.Count >= 3_275, $"{warned.Count} are warned of at {level}.");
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
            "CREATE VIEW dbo.m7 AS SELECT CONCAT(a, k) AS r FROM dbo.t;",
            "CREATE FUNCTION dbo.m8() RETURNS TABLE AS RETURN SELECT a + n AS r FROM dbo.t;",
            "CREATE FUNCTION dbo.m9() RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.t WHERE a + n = 'x') END;",
            "CREATE TRIGGER dbo.m10 ON dbo.t AFTER UPDATE AS SELECT i.a + d.n AS r FROM inserted AS i CROSS JOIN deleted AS d;",
            "CREATE TRIGGER dbo.m11 ON dbo.t AFTER UPDATE AS SELECT UPPER(CONCAT(i.a, i.k)) AS r FROM inserted AS i;",
            "CREATE TRIGGER dbo.m12 ON dbo.t AFTER UPDATE AS SELECT DISTINCT CONCAT(i.a, i.k) AS r FROM inserted AS i;",
            "CREATE TRIGGER dbo.m13 ON dbo.t AFTER UPDATE AS SELECT CONCAT(i.a, i.k) + 'x' AS r FROM inserted AS i;",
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

        Assert.Equal(["468", "457", "468", "468", "468", "457", null, "451", "451", "4191", "451", "4191", "446", "456"], errors);
        Assert.Equal(errors, definitions.Select((_, i) => warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}"))));
    }

    /// <summary>
    /// A column that is only NULL is the NULL literal beside two collations, and an <c>int</c>, which leaves nothing to conflict, once a view, an inline function or a scalar subquery
    /// gives it a type or a number meets it (docs/decisions/0258-a-column-that-is-only-null-is-the-null-literal-to-what-reads-it.md).
    /// </summary>
    [Fact]
    public async Task A_column_that_is_only_null_beside_two_collations_refuses_no_module_the_server_takes()
    {
        const string Tables = """
            CREATE TABLE dbo.t (id int NOT NULL, a varchar(20) COLLATE Latin1_General_CI_AI NOT NULL, k varchar(20) COLLATE Latin1_General_CS_AS NULL);
            GO
            CREATE VIEW dbo.vn AS SELECT NULL AS n;
            GO
            CREATE FUNCTION dbo.fn() RETURNS TABLE AS RETURN SELECT NULL AS n;
            """;
        string[] sources =
        [
            "(SELECT NULL AS n) AS d", "(VALUES (NULL)) AS d (n)", "dbo.vn AS d", "dbo.fn() AS d", "(SELECT NULL AS n UNION ALL SELECT NULL) AS d", "(SELECT i.n FROM (SELECT NULL AS n) AS i) AS d", "c AS d",
        ];
        string[] values =
        [
            "d.n", "NULL", "(SELECT d.n)", "(SELECT NULL)", "ISNULL(d.n, 5)", "ISNULL(d.n, t.a)", "d.n + d.n", "d.n + 1", "d.n + t.a", "NULLIF(d.n, d.n)", "ABS(d.n)", "UPPER(d.n)", "LEFT(d.n, 1)", "CONCAT(d.n, d.n)",
            "REPLACE(d.n, d.n, d.n)", "CAST(d.n AS varchar(9))", "CONVERT(varchar(9), ISNULL(d.n, 5))", "COALESCE(d.n, 5)", "COALESCE(d.n, t.a)", "IIF(t.id = 1, d.n, d.n)",
        ];
        string[] places =
        [
            "SELECT CASE t.id WHEN 1 THEN {0} WHEN 2 THEN t.a ELSE t.k END AS r{1}", "SELECT COALESCE({0}, t.a, t.k) AS r{1}", "SELECT GREATEST({0}, t.a, t.k) AS r{1}", "SELECT 1 AS r{1} WHERE {0} = t.k",
            "SELECT 1 AS r{1} WHERE {0} IN (t.a, t.k)", "SELECT 1 AS r{1} WHERE {0} + t.a = t.k", "SELECT {0} AS r{1} UNION SELECT t.a FROM dbo.t AS t UNION SELECT t.k FROM dbo.t AS t",
        ];
        List<string> statements =
        [
            .. from source in sources
               from value in values
               from place in places
               select (source == "c AS d" ? "WITH c AS (SELECT NULL AS n) " : "") + string.Format(CultureInfo.InvariantCulture, place, value, $" FROM dbo.t AS t CROSS JOIN {source}") + ";",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Tables.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(Tables, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170);

        // What UPPER and LEFT make of an int isn't followed, nor is the type of a sum with a function's string, so nothing is said of either.
        var wrong = statements
            .Select((s, i) => (Statement: s, Said: warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), Error: errors[i]))
            .Where(c => c.Said != c.Error && !(c.Said is null && (c.Statement.Contains("UPPER(", StringComparison.Ordinal) || c.Statement.Contains("LEFT(", StringComparison.Ordinal) || RefusedModules.MayHaveNoKnownType(c.Statement))))
            .Select(c => $"{c.Statement} haruspex {c.Said ?? "says nothing"}, SQL Server {c.Error ?? "takes it"}")
            .ToList();
        Assert.True(wrong.Count == 0, $"Of {statements.Count}, {wrong.Count} are wrong:\n{string.Join('\n', wrong)}");
        Assert.Contains("468", errors);
        Assert.Contains("457", errors);
        Assert.Contains(null, errors);
    }

    /// <summary>
    /// A value of another type beside two strings of different collations, and one whose type the project doesn't hold: nothing is said of a module that the server creates, and nothing at all of
    /// a value whose type isn't known. A literal in its place has them conflict, so what else the statements read doesn't hide it.
    /// </summary>
    [Theory]
    [InlineData("t.i", true)]
    [InlineData("t.al", true)]
    [InlineData("t.u", true)]
    [InlineData("t.vb", true)]
    [InlineData("t.bt", true)]
    [InlineData("t.x", true)]
    [InlineData("t.sv", true)]
    [InlineData("t.h", true)]
    [InlineData("(SELECT p.other FROM dbo.p AS p)", false)]
    [InlineData("dbo.elsewhere_of(1)", false)]
    public async Task What_is_no_string_or_has_no_known_type_beside_two_collations_refuses_no_module_the_server_takes(string value, bool known)
    {
        const string Elsewhere = """
            CREATE TYPE dbo.elsewhere FROM int;
            GO
            CREATE FUNCTION dbo.elsewhere_of (@x int) RETURNS int AS BEGIN RETURN @x END;
            """;
        const string Tables = """
            CREATE TYPE dbo.alias FROM int;
            GO
            CREATE TABLE dbo.t (
                id int NOT NULL,
                a varchar(20) COLLATE Latin1_General_CI_AI NOT NULL,
                k varchar(20) COLLATE Latin1_General_CS_AS NULL,
                i int NULL, al dbo.alias NULL, u uniqueidentifier NULL, vb varbinary(9) NULL, bt bit NULL, x xml NULL, sv sql_variant NULL, h hierarchyid NULL);
            GO
            CREATE TABLE dbo.p (other dbo.elsewhere NULL);
            """;
        string[] made = ["{0}", "ISNULL({0}, {0})", "IIF(t.id = 1, NULL, {0})", "(SELECT {0})", "CHOOSE(t.id, {0}, {0})"];
        string[] places =
        [
            "SELECT CASE t.id WHEN 1 THEN {0} WHEN 2 THEN t.a ELSE t.k END AS r FROM dbo.t AS t", "SELECT COALESCE({0}, t.a, t.k) AS r FROM dbo.t AS t", "SELECT GREATEST({0}, t.a, t.k) AS r FROM dbo.t AS t",
            "SELECT 1 AS r FROM dbo.t AS t WHERE {0} IN (t.a, t.k)", "SELECT 1 AS r FROM dbo.t AS t WHERE {0} + t.a = t.k", "SELECT {0} AS r FROM dbo.t AS t UNION SELECT t.a FROM dbo.t AS t UNION SELECT t.k FROM dbo.t AS t",
        ];
        List<string> statements =
        [
            .. from written in made.Select(m => string.Format(CultureInfo.InvariantCulture, m, value)).Append("'x'")
               from place in places
               select string.Format(CultureInfo.InvariantCulture, place, written) + ";",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        foreach (var batch in Elsewhere.Split("\nGO\n").Concat(Tables.Split("\nGO\n")))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = RefusedModules.Warned(Tables, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170);

        var asked = statements.Select((s, i) => (Statement: s, Said: warned.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), Error: errors[i])).ToList();
        Assert.All(asked.TakeLast(places.Length), c => Assert.Equal(c.Error, c.Said));
        Assert.True(asked.TakeLast(places.Length).Count(c => c.Error is not null) >= places.Length - 1);
        var wrong = asked
            .SkipLast(places.Length)
            .Where(c => c.Said is not null && (!known || c.Said != c.Error))
            .Select(c => $"{c.Statement} haruspex {c.Said}, SQL Server {c.Error ?? "takes it"}")
            .ToList();
        Assert.True(wrong.Count == 0, $"Of {statements.Count}, {wrong.Count} are wrong:\n{string.Join('\n', wrong)}");
    }

    private const string LongTexts = """
        CREATE TABLE dbo.t (
            id int NOT NULL, d varchar(20) NULL, nd nvarchar(20) NULL,
            a varchar(20) COLLATE Latin1_General_CI_AI NULL, k varchar(20) COLLATE Latin1_General_CS_AS NULL,
            na nvarchar(20) COLLATE Latin1_General_CI_AI NULL, nk nvarchar(20) COLLATE Latin1_General_CS_AS NULL,
            x text NULL, nx ntext NULL, on_day date NULL);
        GO
        CREATE TABLE dbo.h (s nvarchar(50) NULL);
        GO
        CREATE VIEW dbo.v AS SELECT id, nx, x, a, na FROM dbo.t;
        """;

    /// <summary>
    /// Strings whose collations conflict, combined with a <c>text</c> or an <c>ntext</c>, are refused where they meet: with 4189 where any is an <c>ntext</c>, and with 457 otherwise. So they are wherever the
    /// value goes, and before what reads it. A call that doesn't combine them, and a statement that isn't checked when it is created, aren't. Nothing is said of a <c>LEAD</c>,
    /// nor of a string without a collation beside two others that conflict, though the server refuses those.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Strings_of_two_collations_combined_with_a_text_are_refused_where_they_meet(int level)
    {
        string[] strings = ["t.d", "t.nd", "t.a", "t.k", "t.na", "t.nk", "(t.na + t.nk)", "t.x", "t.nx"];
        string[] combining =
        [
            "CASE WHEN t.id = 1 THEN {0} ELSE {1} END", "IIF(t.id = 1, {0}, {1})", "COALESCE({0}, {1})", "CHOOSE(t.id, {0}, {1})", "(SELECT TOP (1) q.z FROM (SELECT {0} AS z UNION ALL SELECT {1}) AS q)",
            "(SELECT TOP (1) q.z FROM (VALUES ({0}), ({1})) AS q (z))",
        ];
        string[] others = ["CONCAT({0}, {1})", "ISNULL({0}, {1})", "LEAD({0}, 1, {1}) OVER (ORDER BY t.id)"];
        (string One, string Other)[] met = [("t.a", "t.nx"), ("t.nx", "t.nk"), ("t.na", "t.x"), ("t.x", "t.k"), ("(t.na + t.nk)", "t.nx"), ("t.x", "(t.na + t.nk)")];
        string[] places =
        [
            "SELECT DATALENGTH({0}) AS r FROM dbo.t AS t;", "SELECT 1 AS r FROM dbo.t AS t WHERE {0} IS NULL;", "SELECT 1 AS r FROM dbo.t AS t WHERE {0} LIKE 'a';", "SELECT STRING_AGG(CAST({0} AS nvarchar(9)), ',') AS r FROM dbo.t AS t;",
            "INSERT INTO dbo.h (s) SELECT {0} FROM dbo.t AS t;", "SELECT q.id AS r FROM (SELECT t.id, {0} AS z FROM dbo.t AS t) AS q;", "SELECT CASE WHEN 1 = 0 THEN {0} END AS r FROM dbo.t AS t;",
            "SELECT 1 AS r FROM dbo.t AS t WHERE EXISTS (SELECT {0});", "SELECT LEFT(CONVERT(nvarchar(9), {0}), 1) AS r FROM dbo.t AS t;", "DELETE t FROM dbo.t AS t WHERE {0} IS NULL;",
            "SELECT {0} AS r, ABS(t.on_day) AS e FROM dbo.t AS t;", "SELECT ABS(t.on_day) AS e, {0} AS r FROM dbo.t AS t;", "SELECT {0} AS r FROM dbo.t AS t WHERE t.on_day = 1;",
        ];
        List<string> statements =
        [
            .. from one in strings from other in strings from way in combining select $"SELECT {Written(way, one, other)} AS r FROM dbo.t AS t;",
            .. from one in strings from other in strings from third in strings select $"SELECT CASE t.id WHEN 1 THEN {one} WHEN 2 THEN {other} ELSE {third} END AS r FROM dbo.t AS t;",
            .. from place in places from way in combining where !(place.Contains("_AGG", StringComparison.Ordinal) && way.Contains("SELECT", StringComparison.Ordinal)) from pair in met select Written(place, Written(way, pair.One, pair.Other)),
            .. from pair in met from call in others select $"SELECT {Written(call, pair.One, pair.Other)} AS r FROM dbo.t AS t;",
            "SELECT CASE WHEN v.id = 1 THEN v.a ELSE v.nx END AS r FROM dbo.v AS v;", "SELECT CASE WHEN v.id = 1 THEN v.x ELSE v.na END AS r FROM dbo.v AS v;",
        ];
        List<string> notChecked =
        [
            .. from way in combining from pair in met select $"SELECT {Written(way, pair.One, pair.Other)} AS r FROM dbo.t AS t CROSS JOIN dbo.missing AS m;",
            .. from way in combining from pair in met select $"SELECT dbo.missing_of(1) AS m, {Written(way, pair.One, pair.Other)} AS r FROM dbo.t AS t;",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in LongTexts.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var warned = Warned(statements);
        var wrong = statements.Select((s, i) => (Statement: s, Said: warned[i], Error: errors[i])).Where(c => c.Said != c.Error && (c.Said is not null || (c.Error is "4189" or "457" && !MayGoUnsaid(c.Statement))))
            .Select(c => $"{c.Statement} haruspex {c.Said ?? "says nothing"}, SQL Server {c.Error ?? "takes it"}").ToList();
        Assert.True(wrong.Count == 0, $"Of {statements.Count} at {level}, {wrong.Count} are wrong:\n{string.Join('\n', wrong)}");
        foreach (var error in new[] { "4189", "457" })
            Assert.True(warned.Count(w => w == error) >= 300, $"{warned.Count(w => w == error)} are warned of for {error} at {level}.");

        Assert.All(await RefusedModules.EachStatement(session, notChecked, token), Assert.Null);
        Assert.All(Warned(notChecked), Assert.Null);

        List<string?> Warned(List<string> asked)
        {
            var said = RefusedModules.Warned(LongTexts, asked.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
            return [.. asked.Select((_, i) => said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")))];
        }

        static bool MayGoUnsaid(string statement) => statement.Contains("LEAD(", StringComparison.Ordinal) || (statement.Contains(" WHEN 2 ", StringComparison.Ordinal) && statement.Contains("(t.na + t.nk)", StringComparison.Ordinal));

        static string Written(string form, params object[] of) => string.Format(CultureInfo.InvariantCulture, form, of);
    }

    /// <summary>
    /// A string without a collation is refused as it is cast to an <c>ntext</c> (4189), or to a <c>text</c> or a <c>varchar</c> (446), before what reads the cast. One that isn't national is refused where it is combined: with 4189
    /// after another string beside an <c>ntext</c>, with 457 after one beside a <c>text</c> or where none is national, and otherwise with 456. An <c>ISNULL</c> of two such strings is refused with 456.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_string_without_a_collation_is_refused_as_it_is_cast_or_combined_with_a_text(int level)
    {
        const string None = "CONCAT(t.a, t.k)", From = " AS r FROM dbo.t AS t;";
        string[] beside = ["t.d", "t.nd", "'a'", "N'a'", "t.x", "t.nx", "t.d COLLATE Latin1_General_BIN2", "t.nd COLLATE Latin1_General_BIN2"];
        string[] casts = ["CAST({0} AS {1})", "CONVERT({1}, {0})", "TRY_CAST({0} AS {1})", "TRY_CONVERT({1}, {0})"];
        string[] places =
        [
            "SELECT {0}" + From, "SELECT DATALENGTH({0})" + From, "SELECT COALESCE({0}, NULL)" + From, "SELECT SUBSTRING({0}, 1, 2)" + From, "SELECT 1 AS r FROM dbo.t AS t WHERE {0} IS NULL;", "SELECT 1 AS r FROM dbo.t AS t WHERE {0} LIKE 'a';",
            "INSERT INTO dbo.h (s) SELECT {0} FROM dbo.t AS t;", "SELECT CASE WHEN t.id = 1 THEN {0} ELSE 'a' END" + From, "SELECT 1 AS r FROM dbo.t AS t WHERE EXISTS (SELECT {0});", "SELECT t.id FROM dbo.t AS t ORDER BY {0};",
        ];
        string[] uncollated = [None, "(t.na + t.nk)", "CASE WHEN t.id = 1 THEN t.na ELSE t.nk END"];
        List<string> statements =
        [
            .. from place in places from cast in casts from type in (string[])["ntext", "text", "varchar(9)"] from value in uncollated select Written(place, Written(cast, value, type)),
            .. from one in beside from other in beside from order in (string[])["{0}|{1}|{2}", "{1}|{0}|{2}", "{1}|{2}|{0}"] select Written(order, None, one, other).Split('|') into values from way in (string[])["SELECT CASE t.id WHEN 1 THEN {0} WHEN 2 THEN {1} ELSE {2} END" + From, "SELECT {0} AS r FROM dbo.t AS t UNION ALL SELECT {1} FROM dbo.t AS t UNION ALL SELECT {2} FROM dbo.t AS t;"] select Written(way, values[0], values[1], values[2]),
            .. from one in beside from way in (string[])["IIF(t.id = 1, {0}, {1})", "ISNULL({0}, {1})"] from pair in (string[][])[[None, one], [one, None], [None, None]] select "SELECT " + Written(way, pair[0], pair[1]) + From,
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in LongTexts.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var errors = await RefusedModules.EachStatement(session, statements, token);
        var said = RefusedModules.Warned(LongTexts, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
        var wrong = statements.Select((s, i) => (Statement: s, Said: said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")), Error: errors[i])).Where(c => c.Said != c.Error)
            .Select(c => $"{c.Statement} haruspex {c.Said ?? "says nothing"}, SQL Server {c.Error ?? "takes it"}").ToList();
        Assert.True(wrong.Count == 0, $"Of {statements.Count} at {level}, {wrong.Count} are wrong:\n{string.Join('\n', wrong)}");
        foreach (var error in new[] { "4189", "446", "456", "457" })
            Assert.Contains(error, errors);

        static string Written(string form, params object[] of) => string.Format(CultureInfo.InvariantCulture, form, of);
    }
}
