using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// JSON_PATH_EXISTS, JSON_MODIFY and UNISTR: their types, when each is NULL, the values each gives, the arguments each refuses
// and how FOR JSON nests JSON_MODIFY's result. docs/built-in-functions.md, "JSON paths and UNISTR", gives the rules these rest on.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document()
    {
        // int, of a document of any string type or json, and a path of any string type.
        string[] setup = ["CREATE TABLE dbo.obs_paths (id int NOT NULL PRIMARY KEY, x xml NULL);"];
        Assert.Equal(
            "a int, b int, c int, d int, e int",
            await Describe($"SELECT JSON_PATH_EXISTS(s, '$.a') AS a, JSON_PATH_EXISTS(nm, N'$.a') AS b, JSON_PATH_EXISTS(vm, s) AS c, JSON_PATH_EXISTS(c, nc) AS d, JSON_PATH_EXISTS(NULL, '$') AS e FROM {Row}"));
        if (server.Has(ServerFeature.JsonType))
            Assert.Equal("a int", await Describe("SELECT JSON_PATH_EXISTS(p.j, '$.a') AS a FROM dbo.obs_json AS p", ["CREATE TABLE dbo.obs_json (j json NULL);"]));

        // NULL only for a NULL document: text that isn't JSON gives 0, and so does a strict path that finds nothing.
        Assert.Equal(
            "a,b,c,d,e,f,g: null,0,1,1,0,0,0",
            (await Run([], """
                DECLARE @d nvarchar(20) = NULL;
                SELECT JSON_PATH_EXISTS(@d, '$.a') AS a, JSON_PATH_EXISTS(N'x', '$.a') AS b, JSON_PATH_EXISTS(N'{"a":1}', '$.a') AS c,
                       JSON_PATH_EXISTS(N'{"a":null}', '$.a') AS d, JSON_PATH_EXISTS(N'{"a":1}', 'strict $.b') AS e, JSON_PATH_EXISTS(N'', '$') AS f,
                       JSON_PATH_EXISTS(N'[1]', '$[3]') AS g;
                """)).ToString());

        // An index of an object finds nothing, on the way too, under either mode.
        Assert.Equal(
            "a,b,c,d,e: 0,0,0,0,0",
            (await Run([], """
                DECLARE @d nvarchar(40) = N'{"h":{"i":1}}';
                SELECT JSON_PATH_EXISTS(@d, '$[0]') AS a, JSON_PATH_EXISTS(@d, '$.h[0]') AS b, JSON_PATH_EXISTS(@d, '$.h[0].i') AS c,
                       JSON_PATH_EXISTS(@d, 'strict $[0]') AS d, JSON_PATH_EXISTS(@d, 'strict $.h[0]') AS e;
                """)).ToString());

        // A NULL path is an error when it runs (8116), the literal too; a path it can't read is one (13607).
        Assert.Equal(8116, (await Run([], "DECLARE @p nvarchar(20) = NULL; SELECT JSON_PATH_EXISTS(N'{}', @p) AS a;")).Error);
        Assert.Equal(8116, (await Run([], "SELECT JSON_PATH_EXISTS(N'{}', NULL) AS a;")).Error);
        Assert.Equal(13607, (await Run([], "DECLARE @p nvarchar(20) = N'x'; SELECT JSON_PATH_EXISTS(N'{}', @p) AS a;")).Error);
        Assert.Equal(13607, (await Run([], "SELECT JSON_PATH_EXISTS(N'{}', 'x') AS a;")).Error);
        Assert.Equal(13607, (await Run([], "SELECT JSON_MODIFY(N'{}', 'x', 1) AS a;")).Error);

        // A document or path that isn't a string is refused when the procedure is created (8116).
        foreach (var refused in new[] { "JSON_PATH_EXISTS(id, '$')", "JSON_PATH_EXISTS(N'{}', id)", "JSON_PATH_EXISTS(x, '$')", "JSON_PATH_EXISTS(N'{}', x)" })
            Assert.Equal((refused, 8116), (refused, (await Run(setup, $"SELECT {refused} AS a FROM dbo.obs_paths;")).Error));
    }

    /// <summary>A json document, the same with no value, and a path and a value that are NULL.</summary>
    private const string Document = """
        DECLARE @j json = N'{"a":[1,2,"x",null],"b":null,"c":{"d":1}}', @none json = NULL, @null varchar(10) = NULL, @path nvarchar(20) = NULL, @n int = NULL;
        """;

    [Fact]
    public async Task Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value()
    {
        await server.NeedsAsync(ServerFeature.JsonContains);
        string[] setup = ["CREATE TABLE dbo.obs_contains (id int NOT NULL PRIMARY KEY, j json NOT NULL, s varchar(10) NOT NULL, d decimal(9,2) NOT NULL, bt bit NOT NULL);"];
        Assert.Equal(
            "a int, b int, c int, d int, e int",
            await Describe("SELECT JSON_CONTAINS(j, id, '$.a') AS a, JSON_CONTAINS(j, s) AS b, JSON_CONTAINS(j, d, N'$.a', 1) AS c, JSON_CONTAINS(j, bt, s) AS d, JSON_CONTAINS(JSON_OBJECT('a': id RETURNING json), 1, '$.a') AS e FROM dbo.obs_contains", setup));

        // 1 where the value is found, 0 where it isn't. A NULL value to search for is never found, so it gives 0, not NULL, even where
        // the JSON holds null; a NULL mode is the default.
        Assert.Equal(
            "a,b,c,d,e,f: 1,1,0,0,0,1",
            (await Run([], Document + """
                SELECT JSON_CONTAINS(@j, 2, '$.a[*]') AS a, JSON_CONTAINS(@j, 'x', '$.a[*]') AS b, JSON_CONTAINS(@j, 9, '$.a[*]') AS c, JSON_CONTAINS(@j, @null, '$.a[*]') AS d,
                       JSON_CONTAINS(@j, @null, '$.b') AS e, JSON_CONTAINS(@j, 2, '$.a[*]', @n) AS f;
                """)).ToString());

        // NULL for a NULL document and where the path finds nothing, a strict one too. Without a path it looks in an array's items, so
        // over an object it finds nothing.
        Assert.Equal(
            "a,b,c,d,e: null,null,null,null,1",
            (await Run([], Document + """
                SELECT JSON_CONTAINS(@none, 1, '$.a') AS a, JSON_CONTAINS(@j, 1, '$.z') AS b, JSON_CONTAINS(@j, 1, 'strict $.z') AS c, JSON_CONTAINS(@j, 1) AS d, JSON_CONTAINS(CAST(N'[1]' AS json), 1) AS e;
                """)).ToString());

        // A NULL path, a path it can't read and a mode other than 0 or 1 are errors when it runs, under the caller's options too.
        foreach (var options in new[] { "", "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " })
        {
            foreach (var (call, error) in new[] { ("JSON_CONTAINS(@j, 1, @path)", 8116), ("JSON_CONTAINS(@j, 1, NULL)", 8116), ("JSON_CONTAINS(@j, 1, 'x')", 13607), ("JSON_CONTAINS(@j, 1, '$.a', 2)", 13692) })
                Assert.Equal((options, call, error), (options, call, (await Run([], $"{options}{Document}SELECT {call} AS a;")).Error));
        }
    }

    [Fact]
    public async Task Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level()
    {
        await server.NeedsAsync(ServerFeature.JsonContains);
        // 8116: a document that isn't json, text holding JSON included; a value of another type; a path that isn't a string; a mode
        // that isn't an int.
        foreach (var refused in new[]
        {
            "JSON_CONTAINS(N'{}', 1, '$.a')", "JSON_CONTAINS(JSON_OBJECT('a': 1), 1, '$.a')", "JSON_CONTAINS((SELECT 1 AS a FOR JSON PATH), 1, '$.a')", "JSON_CONTAINS(@j, NULL, '$.a')",
            "JSON_CONTAINS(@j, @none, '$.a')", "JSON_CONTAINS(@j, 0x01, '$.a')", "JSON_CONTAINS(@j, CAST(1 AS float), '$.a')", "JSON_CONTAINS(@j, CAST(1 AS money), '$.a')",
            "JSON_CONTAINS(@j, SYSDATETIME(), '$.a')", "JSON_CONTAINS(@j, 1, 1)", "JSON_CONTAINS(@j, 1, '$.a', CAST(1 AS bit))", "JSON_CONTAINS(@j, 1, '$.a', CAST(1 AS bigint))",
        })
        {
            Assert.Equal((refused, 8116), (refused, (await Run([], $"{Document}SELECT {refused} AS a;")).Error));
        }

        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "DECLARE @j json = N'[1]'; SELECT JSON_CONTAINS(@j, 1, '$[*]') AS a;", token)}");
        }

        Assert.Equal(["100: ok", "130: ok", "160: ok", "170: ok"], outcomes);
    }

    [Fact]
    public async Task Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document()
    {
        // nvarchar(max) whatever the document's string type or length; json of a json document.
        string[] setup = ["CREATE TABLE dbo.obs_modify (id int NOT NULL PRIMARY KEY, x xml NULL, b varbinary(4) NULL, u uniqueidentifier NULL);"];
        string[] typed = ["CREATE TABLE dbo.obs_modify_json (j json NULL);"];
        Assert.Equal(
            "a nvarchar(max), b nvarchar(max), c nvarchar(max), d nvarchar(max), e nvarchar(max), f nvarchar(max), g nvarchar(max)",
            await Describe($"SELECT JSON_MODIFY(s, '$.a', 1) AS a, JSON_MODIFY(ns, '$.a', s) AS b, JSON_MODIFY(c, nm, f) AS c, JSON_MODIFY(nc, '$.a', bt) AS d, JSON_MODIFY(vm, '$.a', d) AS e, JSON_MODIFY(nm, '$.a', NULL) AS f, JSON_MODIFY(NULL, '$.a', 1) AS g FROM {Row}"));
        if (server.Has(ServerFeature.JsonType))
        {
            Assert.Equal(
                "c,t: m,json",
                (await Run(typed, "SELECT JSON_MODIFY(j, '$.a', 1) AS m INTO dbo.obs_modified FROM dbo.obs_modify_json; SELECT c.name AS c, t.name AS t FROM sys.columns AS c JOIN sys.types AS t ON t.user_type_id = c.user_type_id WHERE c.object_id = OBJECT_ID('dbo.obs_modified');")).ToString());
            foreach (var refused in new[] { "JSON_MODIFY(N'{}', '$.a', j)", "JSON_MODIFY(N'{}', '$.a', JSON_OBJECT('b': 1 RETURNING json))" })
                Assert.Equal((refused, 8116), (refused, (await Run(typed, $"SELECT {refused} AS a FROM dbo.obs_modify_json;")).Error));
        }

        // NULL only for a NULL document: a NULL value removes the key under a lax path and writes null under a strict one.
        Assert.Equal(
            "a,b,c,d,e: null,{},{},{\"a\":null},{\"a\":[1,2]}",
            (await Run([], """
                DECLARE @d nvarchar(20) = NULL;
                SELECT JSON_MODIFY(@d, '$.a', 1) AS a, JSON_MODIFY(N'{}', '$.a', NULL) AS b, JSON_MODIFY(N'{"a":1}', '$.a', NULL) AS c,
                       JSON_MODIFY(N'{"a":1}', 'strict $.a', NULL) AS d, JSON_MODIFY(N'{"a":[1]}', 'append $.a', 2) AS e;
                """)).ToString());

        // Text that isn't a JSON object or array is an error (13609), a NULL path too (8116), a path it can't use (13619), and a
        // strict path that finds nothing (13608).
        Assert.Equal(13609, (await Run([], "SELECT JSON_MODIFY(N'x', '$.a', 1) AS a;")).Error);
        Assert.Equal(13609, (await Run([], "SELECT JSON_MODIFY(N'1', '$.a', 1) AS a;")).Error);
        Assert.Equal(8116, (await Run([], "DECLARE @p nvarchar(20) = NULL; SELECT JSON_MODIFY(N'{}', @p, 1) AS a;")).Error);
        Assert.Equal(13619, (await Run([], "SELECT JSON_MODIFY(N'{\"a\":1}', '$', 2) AS a;")).Error);
        Assert.Equal(13608, (await Run([], "SELECT JSON_MODIFY(N'{}', 'strict $.a', 1) AS a;")).Error);

        // Refused when the procedure is created (8116): a document or path that isn't a string, the NULL literal as a path, and a
        // value of a date, money, binary, uniqueidentifier or xml type; one of the type json is above.
        foreach (var refused in new[]
        {
            "JSON_MODIFY(id, '$.a', 1)", "JSON_MODIFY(N'{}', id, 1)", "JSON_MODIFY(x, '$.a', 1)", "JSON_MODIFY(N'{}', NULL, 1)", "JSON_MODIFY(N'{}', '$.a', x)",
            "JSON_MODIFY(N'{}', '$.a', b)", "JSON_MODIFY(N'{}', '$.a', u)", "JSON_MODIFY(N'{}', '$.a', GETDATE())",
            "JSON_MODIFY(N'{}', '$.a', CAST(1 AS money))",
        })
        {
            Assert.Equal((refused, 8116), (refused, (await Run(setup, $"SELECT {refused} AS a FROM dbo.obs_modify;")).Error));
        }
    }

    [Fact]
    public async Task Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable()
    {
        // As JSON_QUERY's does: alone, under JSON_QUERY, through a subquery, a derived table and the constructors; once assigned
        // to a variable it is text, escaped as a string.
        string[] expected =
        [
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"m":{"a":1,"b":2},"q":{"a":1,"b":2},"x":{"a":1,"b":2}}]""",
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"m":{"a":1,"b":2}}]""",
            """o,r: {"k":{"a":1,"b":2}},[{"a":1,"b":2}]""",
            """JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{"m":"{\"a\":1,\"b\":2}"}]""",
        ];
        Assert.Equal(
            string.Join(" | ", expected),
            (await Run([], """
                SELECT JSON_MODIFY(N'{"a":1}', '$.b', 2) AS m, JSON_QUERY(JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS q, (SELECT JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS x FOR JSON PATH;
                SELECT v.m FROM (SELECT JSON_MODIFY(N'{"a":1}', '$.b', 2) AS m) AS v FOR JSON PATH;
                SELECT JSON_OBJECT('k': JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS o, JSON_ARRAY(JSON_MODIFY(N'{"a":1}', '$.b', 2)) AS r;
                DECLARE @m nvarchar(max) = JSON_MODIFY(N'{"a":1}', '$.b', 2);
                SELECT @m AS m FOR JSON PATH;
                """)).ToString());
    }

    [Fact]
    public async Task Unistr_keeps_its_strings_type_and_length_varying_and_is_null_only_for_a_null_argument()
    {
        await server.NeedsAsync(ServerFeature.Unistr);
        // Its string's type made varying, of its length, max staying max, whatever the escape character; a varchar needs a UTF-8
        // collation.
        Assert.Equal(
            "a nvarchar(20), b nvarchar(4), c nvarchar(max), d nvarchar(7), e nvarchar(2), f nvarchar(20), g nvarchar(4000)",
            await Describe($"SELECT UNISTR(ns) AS a, UNISTR(nc) AS b, UNISTR(nm) AS c, UNISTR(N'ab\\0041') AS d, UNISTR(N'ab', N'#') AS e, UNISTR(ns, s) AS f, UNISTR(CAST(N'a' AS nvarchar(4000))) AS g FROM {Row}"));
        Assert.Equal(
            "a varchar(10), b varchar(5), c varchar(max)",
            await Describe($"SELECT UNISTR(s COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS a, UNISTR(c COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS b, UNISTR(vm COLLATE Latin1_General_100_CI_AS_SC_UTF8) AS c FROM {Row}"));
        Assert.Equal(9844, (await Run([], $"SELECT UNISTR(s) AS a FROM {Row};")).Error);

        // NULL only when an argument is; an escape writes one character, or two for one past U+FFFF, so it is never longer.
        Assert.Equal(
            "a,b,c,d,e,f: null,null,A\U0001F600x,2,4,aB",
            (await Run([], """
                DECLARE @n nvarchar(10) = NULL, @e nvarchar(1) = NULL;
                SELECT UNISTR(@n) AS a, UNISTR(N'a\0041', @e) AS b, UNISTR(N'\0041\+01F600x') AS c, LEN(UNISTR(N'\+01F600')) AS d,
                       DATALENGTH(UNISTR(N'\D83D\DE00')) AS e, UNISTR(N'a#0042', N'#') AS f;
                """)).ToString());

        // An escape it can't read is an error (9841); so is an escape character that isn't one character from U+0020 to U+007E
        // (9843), refused when the procedure is created when it is a literal.
        Assert.Equal(9841, (await Run([], "SELECT UNISTR(N'\\zz') AS a;")).Error);
        Assert.Equal(9843, (await Run([], "DECLARE @e nvarchar(2) = N'##'; SELECT UNISTR(N'a', @e) AS a;")).Error);
        Assert.Equal(9843, (await Run([], "SELECT UNISTR(N'a', N'') AS a;")).Error);

        // A string that isn't a string is refused (8116), and so is an escape character that isn't one.
        foreach (var refused in new[] { "UNISTR(i)", "UNISTR(da)", "UNISTR(CAST(0x01 AS varbinary(4)))", "UNISTR(ns, i)" })
            Assert.Equal((refused, 8116), (refused, (await Run([], $"SELECT {refused} AS a FROM {Row};")).Error));
    }

    [Fact]
    public async Task Json_path_exists_json_modify_and_unistr_are_there_at_every_compatibility_level()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        const string Calls = "JSON_PATH_EXISTS(N'{}', '$') AS a, JSON_MODIFY(N'{}', '$.a', 1) AS b";
        const string Unistr = "SELECT UNISTR(N'\\0041') AS c;";
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 130, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.obs_level AS SELECT {Calls};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, $"SELECT {Calls};", token)} {await Outcome(scratch, "EXEC dbo.obs_level;", token)} "
                + $"{await Outcome(scratch, Unistr, token)} {await Outcome(scratch, $"CREATE OR ALTER PROCEDURE dbo.obs_unistr AS {Unistr}", token)}");
        }

        var unistr = server.Has(ServerFeature.Unistr) ? "ok ok" : "195 195";
        Assert.Equal(server.Levels(100, 130, 160, 170).Select(level => $"{level}: ok ok {unistr}"), outcomes);
    }
}
