using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The SQL type of JSON built here and of what it goes through: <c>json</c> where a value of that type goes in, and a string
/// otherwise. A value of the type <c>json</c> nests as JSON whatever it goes through, so the inferencer asks this before any rule
/// for JSON held as text. Observed on SQL Server 2025 RTM-CU10, which is the first to have the type, at levels 130 to 170.
/// </summary>
/// <remarks>
/// No test here, or anywhere else, may assign <c>json_modify</c> of a <c>json</c> column to a <c>json</c> variable from a table's
/// rows (<c>SELECT @x = json_modify(t.j, '$.a', 1) FROM t</c>, bare or inside <c>ISNULL</c> or <c>COALESCE</c>): on SQL Server 2025
/// RTM-CU10 it ends the server's process, and every test that shares the server fails with it. <c>json_modify</c> in a select
/// list, in <c>SELECT … INTO</c> or in a table variable is safe.
/// </remarks>
public class JsonTypeObservationTests(SqlServerFixture server)
{
    private static readonly int[] Levels = [130, 140, 150, 160, 170];

    private const string Table = """
        CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, j json NOT NULL, jn json NULL, c nvarchar(max) NOT NULL, s nvarchar(100) NOT NULL);
        INSERT dbo.t VALUES (1, N'{"a":{"b":1}}', NULL, N'{"a":{"b":1}}', N'{"a":1}'), (2, N'{"a":{"b":1}}', N'[]', N'{"a":[2]}', N'{"a":1}');
        """;

    /// <summary>A session in a new database holding the table, which the caller disposes of with the database.</summary>
    private async Task<(ScratchDatabase Database, ScratchSession Session)> OpenAsync()
    {
        await server.RequireAsync();
        var database = await server.ScratchAsync();
        var session = await database.SessionAsync(TestContext.Current.CancellationToken);
        await Answer(session, Table);
        return (database, session);
    }

    private static async Task<string?> Answer(ScratchSession session, string batch)
    {
        await using var command = session.Command(batch);
        return (await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))?.ToString();
    }

    /// <summary>What <paramref name="query"/> returns in its one row and column at every level, which must be the same at each.</summary>
    private static async Task<string?> AtEveryLevel(ScratchSession session, string query)
    {
        var answers = new List<string?>();
        foreach (var level in Levels)
        {
            await Answer(session, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};");
            answers.Add(await Answer(session, query));
        }

        return Assert.Single(answers.Distinct());
    }

    /// <summary>The type of the column <c>SELECT … INTO</c> makes of <paramref name="expression"/> over the table's rows.</summary>
    private static string TypeOf(string expression) => $"""
        DROP TABLE IF EXISTS #made;
        SELECT {expression} AS v INTO #made FROM dbo.t AS t;
        SELECT CONCAT(TYPE_NAME(c.system_type_id), IIF(c.max_length = -1, ' max', '')) FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
        """;

    [Fact]
    public async Task A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var json in (string[])
        [
            "json_object('a': t.j)", "json_array(t.j)", "json_object('a': t.id, 'b': t.c, 'c': t.j)", "json_object('a': t.jn ABSENT ON NULL)",
            "json_object('a': CAST(NULL AS json))", "json_object('a': json_object('b': t.j))", "json_object('a': json_array(t.id RETURNING json))",
            "json_object('a': (SELECT t.j))", "json_object('a': json_query(t.j))", "json_object('a': json_modify(t.j, '$.z', 1))",
            "json_object('a': ISNULL(t.jn, N'[]'))", "json_object('a': CASE WHEN t.id < 3 THEN t.j ELSE t.c END)",
            "(SELECT json_object('a': d.v) FROM (SELECT json_object('b': t.j) AS v) AS d)",
            "(SELECT json_arrayagg(z.j) FROM dbo.t AS z)", "(SELECT json_objectagg(z.s: z.j) FROM dbo.t AS z WHERE z.id = 1)",
        ])
        {
            Assert.Equal((json, "json max"), (json, await AtEveryLevel(session, TypeOf(json))));
        }

        foreach (var text in (string[])
        [
            "json_object('a': t.id)", "json_object('a': NULL)", "json_object()", "json_array()", "json_object('a': json_object('b': t.id))",
            "json_object('a': json_query(t.c))", "json_object('a': CAST(t.j AS nvarchar(max)))", "json_object('a': json_value(t.j, '$.a.b'))",
            "json_object('a': (SELECT t.j AS b FOR JSON PATH))", "(SELECT json_object('a': d.v) FROM (SELECT json_object('b': t.id) AS v) AS d)",
            "(SELECT json_arrayagg(z.id) FROM dbo.t AS z)", "json_object('a': CAST(N'[1,2]' AS vector(2)))",
        ])
        {
            Assert.Equal((text, "nvarchar max"), (text, await AtEveryLevel(session, TypeOf(text))));
        }
    }

    [Fact]
    public async Task Json_query_and_json_modify_follow_their_document_and_openjson_gives_a_column_its_declared_type()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var (expression, type) in ((string, string)[])
        [
            ("json_query(t.j, '$.a')", "json max"), ("json_query(CASE WHEN t.id < 3 THEN t.j ELSE t.c END)", "json max"),
            ("json_query(json_object('a': t.j))", "json max"), ("json_query(t.c)", "nvarchar max"), ("json_query(t.s)", "nvarchar"),
            ("json_modify(t.j, '$.z', t.c)", "json max"), ("json_modify(json_object('a': t.j), '$.z', 1)", "json max"),
            ("json_modify(t.c, '$.z', 1)", "nvarchar max"), ("json_modify(json_object('a': t.id), '$.z', 1)", "nvarchar max"),
            ("(SELECT o.v FROM OPENJSON(t.c) WITH (v json '$') AS o)", "json max"),
            ("(SELECT o.v FROM OPENJSON(t.j) WITH (v nvarchar(max) '$' AS JSON) AS o)", "nvarchar max"),
        ])
        {
            Assert.Equal((expression, type), (expression, await AtEveryLevel(session, TypeOf(expression))));
        }
    }

    [Fact]
    public async Task Openjson_parses_a_string_into_a_json_column_and_gives_null_for_null_an_object_or_an_array()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var (value, nested) in ((string, string)[])
        [
            ("\"[1]\"", "{\"a\":[1]}"), ("\"{\\\"b\\\":1}\"", "{\"a\":{\"b\":1}}"), ("null", "{\"a\":null}"), ("[1]", "{\"a\":null}"), ("{\"b\":1}", "{\"a\":null}"),
        ])
        {
            Assert.Equal((value, nested), (value, await AtEveryLevel(session, Read(value))));
        }

        // Any other string, a number and true aren't documents the type takes.
        foreach (var value in (string[])["\"zz\"", "\"5\"", "\"\"", "5", "true"])
            Assert.Equal((value, 13609), (value, (await Assert.ThrowsAsync<SqlException>(() => Answer(session, Read(value)))).Number));

        static string Read(string value) => $$"""SELECT json_object('a': o.v) FROM OPENJSON(N'{"k":{{value}}}') WITH (v json '$.k') AS o;""";
    }

    [Fact]
    public async Task One_json_value_makes_a_case_a_coalesce_and_a_union_all_json_and_datalength_of_it_an_int()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var json in (string[])
        [
            "CASE WHEN t.id < 2 THEN t.j ELSE json_object('z': t.id) END", "CASE WHEN t.id < 2 THEN json_object('z': t.id) ELSE t.j END",
            "CASE WHEN t.id < 2 THEN json_object('a': t.j) END", "CASE WHEN t.id < 2 THEN json_object('a': t.j) ELSE N'[]' END",
            "IIF(t.id < 2, (SELECT t.id AS z FOR JSON PATH), t.j)", "COALESCE(json_object('a': t.j), N'[]')", "COALESCE(json_object('a': t.id), t.j)",
            "ISNULL(json_object('a': t.j), N'[]')",
            "(SELECT TOP (1) d.v FROM (SELECT json_object('a': t.j) AS v UNION ALL SELECT N'[]') AS d)",
        ])
        {
            Assert.Equal((json, "json max"), (json, await AtEveryLevel(session, TypeOf(json))));
            Assert.Equal((json, "int"), (json, await AtEveryLevel(session, TypeOf($"DATALENGTH({json})"))));
        }

        Assert.Equal("bigint", await AtEveryLevel(session, TypeOf("DATALENGTH(CASE WHEN t.id < 2 THEN json_object('a': t.id) END)")));
    }

    [Fact]
    public async Task A_choice_of_the_type_json_nests_as_json_in_a_constructor_and_in_for_json()
    {
        var (database, session) = await OpenAsync();
        await using var both = database;
        await using var open = session;

        foreach (var choice in (string[])
        [
            "CASE WHEN t.id < 3 THEN json_object('a': t.j) END", "CASE WHEN t.id < 3 THEN json_object('a': t.j) ELSE N'[]' END",
            "CASE WHEN t.id > 3 THEN json_object('a': t.j) ELSE N'[]' END", "IIF(t.id < 3, json_array(t.j), NULL)",
            "COALESCE(json_object('a': t.j), N'[]')", "CASE WHEN t.id < 2 THEN t.j ELSE json_object('z': t.id) END",
            "CASE WHEN t.id < 2 THEN json_object('z': t.id) ELSE t.j END", "CASE WHEN t.id < 2 THEN json_query(t.j) ELSE (SELECT t.id AS z FOR JSON PATH) END",
            "CASE WHEN t.id < 2 THEN json_modify(t.j, '$.z', 1) ELSE json_object('z': t.id) END", "CASE WHEN t.id < 2 THEN json_object('a': 1 RETURNING json) ELSE json_object('z': t.id) END",
        ])
        {
            // OPENJSON's type is 4 for an array and 5 for an object; 1 is a string, which JSON held as text would be.
            foreach (var nested in (string[])[$"json_object('x': {choice})", $"(SELECT {choice} AS x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)"])
            {
                Assert.Equal((nested, "2"), (nested, await AtEveryLevel(session, $"""
                    SELECT COUNT(*) FROM (SELECT CAST({nested} AS nvarchar(max)) AS v FROM dbo.t AS t) AS d CROSS APPLY OPENJSON(d.v) AS o WHERE o.[key] = 'x' AND o.[type] IN (4, 5);
                    """)));
            }
        }
    }
}
