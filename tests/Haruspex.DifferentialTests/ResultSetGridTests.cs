using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What becomes of a value of each type through a column <c>WITH RESULT SETS</c> declares of each other, at the lowest and the
/// highest compatibility levels, against what haruspex warns of it (HAR2104). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class ResultSetGridTests(SqlServerFixture server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    /// <summary>What a warning says, and what the server does: the call fails for every value, with its error; or some value is changed.</summary>
    private const string Refused = "11538", NotFitting = "8114", TooLong = "8152", Star = "*", Cut = "cut", NotXml = "not XML";

    /// <summary>Each type a column is sent as, with values at its edges: the longest, the greatest and the least, and text that is nothing else.</summary>
    private static readonly (string Type, string[] Values)[] Sent =
    [
        ("bit", ["1"]), ("tinyint", ["255"]), ("smallint", ["-32768"]), ("int", ["-2147483648"]), ("bigint", ["-9223372036854775808"]),
        ("decimal(9,2)", ["-9999999.99"]), ("numeric(9,2)", ["-9999999.99"]),
        ("decimal(1,0)", ["-9", "9"]), ("decimal(3,0)", ["-999", "999"]), ("decimal(4,0)", ["-9999", "9999"]), ("decimal(5,0)", ["-99999", "99999"]), ("decimal(7,3)", ["-9999.999", "9999.999"]), ("numeric(5,5)", ["-0.99999", "0.99999"]),
        ("decimal(10,0)", ["-9999999999", "9999999999"]), ("decimal(38,0)", ["-99999999999999999999999999999999999999"]), ("decimal(38,38)", ["-0.99999999999999999999999999999999999999", "0.99999999999999999999999999999999999999"]),
        ("money", ["-922337203685477.5808"]), ("smallmoney", ["-214748.3648"]),
        ("float", ["-1.7976931348623157E308", "-0.000123456"]), ("real", ["-3.4028234E38", "-0.000123456"]),
        ("char(5)", ["'<abcd'", "'99999'"]), ("varchar(20)", ["'<abcdefghijklmnopqrs'", "'99999999999999999999'"]), ("varchar(max)", ["'<'", "'99999999999999999999'", "REPLICATE(CAST('<' AS varchar(max)), 9000)"]),
        ("nchar(5)", ["N'<abcd'", "N'99999'"]), ("nvarchar(20)", ["N'<abcdefghijklmnopqrs'", "N'99999999999999999999'"]), ("nvarchar(max)", ["N'<'", "N'99999999999999999999'", "REPLICATE(CAST(N'<' AS nvarchar(max)), 9000)"]),
        ("binary(8)", ["0x4142434445464748", "0xFFFFFFFFFFFFFFFF"]), ("binary(1)", ["0x41", "0xFF"]), ("varbinary(1)", ["0x41", "0xFF"]), ("varbinary(2)", ["0x4142", "0xFFFF"]), ("varbinary(3)", ["0x414243", "0xFFFFFF"]), ("varbinary(4)", ["0x41424344", "0xFFFFFFFF"]),
        ("varbinary(9)", ["0x414243444546474849", "0xFFFFFFFFFFFFFFFFFF"]),
        ("varbinary(max)", ["0xFFFFFFFFFFFFFFFF", "CAST(REPLICATE(CAST('x' AS varchar(max)), 9000) AS varbinary(max))"]), ("image", ["0x4142434445464748494A4B4C4D4E4F50515253545556"]),
        ("date", ["'0001-01-01'", "'9999-12-31'"]), ("time(3)", ["'23:59:59.999'"]), ("datetime", ["'1753-01-01'", "'9999-12-31T23:59:59.997'"]), ("smalldatetime", ["'1900-01-01'", "'2079-06-06'"]),
        ("datetime2(3)", ["'0001-01-01'", "'9999-12-31T23:59:59.999'"]), ("datetimeoffset(3)", ["'0001-01-01T14:00:00+14:00'", "'9999-12-31T09:59:59.999-14:00'"]),
        ("uniqueidentifier", ["'6F9619FF-8B86-D011-B42D-00C04FC964FF'"]), ("xml", ["'<a/>'"]), ("json", ["'{\"k\":1}'"]), ("sql_variant", ["1"]), ("timestamp", ["0xFFFFFFFFFFFFFFFF"]), ("vector(3)", ["'[1,2,3]'"]),
    ];

    /// <summary>Each type a column is declared of: those a declared column is typed as, at the lengths either side of the edges above.</summary>
    private static readonly string[] Declared =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(3,0)", "decimal(5,1)", "decimal(5,5)", "decimal(9,2)", "numeric(38,0)", "decimal(38,38)", "money", "smallmoney", "float", "real",
        "char(4)", "varchar(5)", "varchar(8)", "varchar(9)", "varchar(10)", "varchar(12)", "varchar(13)", "varchar(18)", "varchar(19)", "varchar(20)", "varchar(40)", "varchar(max)",
        "nchar(4)", "nvarchar(4)", "nvarchar(5)", "nvarchar(9)", "nvarchar(10)", "nvarchar(12)", "nvarchar(13)", "nvarchar(18)", "nvarchar(19)", "nvarchar(20)", "nvarchar(40)", "nvarchar(max)",
        "binary(7)", "binary(8)", "varbinary(8)", "varbinary(9)", "varbinary(20)", "varbinary(21)", "varbinary(max)", "image",
        "date", "time(0)", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "xml", "timestamp",
    ];

    [GeneratedRegex(@"EXEC dbo\.sent(\d+) WITH RESULT SETS declares x (.+?), column 1 of result set 1, over dbo\.sent\d+'s x: (.+)\. Declare")]
    private static partial Regex Warning();

    /// <summary>What haruspex says of each type sent through each declared.</summary>
    private static Dictionary<(string Sent, string Declared), string> Said(int level)
    {
        var sql = new StringBuilder($"CREATE TABLE dbo.g ({string.Join(", ", Sent.Select((s, i) => $"c{i} {s.Type}{(s.Type == "timestamp" ? "" : " NULL")}"))});\nGO\n");
        for (var i = 0; i < Sent.Length; i++)
        {
            sql.Append(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.sent{i} AS SELECT g.c{i} AS x FROM dbo.g AS g;\nGO\n");
            for (var j = 0; j < Declared.Length; j++)
                sql.Append(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.call{i}_{j} AS EXEC dbo.sent{i} WITH RESULT SETS ((x {Declared[j]}));\nGO\n");
        }

        var dir = Directory.CreateTempSubdirectory("haruspex-sent-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "grid.sql"), sql.ToString());
            var project = SqlProject.Load(dir.FullName, Collation, compatibilityLevel: level);
            return project.Infer(project.Procedures).Diagnostics
                .Where(d => d.Code == InferenceCodes.NarrowerDeclaredColumn)
                .Select(d => Warning().Match(d.Message))
                .ToDictionary(m => (Sent[int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)].Type, m.Groups[2].Value), m => Kind(m.Groups[3].Value));
        }
        finally
        {
            dir.Delete(recursive: true);
        }

        static string Kind(string said) =>
            said.Contains("(11538)", StringComparison.Ordinal) ? Refused
            : said.Contains("(8114)", StringComparison.Ordinal) ? NotFitting
            : said.Contains("(8152)", StringComparison.Ordinal) ? TooLong
            : said.Contains("written *", StringComparison.Ordinal) ? Star
            : said.Contains("well-formed XML", StringComparison.Ordinal) ? NotXml
            : said.Contains("cut short", StringComparison.Ordinal) ? Cut
            : throw new InvalidOperationException(said);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task Each_type_sent_through_each_declared_type_is_changed_or_refused_as_haruspex_says(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var said = Said(level);
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);

        var differences = new List<string>();
        foreach (var (type, values) in Sent)
        {
            // No rows, a row of NULL, then each value. A value of the type itself is what a cut one is compared with. The NULL is a
            // column's, since a constant one converts to any type.
            await Execute(session, $"DROP TABLE IF EXISTS dbo.g; CREATE TABLE dbo.g (c {type});", token);
            string[] bodies = ["SELECT g.c AS x FROM dbo.g AS g", "SELECT g.c AS x FROM (SELECT 1 AS one) AS o LEFT JOIN dbo.g AS g ON 1 = 0", .. values.Select(v => $"SELECT CAST({v} AS {type}) AS x")];
            var seen = Declared.ToDictionary(d => d, _ => new List<string?>());
            foreach (var body in bodies)
            {
                await Execute(session, $"CREATE OR ALTER PROCEDURE dbo.sent AS {body};", token);
                var (failed, whole) = await Read(session, "EXEC dbo.sent;", token);
                Assert.True(failed is null, $"{body} fails by itself: {failed}");
                foreach (var declared in Declared)
                    seen[declared].Add(Became(await Read(session, $"EXEC dbo.sent WITH RESULT SETS ((x {declared}));", token), whole, declared));
            }

            foreach (var (declared, became) in seen)
            {
                var expected = said.GetValueOrDefault((type, declared));
                var holds = expected switch
                {
                    // 11538 is every call's or none's, whatever it returns.
                    Refused => became.TrueForAll(b => b == Refused),
                    null => became.TrueForAll(b => b is null || (b == Cut && IsUnsaid(type, declared))),
                    _ => became.Contains(expected) && !became.Contains(Refused) && became[0] is null && became[1] is null,
                };
                if (!holds)
                    differences.Add($"{type} through {declared}: haruspex {expected ?? "says nothing"}, SQL Server {string.Join(", ", became.Select(b => b ?? "whole"))}");
            }
        }

        Assert.True(differences.Count == 0, $"{differences.Count} differ at {level}:\n" + string.Join("\n", differences));
        Assert.Equal([Star, Refused, NotFitting, TooLong, Cut, NotXml], said.Values.Distinct().Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("varchar(20)", "Latin1_General_100_CI_AS", "varchar(20)", "Latin1_General_100_CI_AS", "é", 20)]
    [InlineData("varchar(20)", "Latin1_General_100_CI_AS", "nvarchar(20)", "Japanese_CI_AS", "é", 20)]
    [InlineData("nvarchar(20)", "Latin1_General_100_CI_AS", "nvarchar(20)", "Latin1_General_100_CI_AS_SC_UTF8", "あ", 20)]
    [InlineData("nvarchar(20)", "Latin1_General_100_CI_AS", "varchar(20)", "Latin1_General_100_CI_AS", "あ", 20)]
    [InlineData("nvarchar(20)", "Latin1_General_100_CI_AS", "varchar(20)", "Japanese_CI_AS", "あ", 10)]
    [InlineData("nvarchar(20)", "Latin1_General_100_CI_AS", "varchar(20)", "Latin1_General_100_CI_AS_SC_UTF8", "あ", 6)]
    [InlineData("varchar(20)", "Latin1_General_100_CI_AS", "varchar(20)", "Latin1_General_100_CI_AS_SC_UTF8", "é", 10)]
    public async Task Text_through_a_type_as_long_as_its_own_is_cut_only_where_its_characters_take_more_bytes_in_the_declared_code_page(
        string type, string collation, string declared, string into, string character, int kept)
    {
        // The last three are cut and not warned of (HAR2104's page says so). A character the code page lacks becomes another, whole.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        await Execute(session, $"CREATE TABLE dbo.g (x {type} COLLATE {collation} NOT NULL); INSERT INTO dbo.g VALUES (REPLICATE(N'{character}', 20));", token);
        await Execute(session, "CREATE PROCEDURE dbo.sent AS SELECT g.x FROM dbo.g AS g;", token);

        var (error, value) = await Read(session, $"EXEC dbo.sent WITH RESULT SETS ((x {declared} COLLATE {into}));", token);

        Assert.Null(error);
        Assert.Equal(kept, Assert.IsType<string>(value).Length);
    }

    [Theory]
    [InlineData("SELECT NULL AS x", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x FROM dbo.g AS g", true)]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN g.id END AS x FROM dbo.g AS g", true)]
    [InlineData("SELECT NULLIF(1, 1) AS x", true)]
    [InlineData("SELECT ABS(NULL) AS x", true)]
    [InlineData("SELECT g.id AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT g.id AS x FROM dbo.g AS g WHERE 1 = 0", false)]
    [InlineData("SELECT CAST(g.id AS bigint) AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT 5 AS x WHERE 1 = 0", false)]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN 5 ELSE g.id END AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT CASE 1 WHEN 1 THEN g.id ELSE 5 END AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT ISNULL(NULL, g.id) AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT COALESCE(NULL, g.id) AS x FROM dbo.g AS g", false)]
    [InlineData("DECLARE @v int = NULL; SELECT @v AS x OPTION (RECOMPILE)", false)]
    [InlineData("SELECT d.x FROM (SELECT CAST(NULL AS int) AS x) AS d", false)]
    [InlineData("SELECT d.* FROM (SELECT CAST(NULL AS int) AS x) AS d", false)]
    [InlineData("SELECT CAST(NULL AS int) AS x UNION ALL SELECT CAST(NULL AS int)", false)]
    [InlineData("SELECT NULL AS x EXCEPT SELECT 5", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x EXCEPT SELECT 5", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x INTERSECT SELECT g.id FROM dbo.g AS g", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x INTERSECT SELECT COUNT(*) FROM dbo.g AS g", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x INTERSECT SELECT g.id FROM dbo.g AS g WHERE g.id IS NOT NULL", true)]
    [InlineData("SELECT CAST(NULL AS int) AS x INTERSECT SELECT 5", false)]
    [InlineData("SELECT g.id AS x FROM dbo.g AS g INTERSECT SELECT NULL", false)]
    [InlineData("(SELECT CAST(NULL AS int) AS x UNION ALL SELECT 5) EXCEPT SELECT 5", false)]
    [InlineData("SELECT NULL AS x UNION SELECT NULL", false)]
    [InlineData("SELECT d.x FROM (SELECT NULL AS x) AS d", true)]
    [InlineData("SELECT d.* FROM (SELECT NULL AS x) AS d", true)]
    [InlineData("SELECT CAST(d.x AS bigint) AS x FROM (SELECT NULL AS x) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT e.* FROM (SELECT ISNULL(NULL, -NULL) AS x) AS e) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT IIF(e.x = 1, e.x, e.x) AS x FROM (SELECT NULL AS x) AS e) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT COALESCE(e.x, NULL) AS x FROM (SELECT NULL AS x) AS e) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT NULLIF(e.x, 1) AS x FROM (SELECT NULL AS x) AS e) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT NULL + NULL AS x) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT CHOOSE(1, NULL, NULL) AS x) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT CHOOSE(1, e.x, e.x) AS x FROM (SELECT NULL AS x) AS e) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT NULL + 1 AS x) AS d", false)]
    [InlineData("SELECT d.x FROM (SELECT (SELECT NULL) AS x) AS d", false)]
    [InlineData("SELECT d.x FROM (SELECT IIF(1 = 1, NULL, 5) AS x) AS d", false)]
    [InlineData("SELECT ISNULL(d.x, g.id) AS x FROM dbo.g AS g CROSS JOIN (SELECT NULL AS x) AS d", false)]
    [InlineData("SELECT d.x FROM (SELECT NULL AS x UNION ALL SELECT NULL) AS d", true)]
    [InlineData("SELECT d.x FROM (SELECT g.id AS x FROM dbo.g AS g UNION ALL SELECT NULL) AS d", false)]
    [InlineData("SELECT d.x FROM (SELECT NULL AS x EXCEPT SELECT 5) AS d", false)]
    [InlineData("SELECT d.x FROM (VALUES (NULL), (NULL)) AS d(x)", true)]
    [InlineData("SELECT d.x FROM (VALUES (NULL), (CAST(NULL AS int))) AS d(x)", false)]
    [InlineData("WITH c AS (SELECT NULL AS x) SELECT c.x FROM c", true)]
    [InlineData("WITH c AS (SELECT CAST(NULL AS int) AS x) SELECT c.x FROM c", false)]
    [InlineData("SELECT p.x FROM (SELECT NULL AS x, 1 AS k, 2 AS n) AS d PIVOT (MAX(n) FOR k IN ([1])) AS p", true)]
    [InlineData("DECLARE @t TABLE (i int, x AS CAST(NULL AS int)); INSERT INTO @t VALUES (1); SELECT t.x FROM @t AS t", false)]
    [InlineData("INSERT INTO dbo.g (id) OUTPUT inserted.id AS x VALUES (NULL)", false)]
    [InlineData("SELECT v.x FROM dbo.v AS v", false)]
    [InlineData("SELECT MAX(CAST(NULL AS int)) AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT SUM(g.id) AS x FROM dbo.g AS g WHERE 1 = 0", false)]
    [InlineData("SELECT LAG(CAST(NULL AS int)) OVER (ORDER BY g.id) AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT f.x FROM dbo.f(NULL) AS f", false)]
    [InlineData("DECLARE @j json = '{}'; SELECT @j AS x", false)]
    [InlineData("DECLARE @j json = '{}'; SELECT ISNULL(@j, '{}') AS x", false)]
    [InlineData("SELECT IIF(g.id = 1, g.doc, '{}') AS x FROM dbo.g AS g", false)]
    [InlineData("IF 1 = 1 SELECT CAST('2026-12-25' AS date) AS x ELSE SELECT g.id AS x FROM dbo.g AS g", true)]
    [InlineData("SELECT JSON_QUERY(g.doc) AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT JSON_QUERY(g.doc, '$.k') AS x FROM dbo.g AS g", false)]
    [InlineData("SELECT JSON_MODIFY(g.doc, '$.k', 1) AS x FROM dbo.g AS g", false)]
    public async Task A_constant_null_and_a_path_not_taken_fail_no_call_and_any_other_null_does(string query, bool converts)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        string[] objects = ["CREATE TABLE dbo.g (id int NULL, doc json NULL);", "CREATE VIEW dbo.v AS SELECT NULL AS x;", "CREATE FUNCTION dbo.f (@p int) RETURNS TABLE AS RETURN SELECT @p AS x;"];
        foreach (var made in objects)
            await Execute(session, made, token);
        await Execute(session, "INSERT INTO dbo.g VALUES (NULL, NULL);", token);
        foreach (var level in (string[])["100", "170"])
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await Execute(session, $"CREATE OR ALTER PROCEDURE dbo.sent AS {query};", token);

            var (error, value) = await Read(session, "EXEC dbo.sent WITH RESULT SETS ((x date));", token);

            Assert.True(value is null || query.StartsWith("IF ", StringComparison.Ordinal));
            Assert.Equal(converts ? null : Refused, error);
            Assert.Equal((!converts && !Unsaid.Contains(query)) || query.StartsWith("IF ", StringComparison.Ordinal), IsSaidToFail(objects, query, "date", level));
        }
    }

    [Theory]
    [InlineData("d.n", false)]
    [InlineData("-d.n", false)]
    [InlineData("d.n * 5000", false)]
    [InlineData("d.n + 'abc'", false)]
    [InlineData("ABS(d.n)", false)]
    [InlineData("ROUND(5000, d.n)", false)]
    [InlineData("UPPER(d.n + 'abc')", false)]
    [InlineData("LEFT(d.n, 2)", false)]
    [InlineData("CONCAT(NULL, NULL)", true)]
    [InlineData("CONCAT(d.n, d.n, d.n)", true)]
    [InlineData("CONCAT_WS(',', NULL, NULL)", true)]
    public async Task A_value_that_is_always_null_fits_every_declared_type_and_an_empty_string_most(string expression, bool isEmpty)
    {
        // An empty string is 0, 1900-01-01 or empty XML, but no decimal and no uniqueidentifier (8114). A refusal for the type alone (11538) isn't asked here.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        var query = $"SELECT {expression} AS x FROM (SELECT NULL AS n) AS d";
        foreach (var level in (string[])["100", "130", "170"])
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await Execute(session, $"CREATE OR ALTER PROCEDURE dbo.sent AS {query};", token);
            foreach (var declared in Declared.Where(d => d is not ("timestamp" or "image")).Append("varchar(1)").Append("char(1)"))
            {
                var (error, value) = await Read(session, $"EXEC dbo.sent WITH RESULT SETS ((x {declared}));", token);
                if (error == Refused)
                    continue;

                var fits = !isEmpty || !(declared.StartsWith("decimal", StringComparison.Ordinal) || declared.StartsWith("numeric", StringComparison.Ordinal) || declared == "uniqueidentifier");
                Assert.Equal((declared, fits ? null : NotFitting), (declared, error));
                Assert.True(isEmpty || value is null, declared);
                Assert.Equal((declared, !fits), (declared, IsWarnedOf(query, declared, level)));
            }
        }
    }

    /// <summary>What fails, though haruspex says nothing of it: it takes the first for the forms above it, and gives the others' columns no type.</summary>
    private static readonly string[] Unsaid =
    [
        "SELECT CAST(NULL AS int) AS x INTERSECT SELECT 5",
        "SELECT JSON_QUERY(g.doc, '$.k') AS x FROM dbo.g AS g", "JSON_QUERY(g.name, '$.a')",
        "DECLARE @t TABLE (i int, x AS CAST(NULL AS int)); INSERT INTO @t VALUES (1); SELECT t.x FROM @t AS t",
    ];

    /// <summary>Whether haruspex says that sending what <paramref name="query"/> returns through the type declared fails the call for its type.</summary>
    private static bool IsSaidToFail(IEnumerable<string> objects, string query, string declared, string level) => Warnings(objects, query, declared, level).Any(m => m.Contains("(11538)", StringComparison.Ordinal));

    /// <summary>Whether haruspex says that a value of what <paramref name="query"/> returns doesn't fit the type declared.</summary>
    private static bool IsWarnedOf(string query, string declared, string level) => Warnings([], query, declared, level).Count > 0;

    private static List<string> Warnings(IEnumerable<string> objects, string query, string declared, string level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-sent-");
        try
        {
            string[] batches = [.. objects, $"CREATE PROCEDURE dbo.sent AS {query};", $"CREATE PROCEDURE dbo.call AS EXEC dbo.sent WITH RESULT SETS ((x {declared}));"];
            File.WriteAllText(Path.Join(dir.FullName, "sent.sql"), string.Join("\nGO\n", batches));
            var project = SqlProject.Load(dir.FullName, Collation, compatibilityLevel: int.Parse(level, CultureInfo.InvariantCulture));
            return [.. project.Infer(project.Procedures).Diagnostics.Where(d => d.Code == InferenceCodes.NarrowerDeclaredColumn).Select(d => d.Message)];
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("TRY_CAST('q' AS int)", "date", true)]
    [InlineData("TRY_CONVERT(int, 'q')", "date", true)]
    [InlineData("TRY_CAST(300 AS tinyint)", "date", true)]
    [InlineData("CAST(TRY_CAST('q' AS int) AS bigint)", "date", true)]
    [InlineData("TRY_CAST(COALESCE('q', g.name) AS int)", "date", true)]
    [InlineData("TRY_CAST(CASE WHEN 1 = 1 THEN 'q' ELSE g.name END AS int)", "date", true)]
    [InlineData("TRY_CAST(g.name AS int)", "date", false)]
    [InlineData("TRY_CAST(CASE WHEN g.name = 'q' THEN g.name ELSE CAST(g.name AS varchar(5)) END AS int)", "date", false)]
    [InlineData("TRY_CAST(d.q AS int)", "date", false)]
    [InlineData("CONVERT(varchar(9), g.name, NULL)", "varbinary(50)", false)]
    [InlineData("CONVERT(varchar(9), g.name, CAST(NULL AS int))", "varbinary(50)", false)]
    [InlineData("TRY_CONVERT(varchar(9), g.name, NULL)", "varbinary(50)", false)]
    [InlineData("JSON_QUERY('{}', '$.a')", "varbinary(50)", true)]
    [InlineData("JSON_QUERY(g.name, '$.a')", "varbinary(50)", false)]
    public async Task A_constant_that_fails_to_convert_is_a_constant_null_and_a_column_that_fails_to_is_not(string expression, string declared, bool converts)
    {
        // At the lowest level that has TRY_CONVERT, and the highest.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        const string table = "CREATE TABLE dbo.g (name varchar(9) NULL);";
        var query = $"SELECT {expression} AS x FROM dbo.g AS g CROSS JOIN (SELECT 'q' AS q) AS d";
        await Execute(session, table + " INSERT INTO dbo.g VALUES (NULL);", token);
        foreach (var level in (string[])["110", "170"])
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await Execute(session, $"CREATE OR ALTER PROCEDURE dbo.sent AS {query};", token);

            var (error, value) = await Read(session, $"EXEC dbo.sent WITH RESULT SETS ((x {declared}));", token);

            Assert.Null(value);
            Assert.Equal(converts ? null : Refused, error);
            Assert.Equal(!converts && !Unsaid.Contains(expression), IsSaidToFail([table], query, declared, level));
        }
    }

    [Theory]
    [InlineData("JSON_QUERY(g.short)", "nvarchar(4000)")]
    [InlineData("JSON_QUERY(g.long)", "nvarchar(max)")]
    [InlineData("JSON_QUERY(g.doc)", "json")]
    [InlineData("JSON_MODIFY(g.short, '$.k', 'x')", "nvarchar(max)")]
    [InlineData("JSON_OBJECT('k': g.short)", "nvarchar(max)")]
    [InlineData("JSON_OBJECT('k': g.doc)", "json")]
    [InlineData("(SELECT g.short AS k FOR JSON PATH)", "nvarchar(max)")]
    [InlineData("(SELECT g.short AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)", "nvarchar(max)")]
    [InlineData("ISNULL(g.short, '{}')", "varchar(100)")]
    [InlineData("IIF(g.id = 1, g.short, '{}')", "varchar(100)")]
    [InlineData("IIF(g.id = 1, JSON_QUERY(g.short), JSON_QUERY(g.long))", "nvarchar(max)")]
    public async Task Json_is_sent_as_the_type_its_expression_has(string expression, string type)
    {
        // As the server describes it. The clause converts json to no string, whatever its length (11538).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Collation);
        await using var session = await scratch.SessionAsync(token);
        await Execute(session, "CREATE TABLE dbo.g (id int NOT NULL, short varchar(100) NOT NULL, long nvarchar(max) NOT NULL, doc json NOT NULL);", token);
        await Execute(session, $"CREATE PROCEDURE dbo.sent AS SELECT {expression} AS x FROM dbo.g AS g;", token);

        var described = (await Read(session, "SELECT d.system_type_name FROM sys.dm_exec_describe_first_result_set(N'EXEC dbo.sent', NULL, 0) AS d;", token)).Value;
        var (error, _) = await Read(session, "EXEC dbo.sent WITH RESULT SETS ((x varchar(max)));", token);

        Assert.Equal(type, described);
        Assert.Equal(type == "json" ? Refused : null, error);
    }

    /// <summary>Whether a value may be cut that haruspex says nothing of: one that isn't text or bytes, as text or bytes, whose length it has no rule for.</summary>
    private static bool IsUnsaid(string sent, string declared) =>
        sent is "vector(3)" or "timestamp" or "uniqueidentifier" || (sent == "image" && declared == "timestamp") || (sent.StartsWith("varbinary", StringComparison.Ordinal) && declared == "timestamp");

    /// <summary>What became of a value: its error's kind, <see cref="Cut"/>, <see cref="Star"/>, or null for one that arrived whole.</summary>
    private static string? Became((string? Error, object? Value) read, object? whole, string declared)
    {
        if (read.Error is { } error)
            return error is "9400" or "9403" or "9402" or "9420" or "9455" ? NotXml : error;
        return (whole, read.Value) switch
        {
            (null, _) or (_, null) => null,
            (not string, string star) when star.TrimEnd() == "*" => Star,
            (string a, string b) when declared != "xml" => b.Length < a.Length ? Cut : null,
            (byte[] a, byte[] b) => b.Length < a.Length ? Cut : null,
            (byte[] a, string b) when declared != "xml" => b.Length < (declared[0] == 'n' ? (a.Length + 1) / 2 : a.Length) ? Cut : null,
            (Guid, byte[] b) => b.Length < 16 ? Cut : null,
            _ => null,
        };
    }

    private static async Task Execute(DatabaseSession session, string batch, CancellationToken token)
    {
        await using var command = session.Command(batch);
        await command.ExecuteNonQueryAsync(token);
    }

    /// <summary>The first error a batch raises, or the first value of its first row; null for none, and for NULL.</summary>
    private static async Task<(string? Error, object? Value)> Read(DatabaseSession session, string batch, CancellationToken token)
    {
        await using var command = session.Command(batch);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token) || await reader.IsDBNullAsync(0, token))
                return (null, null);

            // A decimal of 38 digits is past .NET's own.
            return (null, reader.GetDataTypeName(0) is "decimal" or "numeric" ? reader.GetSqlDecimal(0) : reader.GetValue(0));
        }
        catch (SqlException e)
        {
            return (e.Errors[0].Number.ToString(CultureInfo.InvariantCulture), null);
        }
    }
}
